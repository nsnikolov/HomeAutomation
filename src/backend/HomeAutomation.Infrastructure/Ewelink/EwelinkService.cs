using System.Security.Cryptography;
using System.Text.Json;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Configuration;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Ewelink;

public sealed record EwelinkDeviceView(string Id, string Name, string Model, long? RoomId, Connectivity Connectivity,
    DateTimeOffset SeenAt, ReadingQuality Quality, bool HasRelay, bool? Relay, DateTimeOffset? RelayAt, ReadingQuality RelayQuality,
    IReadOnlyList<MetricReading> Measurements, IReadOnlyList<Metric> SupportedMetrics, bool CanWriteRelay = false,
    bool RequiresRelayConfirmation = false, EwelinkRelayOutcome? RelayCommand = null, string? RelayControlStatus = null,
    IReadOnlyList<Metric>? SocketMetrics = null, bool? ObservedRelay = null, DateTimeOffset? ObservedRelayAt = null,
    ReadingQuality? ObservedRelayQuality = null, EwelinkElectricalStatus? ElectricalReporting = null,
    IReadOnlyList<Metric>? ServerReceivedMetrics = null, long? DeviceId = null, string? Icon = null, bool RelayCapable = false,
    DeviceEnergyDay? TodayEnergy = null, bool CanProbeEnergyHistory = false);
public sealed record EwelinkView(string Status, bool Manage, DateTimeOffset? LastSuccess, DateTimeOffset? NextSync,
    IReadOnlyList<EwelinkDeviceView> Devices, IReadOnlyList<EwelinkDeviceView> Unassigned, DateTimeOffset? LastAttempt = null,
    bool CanViewLiveElectrical = false, bool CanConfigureConfirmation = false);

internal sealed class EwelinkGate : SemaphoreSlim
{
    public EwelinkGate() : base(1, 1) { }
}

/// <summary>
/// The eWeLink grant envelope (tokens and account key). Reads both formats: the vault format (<see cref="ProviderGrantVault"/>, after
/// <c>--reencrypt-provider-grants=ewelink</c> or a refresh with the vault source) and the previous ASP.NET Core Data Protection payload,
/// which needs the original key ring. New and refreshed grants use the vault format when eWeLink's configuration source is the vault.
/// </summary>
internal sealed class EwelinkVault(IDataProtectionProvider provider, ProviderGrantVault? grants = null)
{
    public const string Provider = "ewelink";
    private IDataProtector For(string owner, string appId) => provider.CreateProtector("HomeAutomation.Ewelink.Tokens.v1", owner, appId);

    /// <summary>Seals in the previous Data Protection format.</summary>
    public byte[] Seal(string owner, string appId, EwelinkTokens tokens) =>
        For(owner, appId).Protect(JsonSerializer.SerializeToUtf8Bytes(tokens));

