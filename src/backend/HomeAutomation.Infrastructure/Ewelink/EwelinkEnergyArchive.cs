using Dapper;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Ewelink;

/// <summary>The daily eWeLink energy-history archive (prompt 0094). Off by default: <c>EwelinkEnergyHistory:Enabled</c>.</summary>
public sealed class EwelinkEnergyHistoryOptions
{
    public bool Enabled { get; set; }
}

/// <summary>One measured, closed local day.</summary>
public sealed record EwelinkMeasuredDay(DateOnly Date, decimal Kwh);

/// <summary>What one archive write did. <see cref="Changed"/> lists device values that differ from earlier device values.</summary>
public sealed record EwelinkArchiveSave(int Inserted, int Updated, int ReplacedExport, int Unchanged, DateOnly? Oldest, DateOnly? Newest,
    IReadOnlyList<(DateOnly Date, decimal Previous, decimal Current)> Changed);

/// <summary>What an export import does or would do (dry run): only missing days are inserted.</summary>
public sealed record EwelinkExportImport(int InFile, int InWindow, int Inserted, int AlreadyStored, decimal InsertedKwh,
    DateOnly WindowStart, DateOnly WindowEnd, long PropertyId);

public interface IEwelinkEnergyArchive
{
    Task<bool> ReadyAsync(CancellationToken ct);
    Task<TimeZoneInfo> ZoneAsync(long property, CancellationToken ct);
    Task<EwelinkArchiveSave> SaveDeviceDaysAsync(long device, long property, IReadOnlyList<EwelinkMeasuredDay> days, double? deviceTimeZone,
        DateTimeOffset at, CancellationToken ct);
    Task<IReadOnlyDictionary<long, DateTimeOffset>> LastFetchedAsync(IReadOnlyCollection<long> devices, CancellationToken ct);
}

/// <summary>
/// Measured daily device energy in <c>device_energy_measured_days</c> (migration 032), apart from the power estimates in
/// <c>device_energy_days</c>. A device value is inserted, replaces an export value, and updates an earlier device value only when it
/// differs by more than 0.005 kWh. Today's open day is never written (callers pass closed days only).
/// </summary>
public sealed class EwelinkEnergyArchive(Database database, Migrations migrations) : IEwelinkEnergyArchive
{
    internal const decimal Tolerance = 0.005m;

    public Task<bool> ReadyAsync(CancellationToken ct) => migrations.VerifyMeasuredEnergyAsync(ct);

    public async Task<TimeZoneInfo> ZoneAsync(long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        return EwelinkEnergyHistory.Zone(await db.QuerySingleOrDefaultAsync<string>(Query(
            "SELECT time_zone FROM properties WHERE id=@property", ct, new { property })));
    }

