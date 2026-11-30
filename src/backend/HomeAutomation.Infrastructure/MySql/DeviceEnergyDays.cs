using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

public sealed class DeviceEnergyOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>How often a device's day is recomputed; never below 15 minutes.</summary>
    public int RefreshMinutes { get; set; } = 15;
    public TimeSpan Interval => TimeSpan.FromMinutes(Math.Max(15, RefreshMinutes));
}

/// <summary>
/// Daily energy per device from stored telemetry (migration 025). It reuses History's day buckets: a device energy counter
/// gives measured energy; otherwise active power integrated over covered time gives an estimate with its coverage. It reads
/// only the database, so it never adds provider requests. Today's value is recomputed at most once per refresh interval per
/// device; yesterday is finalized once after the local midnight.
/// </summary>
public sealed class DeviceEnergyDays(Database database, Migrations migrations, TimeProvider clock, DeviceEnergyOptions options)
    : IDeviceEnergyDays
{
    /// <summary>Devices whose day is kept: eWeLink relays and meters for now.</summary>
    private const string Scope = "d.inventory_key LIKE 'ewelink:%'";

    /// <summary>Measured counter energy wins; otherwise the power estimate; never both.</summary>
    internal static DeviceEnergyDay Summarize(long device, DateOnly date, TimeWindow day, HistoryBucket? counter, HistoryBucket? power,
        DateTimeOffset now)
    {
        var start = new DateTimeOffset(day.Start, TimeSpan.Zero);
        var end = new DateTimeOffset(day.End, TimeSpan.Zero);
        var elapsed = (int)Math.Max(0, ((now < end ? now : end) - start).TotalSeconds);
        DeviceEnergyDay Day(string source, double? wh, string status, HistoryBucket? bucket) => new(device, date, source,
            wh is { } value ? Math.Round((decimal)value / 1000m, 4) : null, status, Math.Round(bucket?.Coverage ?? 0, 5),
            (int)Math.Round(bucket?.CoveredSeconds ?? 0), elapsed, start, end, now);
        if (counter?.Energy is { Basis: "counter", Wh: { } measured } energy && energy.Status is "measured" or "incomplete")
            return Day("measured", measured, energy.Status, counter);
        if (power?.Energy is { Basis: "powerIntegration", PositiveWh: { } estimated } estimate && estimate.Status is "estimated" or "incomplete")
            return Day("estimated", estimated, estimate.Status, power);
        return Day("none", null, "noData", power ?? counter);
    }

    public async Task<IReadOnlyDictionary<long, DeviceEnergyDay>> TodayAsync(long propertyId, CancellationToken ct)
    {
        if (!await migrations.VerifyDeviceEnergyAsync(ct)) return new Dictionary<long, DeviceEnergyDay>();
        await using var db = await database.OpenAsync(ct);
        var zoneId = await db.QuerySingleOrDefaultAsync<string>(Query("SELECT time_zone FROM properties WHERE id=@propertyId", ct, new { propertyId }));
        if (zoneId is null || TelemetryHoldPolicy.Zone(zoneId) is not { } zone) return new Dictionary<long, DeviceEnergyDay>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        var rows = await db.QueryAsync<Row>(Query("""
            SELECT device_id AS DeviceId,local_date AS LocalDate,source AS Source,kwh AS Kwh,status AS Status,coverage AS Coverage,
                   covered_seconds AS CoveredSeconds,elapsed_seconds AS ElapsedSeconds,day_start_utc AS DayStart,day_end_utc AS DayEnd,
                   computed_at_utc AS ComputedAt
            FROM device_energy_days WHERE property_id=@propertyId AND local_date=@today
            """, ct, new { propertyId, today = today.ToDateTime(TimeOnly.MinValue) }));
        return rows.ToDictionary(row => row.DeviceId, row => row.Day());
    }

    /// <summary>Recomputes the property's due device-days. Returns how many rows were written.</summary>
    public async Task<int> RefreshPropertyAsync(long propertyId, ITelemetryHistory history, CancellationToken ct)
    {
        if (!await migrations.VerifyDeviceEnergyAsync(ct) || !await migrations.VerifyTelemetryHistoryAsync(ct)) return 0;
        await using var db = await database.OpenAsync(ct);
        var zoneId = await db.QuerySingleOrDefaultAsync<string>(Query(
            "SELECT time_zone FROM properties WHERE id=@propertyId AND deleted_at_utc IS NULL", ct, new { propertyId }));
        if (zoneId is null || TelemetryHoldPolicy.Zone(zoneId) is not { } zone) return 0;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var devices = (await db.QueryAsync<long>(Query($"""
            SELECT d.id FROM devices d WHERE d.property_id=@propertyId AND d.retired_at_utc IS NULL AND {Scope}
            """, ct, new { propertyId }))).ToArray();
        var stored = (await db.QueryAsync<(long DeviceId, DateTime LocalDate, DateTime ComputedAt, DateTime DayEnd)>(Query("""
            SELECT device_id, local_date, computed_at_utc, day_end_utc FROM device_energy_days
            WHERE property_id=@propertyId AND local_date>=@yesterday
            """, ct, new { propertyId, yesterday = today.AddDays(-1).ToDateTime(TimeOnly.MinValue) })))
            .ToDictionary(row => (row.DeviceId, DateOnly.FromDateTime(row.LocalDate)), row => (row.ComputedAt, row.DayEnd));

        var written = 0;
        foreach (var device in devices)
            foreach (var date in new[] { today.AddDays(-1), today })
            {
                var known = stored.TryGetValue((device, date), out var row);
                // Today: at most once per interval. Yesterday: once more after its end, so its final value is kept.
                var due = date == today
                    ? !known || now.UtcDateTime - row.ComputedAt >= options.Interval
                    : known && row.ComputedAt < row.DayEnd;
                if (!due) continue;
                await WriteAsync(db, propertyId, await ComputeAsync(propertyId, device, date, zone, history, now, ct), ct);
                written++;
            }
        return written;
    }

    internal static async Task<DeviceEnergyDay> ComputeAsync(long propertyId, long device, DateOnly date, TimeZoneInfo zone,
        ITelemetryHistory history, DateTimeOffset now, CancellationToken ct)
    {
        var day = CalendarDays.Day(date, zone);
        async Task<HistoryBucket?> Bucket(Metric metric)
        {
            var read = await history.ReadAsync(propertyId, new HistoryQuery(new(null, device, null, null, metric), HistoryResolution.Day,
                new DateTimeOffset(day.Start, TimeSpan.Zero), new DateTimeOffset(day.End, TimeSpan.Zero), date, date), ct);
            return read is { Status: HistoryReadStatus.Found, Result.Buckets: [var bucket, ..] } ? bucket : null;
        }
        return Summarize(device, date, day, await Bucket(Metric.Energy), await Bucket(Metric.ActivePower), now);
    }

    private static Task WriteAsync(MySqlConnection db, long propertyId, DeviceEnergyDay day, CancellationToken ct) =>
        db.ExecuteAsync(Query("""
            INSERT INTO device_energy_days(device_id,property_id,local_date,source,kwh,status,coverage,covered_seconds,elapsed_seconds,
                day_start_utc,day_end_utc,computed_at_utc)
            VALUES(@DeviceId,@propertyId,@Date,@Source,@Kwh,@Status,@Coverage,@CoveredSeconds,@ElapsedSeconds,@DayStart,@DayEnd,@ComputedAt) AS incoming
            ON DUPLICATE KEY UPDATE property_id=incoming.property_id,source=incoming.source,kwh=incoming.kwh,status=incoming.status,
                coverage=incoming.coverage,covered_seconds=incoming.covered_seconds,elapsed_seconds=incoming.elapsed_seconds,
                day_start_utc=incoming.day_start_utc,day_end_utc=incoming.day_end_utc,computed_at_utc=incoming.computed_at_utc
            """, ct, new
        {
            day.DeviceId, propertyId, Date = day.Date.ToDateTime(TimeOnly.MinValue), day.Source, day.Kwh, day.Status, day.Coverage,
            day.CoveredSeconds, day.ElapsedSeconds, DayStart = day.DayStart.UtcDateTime, DayEnd = day.DayEnd.UtcDateTime,
            ComputedAt = day.ComputedAt.UtcDateTime
        }));

    /// <summary>Properties that hold devices in scope.</summary>
    internal async Task<IReadOnlyList<long>> PropertiesAsync(CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        return (await db.QueryAsync<long>(Query($"""
            SELECT DISTINCT d.property_id FROM devices d JOIN properties p ON p.id=d.property_id
            WHERE p.deleted_at_utc IS NULL AND d.retired_at_utc IS NULL AND {Scope}
            """, ct))).ToArray();
    }

    private sealed record Row(long DeviceId, DateTime LocalDate, string Source, decimal? Kwh, string Status, decimal Coverage,
        uint CoveredSeconds, uint ElapsedSeconds, DateTime DayStart, DateTime DayEnd, DateTime ComputedAt)
    {
        public DeviceEnergyDay Day() => new(DeviceId, DateOnly.FromDateTime(LocalDate), Source, Kwh, Status, (double)Coverage,
            (int)CoveredSeconds, (int)ElapsedSeconds, new(DayStart, TimeSpan.Zero), new(DayEnd, TimeSpan.Zero), new(ComputedAt, TimeSpan.Zero));
    }
}