    /// <summary>Seals in the vault format when eWeLink uses the vault source, otherwise in the previous format.</summary>
    public async Task<byte[]> SealAsync(string owner, string appId, EwelinkTokens tokens, CancellationToken ct)
    {
        if (grants?.SealsInVault(Provider) != true) return Seal(owner, appId, tokens);
        var data = JsonSerializer.SerializeToUtf8Bytes(tokens);
        try { return await grants.SealAsync(Provider, owner, data, ct); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public EwelinkTokens Open(string owner, string appId, byte[] envelope)
    {
        try
        {
            if (ProviderGrantVault.IsVaultEnvelope(envelope))
            {
                if (grants is null) throw new CryptographicException("The eWeLink grant is sealed with the configuration vault key.");
                var plaintext = grants.Open(Provider, owner, envelope);
                try { return JsonSerializer.Deserialize<EwelinkTokens>(plaintext) ?? throw new EwelinkFailure("reauthorizationRequired"); }
                finally { CryptographicOperations.ZeroMemory(plaintext); }
            }
            return JsonSerializer.Deserialize<EwelinkTokens>(For(owner, appId).Unprotect(envelope)) ??
                throw new EwelinkFailure("reauthorizationRequired");
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        {
            throw new EwelinkFailure("reauthorizationRequired");
        }
    }

    /// <summary>The decrypted previous-format grant as the JSON the vault format seals, for re-encryption. Throws
    /// <see cref="CryptographicException"/> when the key ring cannot open it. The caller clears the result.</summary>
    internal byte[] OpenLegacyPlaintext(string owner, string appId, byte[] envelope)
    {
        var data = For(owner, appId).Unprotect(envelope);
        try
        {
            var tokens = JsonSerializer.Deserialize<EwelinkTokens>(data) ?? throw new CryptographicException("Invalid eWeLink grant.");
            return JsonSerializer.SerializeToUtf8Bytes(tokens);
        }
        catch (JsonException) { throw new CryptographicException("Invalid eWeLink grant."); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
}

public sealed partial class EwelinkService
{
    private readonly EwelinkOptions options;
    private readonly EwelinkClient client;
    private readonly IEwelinkStore store;
    private readonly EwelinkGate gate;
    private readonly EwelinkVault vault;
    private readonly IMonitoringReader permissions;
    private readonly TelemetryWriter writer;
    private readonly TimeProvider clock;
    private readonly IEwelinkRelayAudit relayAudit;
    private readonly EwelinkElectricalReporting? electrical;
    private readonly EwelinkSocketLink? link;
    private readonly ILogger<EwelinkService>? logger;
    private readonly IEwelinkEnergyArchive? archive;
    private readonly EwelinkEnergyHistoryOptions historyOptions;

    internal EwelinkService(EwelinkOptions options, EwelinkClient client, IEwelinkStore store, EwelinkGate gate,
        EwelinkVault vault, IMonitoringReader permissions, TelemetryWriter writer, TimeProvider clock,
        IEwelinkRelayAudit relayAudit, EwelinkElectricalReporting? electrical = null, EwelinkSocketLink? link = null,
        ILogger<EwelinkService>? logger = null, IEwelinkEnergyArchive? archive = null, EwelinkEnergyHistoryOptions? historyOptions = null)
    {
        this.options = options;
        this.client = client;
        this.store = store;
        this.gate = gate;
        this.vault = vault;
        this.permissions = permissions;
        this.writer = writer;
        this.clock = clock;
        this.relayAudit = relayAudit;
        this.electrical = electrical;
        this.link = link;
        this.logger = logger;
        this.archive = archive;
        this.historyOptions = historyOptions ?? new();
    }

    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<EwelinkGate>();
        services.AddSingleton<EwelinkPace>();
        services.AddSingleton(provider => new EwelinkVault(provider.GetRequiredService<IDataProtectionProvider>(),
            provider.GetService<ProviderGrantVault>()));
        services.AddSingleton<EwelinkElectricalReporting>();
        services.AddSingleton<EwelinkCollectionStats>();
        services.AddSingleton<EwelinkSocketLink>();
        services.AddSingleton(provider => provider.GetService<IConfiguration>()?.GetSection("EwelinkEnergyHistory")
            .Get<EwelinkEnergyHistoryOptions>() ?? new EwelinkEnergyHistoryOptions());
        services.AddScoped<IEwelinkEnergyArchive, EwelinkEnergyArchive>();
        services.AddScoped<EwelinkEnergyArchive>();
        services.AddScoped<IEwelinkStore, EwelinkStore>();
        services.AddScoped<IEwelinkRelayAudit, EwelinkRelayAudit>();
        services.AddHttpClient<EwelinkClient>(http =>
        {
            http.Timeout = TimeSpan.FromSeconds(10);
            http.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddScoped(provider => new EwelinkService(provider.GetRequiredService<EwelinkOptions>(),
            provider.GetRequiredService<EwelinkClient>(), provider.GetRequiredService<IEwelinkStore>(), provider.GetRequiredService<EwelinkGate>(),
            provider.GetRequiredService<EwelinkVault>(), provider.GetRequiredService<IMonitoringReader>(),
            provider.GetRequiredService<TelemetryWriter>(), provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IEwelinkRelayAudit>(), provider.GetRequiredService<EwelinkElectricalReporting>(),
            provider.GetRequiredService<EwelinkSocketLink>(), provider.GetRequiredService<ILogger<EwelinkService>>(),
            provider.GetRequiredService<IEwelinkEnergyArchive>(), provider.GetRequiredService<EwelinkEnergyHistoryOptions>()));
        services.AddHostedService<EwelinkWorker>();
        services.AddHostedService<EwelinkSocketWorker>();
        services.AddHostedService<EwelinkEnergyArchiveWorker>();
    }

    public bool IsSupportedRegion(string? region) => EwelinkClient.Host(region) is not null;
    public string AuthorizationUrl(string state) => client.Authorize(state);
    public Task<bool> SchemaReadyAsync(CancellationToken ct) => store.SchemaReadyAsync(ct);

    public async Task<EwelinkView> ViewAsync(string user, long property, bool manage, CancellationToken ct)
    {
        if (!options.IsConfigured) return new("notConfigured", false, null, null, [], []);
        if (!await SchemaReadyAsync(ct)) return new("waitingForSchema", false, null, null, [], []);
        var account = await store.AccountAsync(ct);
        if (account is null) return new("disconnected", manage, null, null, [], []);
        manage &= user == account.Owner;
        var rows = await store.DevicesAsync(account.Owner, ct);
        var reachable = account.Envelope is not null && account.Status != "reauthorizationRequired";
        var assigned = new List<EwelinkDeviceView>();
        foreach (var row in rows.Where(row => row.PropertyId == property))
        {
            var view = View(row, reachable) with
            {
                DeviceId = row.DeviceId, Icon = row.Icon ?? DefaultIcon(row.Device), RequiresRelayConfirmation = row.ConfirmationRequired,
                // Whether the hardware and protocol allow manual relay writes at all (not whether this viewer may send them).
                RelayCapable = row.Device.SupportsRelayWrites
            };
            if (manage)
            {
                var device = row.Device;
                var control = RelayControlStatus(row, device);
                view = view with
                {
                    CanWriteRelay = control == "enabled",
                    RelayCommand = control == "enabled" ? await relayAudit.LatestAsync(row.Id, property, ct) : null,
                    RelayControlStatus = control,
                    ElectricalReporting = (options.LiveElectricalConfigured || options.ElectricalCollectionConfigured) &&
                        EwelinkElectricalReporting.IsMeter(device)
                        ? electrical?.Status(device) : null,
                    // The manual hundredDaysKwh probe (prompt 0093): the operator, an owned UIID 5/32 meter, the socket enabled.
                    CanProbeEnergyHistory = options.EnableWebSocket && EwelinkElectricalReporting.IsMeter(device)
                };
            }
            assigned.Add(view);
        }
        if (!manage && assigned.Count == 0) return new("unavailableForProperty", false, null, null, [], []);
        return new(account.Status, manage, Utc(account.LastSuccess), manage ? Utc(account.NextSync) : null, assigned,
            manage ? rows.Where(row => row.PropertyId is null).Select(row => View(row, reachable)).ToArray() : [],
            Utc(account.LastAttempt), manage && reachable && options.LiveElectricalConfigured && electrical?.IsStopped == false &&
                assigned.Any(device => device.ElectricalReporting is not null));
    }

    /// <summary>The presentation kind when the device row has none: by model, never by name.</summary>
    internal static string DefaultIcon(EwelinkDevice device) =>
        device.Model == "THR320D" ? "thermostat" : device.HasRelay ? "relay" : "sensor";

    private EwelinkDeviceView View(EwelinkRow row, bool authorized)
    {
        var device = row.Device;
        var now = clock.GetUtcNow();
        var freshness = TimeSpan.FromMinutes(options.PollMinutes * 2 + 5);
        var quality = authorized ? Telemetry.Quality(device.SeenAt, now, freshness) : ReadingQuality.Stale;
        var relayQuality = device.RelayAt is null ? ReadingQuality.Missing :
            quality == ReadingQuality.Fresh && device.Connectivity == Connectivity.Online && device.RelayAt >= device.SeenAt &&
                Telemetry.Quality(device.RelayAt, now, freshness) == ReadingQuality.Fresh
                ? ReadingQuality.Fresh : ReadingQuality.Stale;
        var socketRelayAt = device.RelayAt is null || device.SocketRelayAt > device.RelayAt ? device.SocketRelayAt : null;
        var measurements = device.Measurements?.Select(item => new MetricReading(item.Key, Telemetry.Unit(item.Key),
            item.Value.ReceivedAt, item.Value.Value, null, null,
            quality == ReadingQuality.Fresh && device.Connectivity == Connectivity.Online && item.Value.Present
                ? Telemetry.Quality(item.Value.ReceivedAt, now, item.Value.FromSocket ? EwelinkSocketProtocol.Freshness : freshness)
                : ReadingQuality.Stale)).ToArray() ?? [];
        return new(row.Id, device.Name, device.Model, row.RoomId,
            quality == ReadingQuality.Fresh ? device.Connectivity : Connectivity.Unknown, device.SeenAt, quality,
            device.HasRelay, device.Relay, device.RelayAt, relayQuality, measurements, device.SupportedMetrics(),
            SocketMetrics: device.Measurements?.Where(item => item.Value.FromSocket).Select(item => item.Key).ToArray(),
            ServerReceivedMetrics: device.Measurements?.Where(item => item.Value.ServerReceived).Select(item => item.Key).ToArray(),
            ObservedRelay: socketRelayAt is null ? null : device.SocketRelay, ObservedRelayAt: socketRelayAt,
            ObservedRelayQuality: socketRelayAt is { } at && quality == ReadingQuality.Fresh && device.Connectivity == Connectivity.Online
                ? Telemetry.Quality(at, now, EwelinkSocketProtocol.Freshness) : ReadingQuality.Stale);
    }

    public async Task ConnectAsync(string owner, string code, string region, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var saved = await store.AccountAsync(ct);
            if (saved is not null && saved.Owner != owner) throw new EwelinkFailure("forbidden");
            if (saved?.Status is "rateLimited" or "quotaExceeded" or "accessOrQuotaLimited" &&
                Utc(saved.NextSync) > clock.GetUtcNow()) throw new EwelinkFailure(saved.Status);
            ct.ThrowIfCancellationRequested();
            var tokens = await client.ExchangeAsync(code, region, CancellationToken.None);
            await store.SaveTokensAsync(owner, await vault.SealAsync(owner, options.AppId!, tokens, CancellationToken.None), CancellationToken.None);
            if (saved?.NextSync is null || Utc(saved.NextSync) <= clock.GetUtcNow())
                await SyncAccountAsync(owner, tokens, ct);
        }
        finally { gate.Release(); }
    }

    public async Task DisconnectAsync(string owner, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if ((await store.AccountAsync(ct))?.Owner != owner) throw new EwelinkFailure("forbidden");
            await store.SaveTokensAsync(owner, null, ct);
        }
        finally { gate.Release(); }
    }

    public async Task AssignAsync(string owner, long property, string id, long? room, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if ((await store.AccountAsync(ct))?.Owner != owner ||
                !await permissions.CanReadAsync(owner, property, ct)) throw new EwelinkFailure("forbidden");
            var row = (await store.DevicesAsync(owner, ct)).SingleOrDefault(item =>
                item.Id == id && (item.PropertyId is null || item.PropertyId == property));
            if (row is null) throw new EwelinkFailure("notFound");
            await store.AssignAsync(row, owner, property, room, ct);
            await IngestAsync(property, room, row.Device, includeRelay: true, ct);
        }
        finally { gate.Release(); }
    }

    public async Task SyncAsync(string? owner, CancellationToken ct)
    {
        if (!await gate.WaitAsync(0, ct))
        {
            if (owner is not null) throw new EwelinkFailure("syncDeferred");
            return;
        }
        try
        {
            var account = await store.AccountAsync(ct);
            if (owner is not null && account?.Owner != owner) throw new EwelinkFailure("forbidden");
            if (account?.Envelope is null || account.Status == "reauthorizationRequired")
            {
                if (owner is not null) throw new EwelinkFailure(account?.Status ?? "disconnected");
                return;
            }
            var now = clock.GetUtcNow();
            var next = Utc(account.NextSync);
            var lastAttempt = Utc(account.LastAttempt);
            var regularSchedule = account.Status is ("connected" or "partial") &&
                (lastAttempt is null || lastAttempt <= Utc(account.LastSuccess));
            if (next > now && (owner is null || !regularSchedule))
            {
                if (owner is not null)
                    throw new EwelinkFailure(account.Status is "rateLimited" or "quotaExceeded" or "accessOrQuotaLimited"
                        ? account.Status : "syncDeferred", next);
                return;
            }
            if (owner is not null && lastAttempt?.AddMinutes(1) is { } manualAllowedAt && manualAllowedAt > now)
                throw new EwelinkFailure("syncDeferred", manualAllowedAt);
            EwelinkTokens tokens;
            try { tokens = vault.Open(account.Owner, options.AppId!, account.Envelope); }
            catch (EwelinkFailure error)
            {
                await ReportFailureAsync(account.Owner, error, ct);
                throw;
            }
            await SyncAccountAsync(account.Owner, tokens, ct);
        }
        finally { gate.Release(); }
    }

    private async Task SyncAccountAsync(string owner, EwelinkTokens tokens, CancellationToken ct)
    {
        try
        {
            var attempt = clock.GetUtcNow();
            await store.ReportAsync(owner, "syncing", null, attempt + FailureDelay, ct, attempt);
            var refreshed = tokens.AccessExpires <= clock.GetUtcNow().AddMinutes(5);
            if (refreshed) tokens = await RefreshAsync(owner, tokens, ct);
            EwelinkInventory inventory;
            try { inventory = await client.DiscoverAsync(tokens, ct); }
            catch (EwelinkFailure error) when (error.Status == "reauthorizationRequired" && !refreshed)
            {
                tokens = await RefreshAsync(owner, tokens, ct);
                inventory = await client.DiscoverAsync(tokens, ct);
            }
            if (options.EnableWebSocket && inventory.AccountKey != tokens.AccountKey)
                await store.SaveTokensAsync(owner, await vault.SealAsync(owner, options.AppId!, tokens with { AccountKey = inventory.AccountKey }, ct), ct);
            var previous = (await store.DevicesAsync(owner, ct)).ToDictionary(row => row.ExternalId, StringComparer.Ordinal);
            foreach (var device in inventory.Devices)
            {
                previous.TryGetValue(device.ExternalId, out var row);
                var snapshot = EwelinkMapping.Merge(device, row?.Device);
                await store.SaveAsync(owner, snapshot, ct);
                if (row?.PropertyId is { } property && await permissions.CanReadAsync(owner, property, ct))
                {
                    await IngestAsync(property, row.RoomId, snapshot, device.RelayAt is not null, ct);
                    if (options.EnableWrites && device.Relay is { } relay && device.RelayAt is { } at)
                        await relayAudit.ReconcileAsync(row.Id, property, relay, at, ct);
                }
            }
            var now = clock.GetUtcNow();
            await store.ReportAsync(owner, inventory.Partial ? "partial" : "connected", now, now.AddMinutes(options.PollMinutes), ct);
        }
        catch (EwelinkFailure error)
        {
            await ReportFailureAsync(owner, error, ct);
            throw;
        }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            var safe = new EwelinkFailure("unavailable");
            await ReportFailureAsync(owner, safe, ct);
            throw safe;
        }
    }

    private async Task<EwelinkTokens> RefreshAsync(string owner, EwelinkTokens current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tokens = await client.RefreshAsync(current, CancellationToken.None);
        await store.SaveTokensAsync(owner, await vault.SealAsync(owner, options.AppId!, tokens, CancellationToken.None), CancellationToken.None);
        return tokens;
    }

    private Task ReportFailureAsync(string owner, EwelinkFailure error, CancellationToken ct)
    {
        var minimum = clock.GetUtcNow() + FailureDelay;
        return store.ReportAsync(owner, error.Status, null, error.RetryAt > minimum ? error.RetryAt.Value : minimum, ct);
    }

    private TimeSpan FailureDelay => TimeSpan.FromMinutes(Math.Max(30, options.PollMinutes));

    private Task IngestAsync(long property, long? room, EwelinkDevice device, bool includeRelay, CancellationToken ct,
        IReadOnlyList<Sample>? observations = null)
    {
        var (inventory, batch) = device.Telemetry(includeRelay, observations);
        return writer.StoreCloudDeviceAsync("ewelink", property, room, inventory, batch, ct);
    }
}

internal sealed class EwelinkWorker(IServiceScopeFactory scopes, EwelinkOptions options, TimeProvider clock,
    ILogger<EwelinkWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.IsConfigured) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var integration = scope.ServiceProvider.GetRequiredService<EwelinkService>();
                if (await integration.SchemaReadyAsync(ct)) await integration.SyncAsync(null, ct);
            }
            catch (EwelinkFailure error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("eWeLink synchronization deferred with {Status}.", error.Status);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("eWeLink synchronization deferred with {ErrorType}.", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