    public async Task<EwelinkArchiveSave> SaveDeviceDaysAsync(long device, long property, IReadOnlyList<EwelinkMeasuredDay> days,
        double? deviceTimeZone, DateTimeOffset at, CancellationToken ct)
    {
        if (days.Count == 0) return new(0, 0, 0, 0, null, null, []);
        await using var db = await database.OpenAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        var dates = days.Select(day => day.Date.ToDateTime(TimeOnly.MinValue)).ToArray();
        var stored = (await db.QueryAsync<(DateTime Date, decimal Kwh, string Source)>(Query("""
            SELECT local_date, kwh, source FROM device_energy_measured_days WHERE device_id=@device AND local_date IN @dates FOR UPDATE
            """, ct, new { device, dates }, transaction))).ToDictionary(row => DateOnly.FromDateTime(row.Date));
        int inserted = 0, updated = 0, replaced = 0, unchanged = 0;
        var changed = new List<(DateOnly, decimal, decimal)>();
        var now = at.UtcDateTime;
        foreach (var day in days.DistinctBy(day => day.Date))
        {
            var args = new
            {
                device, property, date = day.Date.ToDateTime(TimeOnly.MinValue), kwh = day.Kwh, now,
                zone = deviceTimeZone is { } hours ? (decimal?)Math.Round((decimal)hours, 2) : null
            };
            if (!stored.TryGetValue(day.Date, out var previous))
            {
                await db.ExecuteAsync(Query("""
                    INSERT INTO device_energy_measured_days(device_id,property_id,local_date,kwh,source,fetched_at_utc,updated_at_utc,device_time_zone)
                    VALUES(@device,@property,@date,@kwh,'device',@now,@now,@zone)
                    """, ct, args, transaction));
                inserted++;
            }
            else if (previous.Source == "device" && Math.Abs(previous.Kwh - day.Kwh) <= Tolerance)
            {
                await db.ExecuteAsync(Query("""
                    UPDATE device_energy_measured_days SET fetched_at_utc=@now, device_time_zone=COALESCE(@zone, device_time_zone)
                    WHERE device_id=@device AND local_date=@date
                    """, ct, args, transaction));
                unchanged++;
            }
            else
            {
                await db.ExecuteAsync(Query("""
                    UPDATE device_energy_measured_days SET kwh=@kwh, source='device', fetched_at_utc=@now, updated_at_utc=@now,
                        device_time_zone=COALESCE(@zone, device_time_zone), property_id=@property
                    WHERE device_id=@device AND local_date=@date
                    """, ct, args, transaction));
                if (previous.Source == "export") replaced++;
                else
                {
                    updated++;
                    changed.Add((day.Date, previous.Kwh, day.Kwh));
                }
            }
        }
        await transaction.CommitAsync(ct);
        return new(inserted, updated, replaced, unchanged, days.Min(day => day.Date), days.Max(day => day.Date), changed);
    }

    public async Task<IReadOnlyDictionary<long, DateTimeOffset>> LastFetchedAsync(IReadOnlyCollection<long> devices, CancellationToken ct)
    {
        if (devices.Count == 0) return new Dictionary<long, DateTimeOffset>();
        await using var db = await database.OpenAsync(ct);
        return (await db.QueryAsync<(long Device, DateTime At)>(Query("""
            SELECT device_id, MAX(fetched_at_utc) FROM device_energy_measured_days
            WHERE device_id IN @devices AND fetched_at_utc IS NOT NULL GROUP BY device_id
            """, ct, new { devices }))).ToDictionary(row => row.Device, row => new DateTimeOffset(row.At, TimeSpan.Zero));
    }

    /// <summary>
    /// Imports an eWeLink app export for one current eWeLink device: only days from <paramref name="exportedOn"/> − 99 to
    /// <paramref name="exportedOn"/> − 1 (older days are outside the relay's buffer, the export day is open), and only days not
    /// already stored (from the device or an earlier import). A dry run reads and reports without writing.
    /// </summary>
    public async Task<EwelinkExportImport> ImportExportAsync(long device, IReadOnlyList<EwelinkMeasuredDay> days, DateOnly exportedOn,
        bool dryRun, DateTimeOffset at, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var property = await db.QuerySingleOrDefaultAsync<long?>(Query("""
            SELECT property_id FROM devices WHERE id=@device AND retired_at_utc IS NULL AND inventory_key LIKE 'ewelink:%'
            """, ct, new { device })) ?? throw new InvalidOperationException($"Device {device} is not a current eWeLink device.");
        var start = exportedOn.AddDays(-(EwelinkEnergyHistory.MaximumDays - 1));
        var end = exportedOn.AddDays(-1);
        var window = days.Where(day => day.Date >= start && day.Date <= end).DistinctBy(day => day.Date).ToArray();
        await using var transaction = await db.BeginTransactionAsync(ct);
        var existing = (await db.QueryAsync<DateTime>(Query("""
            SELECT local_date FROM device_energy_measured_days WHERE device_id=@device AND local_date BETWEEN @from AND @to FOR UPDATE
            """, ct, new { device, from = start.ToDateTime(TimeOnly.MinValue), to = end.ToDateTime(TimeOnly.MinValue) }, transaction)))
            .Select(DateOnly.FromDateTime).ToHashSet();
        var missing = window.Where(day => !existing.Contains(day.Date)).ToArray();
        if (!dryRun)
            foreach (var day in missing)
                await db.ExecuteAsync(Query("""
                    INSERT INTO device_energy_measured_days(device_id,property_id,local_date,kwh,source,imported_at_utc,updated_at_utc)
                    VALUES(@device,@property,@date,@kwh,'export',@now,@now)
                    """, ct, new { device, property, date = day.Date.ToDateTime(TimeOnly.MinValue), kwh = day.Kwh, now = at.UtcDateTime }, transaction));
        if (dryRun) await transaction.RollbackAsync(ct);
        else await transaction.CommitAsync(ct);
        return new(days.Count, window.Length, missing.Length, window.Length - missing.Length, missing.Sum(day => day.Kwh), start, end, property);
    }

