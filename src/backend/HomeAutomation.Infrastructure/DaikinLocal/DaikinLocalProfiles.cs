using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.DaikinLocal;

/// <summary>One unit in a property's local profile.</summary>
public sealed record DaikinLocalDeviceSetting(string Host, long DeviceId);

/// <summary>The local adapter settings of one property, as stored (ordinary settings, not secrets).</summary>
public sealed record DaikinLocalProfile(long PropertyId, long Revision, bool Enabled, int PollSeconds, IReadOnlyList<DaikinLocalDeviceSetting> Devices);

/// <summary>A Daikin air conditioner of the property that a local address can be bound to.</summary>
public sealed record DaikinLocalCandidate(long DeviceId, string Name);

/// <summary>A configured unit with its current local state, when the worker has read it.</summary>
public sealed record DaikinLocalDeviceView(string Host, long DeviceId, string? State, DateTimeOffset? LastSuccessAt);

/// <summary>What Settings shows for a property.</summary>
/// <param name="Source">profile (this property's profile), configuration (DaikinLocal in the installation configuration, before import) or none.</param>
/// <param name="DisabledByInstallation">DaikinLocal:Enabled=false is set explicitly in the installation configuration and wins over profiles.</param>
public sealed record DaikinLocalSettingsView(bool CanEdit, long Revision, bool Enabled, int PollSeconds, IReadOnlyList<DaikinLocalDeviceView> Devices,
    IReadOnlyList<DaikinLocalCandidate> Candidates, string Source, bool DisabledByInstallation, int MinimumPollSeconds, int MaximumPollSeconds);

public sealed record DaikinLocalSettingsUpdate(long Revision, bool Enabled, int PollSeconds, IReadOnlyList<DaikinLocalDeviceSetting>? Devices);

public enum DaikinLocalSaveStatus { Saved, NotFound, Forbidden, Invalid, Conflict }

public sealed record DaikinLocalSaveResult(DaikinLocalSaveStatus Status, IReadOnlyList<string> Problems)
{
    public static readonly DaikinLocalSaveResult Saved = new(DaikinLocalSaveStatus.Saved, []);
}

/// <summary>One property's outcome of importing <c>DaikinLocal</c> from the installation configuration.</summary>
public sealed record DaikinLocalImportResult(bool Succeeded, string Status, IReadOnlyList<DaikinLocalImportProperty> Properties);
public sealed record DaikinLocalImportProperty(long PropertyId, int Devices, string Status, long Revision);

/// <summary>
/// The installation-level part of <c>DaikinLocal</c>: the bound configuration (used until a property has a profile) and whether
/// <c>DaikinLocal:Enabled=false</c> is set explicitly, the emergency switch that wins over every profile (for example on a server that
/// cannot reach the LAN of the units).
/// </summary>
public sealed class DaikinLocalConfiguration(DaikinLocalOptions configured, bool explicitlyDisabled)
{
    public DaikinLocalOptions Configured { get; } = configured;
    public bool ExplicitlyDisabled { get; } = explicitlyDisabled;

    public static DaikinLocalConfiguration From(IConfiguration configuration)
    {
        var section = configuration.GetSection("DaikinLocal");
        DaikinLocalOptions options;
        try { options = section.Get<DaikinLocalOptions>() ?? new DaikinLocalOptions(); }
        catch (InvalidOperationException) { options = new DaikinLocalOptions { PollSeconds = -1 }; }
        var disabled = section["Enabled"] is { } text && bool.TryParse(text, out var enabled) && !enabled;
        return new(options, disabled);
    }
}