/// <summary>Recomputes daily device energy every refresh interval (15 minutes by default) from stored telemetry only.</summary>
public sealed class DeviceEnergyWorker(IServiceScopeFactory scopes, DeviceEnergyOptions options, TimeProvider clock,
    ILogger<DeviceEnergyWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.Enabled) return;
        try { await Task.Delay(TimeSpan.FromMinutes(1), clock, ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnceAsync(ct); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(6310, "Daily device energy was not refreshed: {Error}.", error.GetType().Name);
            }
            try { await Task.Delay(options.Interval, clock, ct); } catch (OperationCanceledException) { return; }
        }
    }

    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<DeviceEnergyDays>();
        var history = scope.ServiceProvider.GetRequiredService<ITelemetryHistory>();
        var written = 0;
        foreach (var property in await store.PropertiesAsync(ct)) written += await store.RefreshPropertyAsync(property, history, ct);
        return written;
    }
}

public static class DeviceEnergyRegistration
{
    public static IServiceCollection AddDeviceEnergyDays(this IServiceCollection services)
    {
        services.AddOptions<DeviceEnergyOptions>().BindConfiguration("DeviceEnergy");
        services.AddSingleton(provider => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<DeviceEnergyOptions>>().Value);
        services.AddScoped<DeviceEnergyDays>();
        services.AddScoped<IDeviceEnergyDays>(provider => provider.GetRequiredService<DeviceEnergyDays>());
        services.AddHostedService<DeviceEnergyWorker>();
        return services;
    }
}