    /// <summary>Measured kWh per device and date in a range, for daily energy; empty before migration 032.</summary>
    internal static async Task<IReadOnlyDictionary<(long Device, DateOnly Date), decimal>> MeasuredAsync(MySqlConnection db,
        IReadOnlyCollection<long> devices, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (devices.Count == 0) return new Dictionary<(long, DateOnly), decimal>();
        try { return await ReadMeasuredAsync(db, devices, from, to, ct); }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
        {
            return new Dictionary<(long, DateOnly), decimal>();
        }
    }

    private static async Task<IReadOnlyDictionary<(long Device, DateOnly Date), decimal>> ReadMeasuredAsync(MySqlConnection db,
        IReadOnlyCollection<long> devices, DateOnly from, DateOnly to, CancellationToken ct)
    {
        return (await db.QueryAsync<(long Device, DateTime Date, decimal Kwh)>(Query("""
            SELECT device_id, local_date, kwh FROM device_energy_measured_days
            WHERE device_id IN @devices AND local_date BETWEEN @from AND @to
            """, ct, new { devices, from = from.ToDateTime(TimeOnly.MinValue), to = to.ToDateTime(TimeOnly.MinValue) })))
            .ToDictionary(row => (row.Device, DateOnly.FromDateTime(row.Date)), row => row.Kwh);
    }
}

/// <summary>A meter the archive may fetch, with the inputs its schedule needs.</summary>
internal sealed record EwelinkArchiveCandidate(string Owner, string RowId, string ExternalId, string Name, long DeviceId, long PropertyId, bool Online,
    TimeZoneInfo Zone, DateTimeOffset? LastFetched);

/// <summary>One archive attempt: ok (stored), a probe failure status, or a refusal (not counted as an attempt when Sent is false).</summary>
internal sealed record EwelinkArchiveOutcome(string Status, bool Sent, EwelinkArchiveSave? Saved = null, int? ProviderCode = null);

internal interface IEwelinkEnergyArchiveSource
{
    Task<IReadOnlyList<EwelinkArchiveCandidate>> CandidatesAsync(CancellationToken ct);
    Task<EwelinkArchiveOutcome> ArchiveAsync(EwelinkArchiveCandidate candidate, CancellationToken ct);
}

public sealed partial class EwelinkService : IEwelinkEnergyArchiveSource
{
    /// <summary>
    /// Owned UIID 5/32 meters assigned to a readable property with a current device row (not retired), for the account owner.
    /// Offline or stale meters are listed with <c>Online</c> false so the schedule can skip them quietly.
    /// </summary>
    async Task<IReadOnlyList<EwelinkArchiveCandidate>> IEwelinkEnergyArchiveSource.CandidatesAsync(CancellationToken ct)
    {
        if (archive is null || !options.EnableWebSocket || !await archive.ReadyAsync(ct)) return [];
        var account = await store.AccountAsync(ct);
        if (account?.Envelope is null || account.Status == "reauthorizationRequired") return [];
        var rows = (await store.DevicesAsync(account.Owner, ct))
            .Where(row => row is { PropertyId: not null, DeviceId: not null } && EwelinkElectricalReporting.IsMeter(row.Device)).ToArray();
        var fetched = await archive.LastFetchedAsync(rows.Select(row => row.DeviceId!.Value).ToArray(), ct);
        var zones = new Dictionary<long, TimeZoneInfo>();
        var candidates = new List<EwelinkArchiveCandidate>();
        foreach (var row in rows)
        {
            var property = row.PropertyId!.Value;
            if (!await permissions.CanReadAsync(account.Owner, property, ct)) continue;
            if (!zones.TryGetValue(property, out var zone)) zones[property] = zone = await archive.ZoneAsync(property, ct);
            candidates.Add(new(account.Owner, row.Id, row.ExternalId, row.Device.Name, row.DeviceId!.Value, property, EligibleMeter(row.Device), zone,
                fetched.TryGetValue(row.DeviceId.Value, out var at) ? at : null));
        }
        return candidates;
    }