/// <summary>
/// Local Daikin settings as an ordinary (non-secret) configuration profile per property: provider <c>daikin-local</c> in
/// <c>configuration_profiles</c>, with enabled, interval and the unit list in <c>operational_settings</c>. The <c>poll_seconds</c> column
/// keeps a fixed value because its check (300–86,400 s) is for cloud cadences; the local interval (15–900 s) lives in the JSON.
/// Owner and Admin of the property edit it; changes reach the worker without a restart. Every unit must be a private IPv4 address and a
/// current Daikin air conditioner of the same property, listed once.
/// </summary>
public sealed class DaikinLocalProfiles(Database database, Migrations migrations, DaikinLocalConfiguration configuration, TimeProvider clock,
    DaikinLocalStatus? status = null, DaikinLocalSignal? signal = null)
{
    public const string Provider = "daikin-local";
    private const int StoredPollColumn = 900;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Settings(bool Enabled, int PollSeconds, List<DaikinLocalDeviceSetting> Devices);
    private sealed record Row(long Scope, long Revision, string? Operational);

    /// <summary>True when migrations 014–016 (profiles with operational settings) are applied.</summary>
    public Task<bool> AvailableAsync(CancellationToken ct) => migrations.VerifyProviderConfigurationAsync(ct);

    /// <summary>Every stored profile, for the worker. Empty before migrations 014–016.</summary>
    public async Task<IReadOnlyList<DaikinLocalProfile>> AllAsync(CancellationToken ct)
    {
        if (!await AvailableAsync(ct)) return [];
        await using var db = await database.OpenAsync(ct);
        var rows = await db.QueryAsync<Row>(Query("""
            SELECT scope_id AS Scope, revision AS Revision, operational_settings AS Operational
            FROM configuration_profiles WHERE provider=@Provider AND scope_id > 0 ORDER BY scope_id
            """, ct, new { Provider }));
        return rows.Select(row => Read(row)).OfType<DaikinLocalProfile>().ToArray();
    }

    public async Task<DaikinLocalSettingsView?> ReadAsync(long property, string actor, CancellationToken ct)
    {
        if (!await AvailableAsync(ct)) throw new Configuration.ConfigurationStorageException();
        await using var db = await database.OpenAsync(ct);
        var role = await RoleAsync(db, null, property, actor, ct);
        if (role is null) return null;
        var row = await db.QuerySingleOrDefaultAsync<Row>(Query("""
            SELECT scope_id AS Scope, revision AS Revision, operational_settings AS Operational
            FROM configuration_profiles WHERE provider=@Provider AND scope_id=@property
            """, ct, new { Provider, property }));
        var candidates = (await CandidatesAsync(db, null, property, ct)).ToArray();
        var profile = row is null ? null : Read(row);
        var source = profile is not null ? "profile" : configuration.Configured.Devices.Count > 0 ? "configuration" : "none";
        var enabled = profile?.Enabled ?? false;
        var poll = profile?.PollSeconds ?? 60;
        IReadOnlyList<DaikinLocalDeviceSetting> devices = profile?.Devices ?? [];
        if (profile is null && source == "configuration")
        {
            // Before import, show the installation configuration's units of this property (read-only until saved as a profile).
            var ids = candidates.Select(candidate => candidate.DeviceId).ToHashSet();
            devices = configuration.Configured.Devices.Where(device => ids.Contains(device.DeviceId))
                .Select(device => new DaikinLocalDeviceSetting(device.Host ?? "", device.DeviceId)).ToArray();
            enabled = configuration.Configured.Enabled && devices.Count > 0;
            poll = configuration.Configured.PollSeconds;
        }
        return new(MayEdit(role), profile?.Revision ?? 0, enabled, poll,
            devices.Select(device => status?.Get(device.DeviceId) is { } known && known.Host == device.Host
                ? new DaikinLocalDeviceView(device.Host, device.DeviceId, known.State.ToString(), known.LastSuccessAt)
                : new DaikinLocalDeviceView(device.Host, device.DeviceId, null, null)).ToArray(),
            candidates, source, configuration.ExplicitlyDisabled, DaikinLocalOptions.MinimumPollSeconds, DaikinLocalOptions.MaximumPollSeconds);
    }

    public async Task<DaikinLocalSaveResult> SaveAsync(long property, string actor, DaikinLocalSettingsUpdate update, CancellationToken ct)
    {
        if (!await AvailableAsync(ct)) throw new Configuration.ConfigurationStorageException();
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var role = await RoleAsync(db, tx, property, actor, ct, writing: true);
        if (role is null) return new(DaikinLocalSaveStatus.NotFound, []);
        if (!MayEdit(role)) return new(DaikinLocalSaveStatus.Forbidden, []);
        var settings = new Settings(update.Enabled, update.PollSeconds, (update.Devices ?? []).ToList());
        var problems = await ProblemsAsync(db, tx, property, settings, ct);
        if (problems.Count > 0) return new(DaikinLocalSaveStatus.Invalid, problems);
        var existing = await db.QuerySingleOrDefaultAsync<Row>(Query("""
            SELECT scope_id AS Scope, revision AS Revision, operational_settings AS Operational
            FROM configuration_profiles WHERE provider=@Provider AND scope_id=@property FOR UPDATE
            """, ct, new { Provider, property }, tx));
        if ((existing?.Revision ?? 0) != update.Revision) return new(DaikinLocalSaveStatus.Conflict, []);
        var result = await WriteAsync(db, tx, property, existing, settings, actor, ct);
        await tx.CommitAsync(ct);
        if (result) signal?.Changed();
        return DaikinLocalSaveResult.Saved;
    }

    /// <summary>
    /// Imports <c>DaikinLocal</c> from the installation configuration into one profile per property of its devices. A dry run only
    /// validates and reports. An identical profile is unchanged; a different one needs <paramref name="replaceRevision"/> (a single
    /// property). The configuration itself is left as it is.
    /// </summary>
    public async Task<DaikinLocalImportResult> ImportAsync(bool dryRun, long? replaceRevision, CancellationToken ct)
    {
        if (!await AvailableAsync(ct)) throw new Configuration.ProviderConfigurationException("apply migration 016 through the migration runner");
        var configured = configuration.Configured;
        if (configured.Devices.Count == 0) return new(false, "DaikinLocal:Devices lists no device", []);
        if (configured.Problems() is { Count: > 0 } invalid) return new(false, string.Join(" ", invalid), []);
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var owners = new Dictionary<long, long>();
        foreach (var device in configured.Devices)
        {
            var property = await db.QuerySingleOrDefaultAsync<long?>(Query(
                "SELECT property_id FROM devices WHERE id=@DeviceId AND retired_at_utc IS NULL", ct, new { device.DeviceId }, tx));
            if (property is null) return new(false, $"DeviceId {device.DeviceId} is not a current device", []);
            owners[device.DeviceId] = property.Value;
        }
        var groups = configured.Devices.GroupBy(device => owners[device.DeviceId]).OrderBy(group => group.Key).ToArray();
        if (replaceRevision is not null && groups.Length != 1)
            return new(false, "--replace-revision applies to a single property", []);
        var results = new List<DaikinLocalImportProperty>();
        foreach (var group in groups)
        {
            var settings = new Settings(configured.Enabled, configured.PollSeconds,
                group.Select(device => new DaikinLocalDeviceSetting(device.Host!, device.DeviceId)).ToList());
            var problems = await ProblemsAsync(db, tx, group.Key, settings, ct);
            if (problems.Count > 0) return new(false, string.Join(" ", problems), results);
            var existing = await db.QuerySingleOrDefaultAsync<Row>(Query("""
                SELECT scope_id AS Scope, revision AS Revision, operational_settings AS Operational
                FROM configuration_profiles WHERE provider=@Provider AND scope_id=@property
                """ + (dryRun ? "" : " FOR UPDATE"), ct, new { Provider, property = group.Key }, tx));
            var current = existing is null ? null : Read(existing);
            var revision = existing?.Revision ?? 0;
            if (current is not null && Same(current, settings))
            {
                results.Add(new(group.Key, settings.Devices.Count, "unchanged", revision));
                continue;
            }
            if (existing is not null && replaceRevision != revision)
                return new(false, $"property {group.Key} already has different local settings (revision {revision}); rerun with --replace-revision={revision} to replace them", results);
            if (dryRun)
            {
                results.Add(new(group.Key, settings.Devices.Count, existing is null ? "would create" : "would replace", revision));
                continue;
            }
            await WriteAsync(db, tx, group.Key, existing, settings, "system:provider-import", ct);
            results.Add(new(group.Key, settings.Devices.Count, existing is null ? "created" : "replaced", revision + 1));
        }
        if (!dryRun) await tx.CommitAsync(ct);
        return new(true, dryRun ? "valid; no values written" : "imported", results);
    }

    private async Task<bool> WriteAsync(MySqlConnection db, MySqlTransaction tx, long property, Row? existing, Settings settings, string actor,
        CancellationToken ct)
    {
        var previous = existing is null ? null : Read(existing);
        var actions = new List<(string Name, string Action)>();
        if (previous?.Enabled != settings.Enabled || existing is null) actions.Add(("enabled", existing is null ? "created" : "updated"));
        if (previous?.PollSeconds != settings.PollSeconds || existing is null) actions.Add(("pollSeconds", existing is null ? "created" : "updated"));
        if (previous is null || !previous.Devices.SequenceEqual(settings.Devices)) actions.Add(("devices", existing is null ? "created" : "updated"));
        if (existing is not null && actions.Count == 0) return false;
        var operational = JsonSerializer.Serialize(settings, Json);
        await db.ExecuteAsync(Query(existing is null ? """
            INSERT INTO configuration_profiles(scope_id,property_id,provider,revision,poll_seconds,credentials,identifiers,operational_settings)
            VALUES(@property,@property,@Provider,1,@StoredPollColumn,'{}','{}',@operational)
            """ : """
            UPDATE configuration_profiles SET revision=revision+1,operational_settings=@operational WHERE scope_id=@property AND provider=@Provider
            """, ct, new { property, Provider, StoredPollColumn, operational }, tx));
        var occurred = clock.GetUtcNow().UtcDateTime;
        await db.ExecuteAsync(Query("""
            INSERT INTO configuration_audit(occurred_at_utc,actor,property_id,provider,setting,action)
            VALUES(@occurred,@actor,@property,@Provider,@Name,@Action)
            """, ct, actions.Select(change => new { occurred, actor, property, Provider, change.Name, change.Action }), tx));
        return true;
    }

    /// <summary>The 0086 rules: interval bounds, private IPv4 literals, each unit and address once, and every unit a current Daikin air
    /// conditioner of this property. An enabled profile needs at least one unit.</summary>
    private static async Task<List<string>> ProblemsAsync(MySqlConnection db, MySqlTransaction? tx, long property, Settings settings,
        CancellationToken ct)
    {
        var options = new DaikinLocalOptions
        {
            Enabled = settings.Enabled, PollSeconds = settings.PollSeconds,
            Devices = settings.Devices.Select(device => new DaikinLocalDeviceOptions { Host = device.Host, DeviceId = device.DeviceId }).ToList(),
        };
        var problems = options.Problems().Where(problem => settings.Enabled || !problem.Contains("lists no device", StringComparison.Ordinal)).ToList();
        if (settings.Devices.Count > 16) problems.Add("At most 16 local units per property.");
        var candidates = (await CandidatesAsync(db, tx, property, ct)).Select(candidate => candidate.DeviceId).ToHashSet();
        if (settings.Devices.Any(device => !candidates.Contains(device.DeviceId)))
            problems.Add("Every unit must be a current Daikin air conditioner of this property.");
        return problems;
    }

    /// <summary>Current Daikin air conditioners of the property with a climate endpoint (what the local adapter can write to).</summary>
    private static Task<IEnumerable<DaikinLocalCandidate>> CandidatesAsync(MySqlConnection db, MySqlTransaction? tx, long property,
        CancellationToken ct) => db.QueryAsync<DaikinLocalCandidate>(Query("""
            SELECT DISTINCT d.id AS DeviceId, COALESCE(d.display_name, d.name) AS Name
            FROM devices d
            JOIN provider_bindings b ON b.device_id = d.id AND b.property_id = d.property_id
            JOIN integration_connections c ON c.id = b.connection_id AND c.property_id = b.property_id AND c.provider_code = 'daikin'
            JOIN provider_endpoint_bindings pe ON pe.binding_id = b.id AND pe.device_id = d.id
            JOIN device_endpoints e ON e.id = pe.endpoint_id AND e.device_id = d.id AND e.endpoint_key = 'climate'
            WHERE d.property_id = @property AND d.retired_at_utc IS NULL AND d.kind = 'AirConditioner'
            ORDER BY Name, d.id
            """, ct, new { property }, tx));

    private static async Task<string?> RoleAsync(MySqlConnection db, MySqlTransaction? tx, long property, string actor, CancellationToken ct,
        bool writing = false) => await db.QuerySingleOrDefaultAsync<string>(Query("""
            SELECT m.role_code FROM property_memberships m JOIN properties p ON p.id=m.property_id AND p.deleted_at_utc IS NULL
            WHERE m.property_id=@property AND m.user_id=@actor
            """ + (writing ? " FOR SHARE" : ""), ct, new { property, actor }, tx));

    private static bool MayEdit(string role) => role.ToUpperInvariant() is "OWNER" or "ADMIN";

    private static bool Same(DaikinLocalProfile current, Settings settings) => current.Enabled == settings.Enabled &&
        current.PollSeconds == settings.PollSeconds && current.Devices.SequenceEqual(settings.Devices);

    private static DaikinLocalProfile? Read(Row row)
    {
        if (row.Operational is null) return null;
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(row.Operational, Json);
            return settings is null ? null : new(row.Scope, row.Revision, settings.Enabled, settings.PollSeconds, settings.Devices ?? []);
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Wakes the local worker when a property's settings change, so a saved profile applies at once.</summary>
public sealed class DaikinLocalSignal
{
    private readonly SemaphoreSlim changed = new(0, 1);

    public void Changed()
    {
        try { changed.Release(); }
        catch (SemaphoreFullException) { }
    }

    /// <summary>Waits up to <paramref name="delay"/> or until settings change.</summary>
    public async Task WaitAsync(TimeSpan delay, TimeProvider clock, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var wake = changed.WaitAsync(linked.Token);
        var sleep = Task.Delay(delay, clock, linked.Token);
        await Task.WhenAny(wake, sleep);
        await linked.CancelAsync();
        try { await Task.WhenAll(wake, sleep); }
        catch (OperationCanceledException) { }
        ct.ThrowIfCancellationRequested();
    }
}

/// <summary>
/// The effective settings the worker applies on every pass: none when <c>DaikinLocal:Enabled=false</c> is explicit; else the enabled
/// profiles (units together, the shortest interval) when any property has a profile; else the installation configuration, as before.
/// </summary>
public static class DaikinLocalEffective
{
    public sealed record Choice(bool Enabled, int PollSeconds, IReadOnlyList<DaikinLocalDeviceOptions> Devices, string Source, IReadOnlyList<string> Problems);

    public static Choice Resolve(DaikinLocalConfiguration configuration, IReadOnlyList<DaikinLocalProfile> profiles)
    {
        if (configuration.ExplicitlyDisabled) return new(false, 60, [], "disabledByInstallation", []);
        if (profiles.Count > 0)
        {
            var enabled = profiles.Where(profile => profile.Enabled && profile.Devices.Count > 0).ToArray();
            if (enabled.Length == 0) return new(false, 60, [], "profile", []);
            var devices = enabled.SelectMany(profile => profile.Devices)
                .Select(device => new DaikinLocalDeviceOptions { Host = device.Host, DeviceId = device.DeviceId }).ToList();
            var options = new DaikinLocalOptions { Enabled = true, PollSeconds = enabled.Min(profile => profile.PollSeconds), Devices = devices };
            var problems = options.Problems();
            return problems.Count > 0 ? new(false, 60, [], "profile", problems) : new(true, options.PollSeconds, devices, "profile", []);
        }
        var configured = configuration.Configured;
        if (!configured.Enabled) return new(false, 60, [], "configuration", []);
        var configurationProblems = configured.Problems();
        return configurationProblems.Count > 0 ? new(false, 60, [], "configuration", configurationProblems)
            : new(true, configured.PollSeconds, configured.Devices, "configuration", []);
    }
}