    /// <summary>
    /// Fetches and stores one meter's closed days. A probe that already returned data today (property-local) is reused without a new
    /// request. Failures are returned, never retried here.
    /// </summary>
    async Task<EwelinkArchiveOutcome> IEwelinkEnergyArchiveSource.ArchiveAsync(EwelinkArchiveCandidate candidate, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        string data;
        DateTimeOffset at;
        EwelinkRow row;
        var sent = false;
        if (link?.LastProbe(candidate.ExternalId) is { } probe &&
            EwelinkEnergyHistory.Today(probe.At, candidate.Zone) == EwelinkEnergyHistory.Today(now, candidate.Zone) &&
            (await store.DevicesAsync(candidate.Owner, ct)).SingleOrDefault(item => item.Id == candidate.RowId) is { } known)
            (data, at, row) = (probe.Data, probe.At, known);
        else
        {
            EwelinkEnergyHistoryReply reply;
            try { (reply, row, at) = await RequestEnergyHistoryAsync(candidate.Owner, candidate.PropertyId, candidate.RowId, ct); }
            catch (EwelinkFailure failure) { return new(failure.Status, false); }
            sent = true;
            if (reply.Status != "ok") return new(reply.Status, true, ProviderCode: reply.ProviderCode);
            data = reply.Data!;
            link?.ProbeSucceeded(candidate.ExternalId, data, at);
        }
        var decoded = EwelinkEnergyHistory.Decode(data);
        if (decoded.Error is not null) return new("invalidData", sent);
        var saved = await archive!.SaveDeviceDaysAsync(candidate.DeviceId, candidate.PropertyId,
            EwelinkEnergyHistory.ClosedDays(decoded, at, candidate.Zone), row.Device.TimeZone, at, ct);
        LogArchive(logger, row, candidate.DeviceId, sent ? "device" : "earlier probe", saved);
        return new("ok", sent, saved);
    }
}

/// <summary>
/// The daily schedule of the archive. A meter is due when it has no successful fetch for the current property-local day; it is
/// never fetched between 23:50 and 00:30 local time, so the day boundary is unambiguous. One meter at a time with 30 seconds
/// between requests; after a failure (504, timeout, noData, invalidData) another try one hour later, at most three tries per meter
/// per day. Offline meters are skipped with one Information line per day.
/// </summary>
internal sealed class EwelinkEnergyArchiveSchedule(TimeProvider clock, ILogger logger, Func<TimeSpan, CancellationToken, Task>? wait = null)
{
    internal const int MaximumAttempts = 3;
    internal static readonly TimeSpan Spacing = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromHours(1);
    internal static readonly TimeOnly QuietStart = new(23, 50);
    internal static readonly TimeOnly QuietEnd = new(0, 30);
    private readonly Dictionary<(long Device, DateOnly Day), (int Attempts, DateTimeOffset NextTry)> tries = [];
    private readonly HashSet<(long Device, DateOnly Day)> reportedOffline = [];
    private readonly Func<TimeSpan, CancellationToken, Task> wait = wait ?? ((delay, ct) => Task.Delay(delay, clock, ct));

    internal static bool Quiet(TimeOnly local) => local >= QuietStart || local < QuietEnd;

    /// <summary>Runs one pass; returns how many requests were sent.</summary>
    public async Task<int> RunAsync(IEwelinkEnergyArchiveSource source, CancellationToken ct)
    {
        var sent = 0;
        foreach (var candidate in await source.CandidatesAsync(ct))
        {
            var now = clock.GetUtcNow();
            var local = TimeZoneInfo.ConvertTime(now, candidate.Zone);
            var today = DateOnly.FromDateTime(local.DateTime);
            if (Quiet(TimeOnly.FromDateTime(local.DateTime))) continue;
            if (candidate.LastFetched is { } last && EwelinkEnergyHistory.Today(last, candidate.Zone) >= today) continue;
            if (!candidate.Online)
            {
                if (reportedOffline.Add((candidate.DeviceId, today)))
                    logger.LogInformation("eWeLink energy history archive skips device {DeviceId} ({DeviceName}) today: offline or not fresh.",
                        candidate.DeviceId, candidate.Name);
                continue;
            }
            var key = (candidate.DeviceId, today);
            if (tries.TryGetValue(key, out var state) && (state.Attempts >= MaximumAttempts || state.NextTry > now)) continue;
            if (sent > 0) await wait(Spacing, ct);
            var outcome = await source.ArchiveAsync(candidate, ct);
            if (outcome.Sent) sent++;
            if (outcome.Status == "ok") continue;
            if (!outcome.Sent)
            {
                // A refusal before sending (socket down, rate limit, budget) is not a try; the next hourly pass asks again.
                logger.LogInformation("eWeLink energy history archive deferred device {DeviceId} ({DeviceName}): {Status}.",
                    candidate.DeviceId, candidate.Name, outcome.Status);
                if (outcome.Status is "socketUnavailable" or "quotaExceeded") break;
                continue;
            }
            var attempts = (tries.TryGetValue(key, out var previous) ? previous.Attempts : 0) + 1;
            tries[key] = (attempts, clock.GetUtcNow() + RetryDelay);
            logger.LogWarning("eWeLink energy history archive try {Attempt} of {Maximum} for device {DeviceId} ({DeviceName}) failed: {Status}, CoolKit code {ProviderCode}.",
                attempts, MaximumAttempts, candidate.DeviceId, candidate.Name, outcome.Status, outcome.ProviderCode);
        }
        foreach (var old in tries.Keys.Where(item => item.Day < DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-2)).ToArray())
            tries.Remove(old);
        reportedOffline.RemoveWhere(item => item.Day < DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-2));
        return sent;
    }

    /// <summary>The next pass: in an hour, or at the next 00:30 in <paramref name="zone"/> when that comes first.</summary>
    internal static TimeSpan NextDelay(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var date = DateOnly.FromDateTime(local.DateTime);
        var target = date.ToDateTime(QuietEnd);
        if (target <= local.DateTime) target = date.AddDays(1).ToDateTime(QuietEnd);
        var next = new DateTimeOffset(target, zone.GetUtcOffset(target)).AddSeconds(5);
        var delay = next - now;
        return delay < RetryDelay ? (delay < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : delay) : RetryDelay;
    }
}

/// <summary>Runs the archive at start-up (after a minute), every hour and just after 00:30 local time, while enabled.</summary>
internal sealed class EwelinkEnergyArchiveWorker(IServiceScopeFactory scopes, EwelinkEnergyHistoryOptions options, EwelinkOptions ewelink,
    TimeProvider clock, ILogger<EwelinkEnergyArchiveWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.Enabled || !ewelink.IsConfigured) return;
        if (!ewelink.EnableWebSocket)
        {
            logger.LogWarning("The eWeLink energy history archive is enabled but needs Ewelink:EnableWebSocket; it does not run.");
            return;
        }
        logger.LogInformation("eWeLink energy history archive enabled: one fetch per meter per local day after 00:30.");
        var schedule = new EwelinkEnergyArchiveSchedule(clock, logger);
        try { await Task.Delay(TimeSpan.FromMinutes(1), clock, ct); } catch (OperationCanceledException) { return; }
        var zone = EwelinkEnergyHistory.Zone(null);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var source = (IEwelinkEnergyArchiveSource)scope.ServiceProvider.GetRequiredService<EwelinkService>();
                await schedule.RunAsync(source, ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning("The eWeLink energy history archive pass failed: {Error}.", error.GetType().Name);
            }
            try { await Task.Delay(EwelinkEnergyArchiveSchedule.NextDelay(clock.GetUtcNow(), zone), clock, ct); }
            catch (OperationCanceledException) { return; }
        }
    }
}
