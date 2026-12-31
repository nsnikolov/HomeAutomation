using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HomeAutomation.Infrastructure.Ewelink;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

/// <summary>
/// The property's energy report (migration 030). A day is computed from stored telemetry only, through History's day buckets, so it never
/// adds provider requests and follows the property's local day across clock changes:
/// <list type="bullet">
/// <item>solar, consumption and battery discharge: the Growatt daily counters of every inverter (measured);</item>
/// <item>grid import: AC input power of every inverter integrated over the covered time (an estimate with its coverage; there is no counter);</item>
/// <item>battery charge: the charging part of the inverters' battery power, integrated (an estimate);</item>
/// <item>eWeLink devices: their day energy (counter or estimate), the heat pump: its ONECTA heating consumption;</item>
/// <item>the solar surplus automation: hours its power-on change was applied and the estimated energy.</item>
/// </list>
/// Today is recomputed at most every 15 minutes; a day is closed once, 10 minutes after its local midnight, with its last values.
/// </summary>
public sealed class EnergyReports(Database database, TimeProvider clock, ITelemetryHistory history) : IEnergyReports
{
    public static readonly TimeSpan Refresh = TimeSpan.FromMinutes(15);
    /// <summary>Late provider readings for the last minutes of a day arrive after midnight; the day closes after this grace.</summary>
    public static readonly TimeSpan CloseGrace = TimeSpan.FromMinutes(10);

    public async Task<EnergyReportView?> ReportAsync(string user, long property, string period, DateOnly date, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var role = await PropertyManagementStore.RoleAsync(db, null, property, user, ct);
        if (role is null || await ZoneAsync(db, property, ct) is not { } zone) return null;
        var week = period == "week";
        var from = week ? EnergyReportMath.Monday(date) : date;
        var to = week ? from.AddDays(6) : date;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var days = new List<EnergyDay>();
        for (var day = from; day <= to && day <= today; day = day.AddDays(1)) days.Add(await DayAsync(db, property, day, zone, now, ct));
        var settings = await SettingsAsync(db, property, ct);
        var totals = days.Count == 0
            ? new EnergyDay(from, now, now, false, EnergyAmount.None, EnergyAmount.None, EnergyAmount.None, EnergyAmount.None, EnergyAmount.None, [],
                null, null, null, false, now)
            : EnergyReportMath.Total(days, from, to, now);
        return new EnergyReportView(week ? "week" : "day", from, to, days, totals, EnergyReportMath.Cost(totals, settings.GridPricePerKwh),
            role.ToUpperInvariant() is "OWNER" or "ADMIN", settings, zone.Id);
    }

    public async Task<ManagementResult> SaveSettingsAsync(string user, long property, EnergyReportSettings settings, CancellationToken ct)
    {
        if (settings.GridPricePerKwh is < 0 or > 10) return ManagementResult.Fail(ManagementStatus.Invalid, "The price per kWh is between 0 and 10 euro.");
        if (AutomationRules.ParseTime(settings.DailyTime) is null || AutomationRules.ParseTime(settings.WeeklyTime) is null)
            return ManagementResult.Fail(ManagementStatus.Invalid, "Enter the report times as HH:mm.");
        if (settings.WeeklyDay is < 1 or > 7) return ManagementResult.Fail(ManagementStatus.Invalid, "Choose the weekday of the weekly report.");
        await using var db = await database.OpenAsync(ct);
        var role = await PropertyManagementStore.RoleAsync(db, null, property, user, ct);
        if (role is null) return ManagementResult.Fail(ManagementStatus.NotFound, "The property is unavailable.");
        if (role.ToUpperInvariant() is not ("OWNER" or "ADMIN"))
            return ManagementResult.Fail(ManagementStatus.Forbidden, "Only property Owners and Admins can change the energy report settings.");
        await db.ExecuteAsync(Query("""
            INSERT INTO energy_settings (property_id, grid_price_eur_per_kwh, daily_enabled, daily_time, weekly_enabled, weekly_day, weekly_time,
                updated_by, updated_at_utc)
            VALUES (@property, @GridPricePerKwh, @DailyEnabled, @DailyTime, @WeeklyEnabled, @WeeklyDay, @WeeklyTime, @user, @now) AS incoming
            ON DUPLICATE KEY UPDATE grid_price_eur_per_kwh = incoming.grid_price_eur_per_kwh, daily_enabled = incoming.daily_enabled,
                daily_time = incoming.daily_time, weekly_enabled = incoming.weekly_enabled, weekly_day = incoming.weekly_day,
                weekly_time = incoming.weekly_time, updated_by = incoming.updated_by, updated_at_utc = incoming.updated_at_utc
            """, ct, new
        {
            property, settings.GridPricePerKwh, settings.DailyEnabled, settings.DailyTime, settings.WeeklyEnabled, settings.WeeklyDay,
            settings.WeeklyTime, user = user.Length > 64 ? user[..64] : user, now = clock.GetUtcNow().UtcDateTime,
        }));
        return ManagementResult.Done(property);
    }

    /// <summary>Recomputes today when due and closes the days that ended. Returns how many days were written.</summary>
    public async Task<int> RefreshAsync(long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await ZoneAsync(db, property, ct) is not { } zone) return 0;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var written = 0;
        foreach (var date in new[] { today.AddDays(-1), today })
        {
            var stored = await StoredAsync(db, property, date, ct);
            if (stored is { Closed: true } || stored is not null && !Due(stored, date, zone, now)) continue;
            if (stored is null && !await HasDataAsync(db, property, CalendarDays.Day(date, zone), ct)) continue;
            await ComputeAndStoreAsync(db, property, date, zone, now, ct);
            written++;
        }
        return written;
    }

    /// <summary>
    /// Sends the daily summary for yesterday at the daily time, and the weekly summary for the last full week on the weekly day and time
    /// (local), each at most once, to every member through the notification channels and the bell.
    /// </summary>
    public async Task<IReadOnlyList<long>> SendDueAsync(long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await ZoneAsync(db, property, ct) is not { } zone) return [];
        var settings = await SettingsAsync(db, property, ct);
        var sent = await db.QuerySingleOrDefaultAsync<(DateTime? Daily, DateTime? Weekly)>(Query(
            "SELECT last_daily_date, last_weekly_date FROM energy_settings WHERE property_id = @property", ct, new { property }));
        var now = clock.GetUtcNow();
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var today = DateOnly.FromDateTime(local.DateTime);
        var notifications = new List<long>();
        var yesterday = today.AddDays(-1);
        if (settings.DailyEnabled && local.TimeOfDay >= AutomationRules.ParseTime(settings.DailyTime) &&
            (sent.Daily is null || DateOnly.FromDateTime(sent.Daily.Value) < yesterday))
        {
            var day = await DayAsync(db, property, yesterday, zone, now, ct);
            var cost = EnergyReportMath.Cost(day, settings.GridPricePerKwh);
            notifications.Add(await NotifyAsync(db, property, $"Енергиен отчет за {yesterday:dd.MM.yyyy}", EnergyReportMath.Summary(day, cost),
                $"/properties/{property}/report?date={yesterday:yyyy-MM-dd}", "last_daily_date", yesterday, now, ct));
        }
        var monday = EnergyReportMath.Monday(today);
        var lastWeek = monday.AddDays(-7);
        if (settings.WeeklyEnabled && (((int)today.DayOfWeek + 6) % 7) + 1 == settings.WeeklyDay &&
            local.TimeOfDay >= AutomationRules.ParseTime(settings.WeeklyTime) && (sent.Weekly is null || DateOnly.FromDateTime(sent.Weekly.Value) < lastWeek))
        {
            var days = new List<EnergyDay>();
            for (var date = lastWeek; date < monday; date = date.AddDays(1)) days.Add(await DayAsync(db, property, date, zone, now, ct));
            var total = EnergyReportMath.Total(days, lastWeek, monday.AddDays(-1), now);
            var cost = EnergyReportMath.Cost(total, settings.GridPricePerKwh);
            notifications.Add(await NotifyAsync(db, property, $"Седмичен енергиен отчет {lastWeek:dd.MM}–{monday.AddDays(-1):dd.MM.yyyy}",
                EnergyReportMath.Summary(total, cost), $"/properties/{property}/report?period=week&date={lastWeek:yyyy-MM-dd}", "last_weekly_date", lastWeek,
                now, ct));
        }
        return notifications;
    }

    /// <summary>Properties that are not deleted, for the worker.</summary>
    public async Task<IReadOnlyList<long>> PropertiesAsync(CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        return (await db.QueryAsync<long>(Query("SELECT id FROM properties WHERE deleted_at_utc IS NULL ORDER BY id", ct))).ToArray();
    }

    private async Task<long> NotifyAsync(MySqlConnection db, long property, string title, string body, string link, string column, DateOnly date,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(Query("INSERT IGNORE INTO energy_settings (property_id) VALUES (@property)", ct, new { property }, tx));
        // The row lock keeps concurrent workers from sending the same summary twice.
        var last = await db.ExecuteScalarAsync<DateTime?>(Query($"SELECT {column} FROM energy_settings WHERE property_id = @property FOR UPDATE", ct,
            new { property }, tx));
        if (last is { } previous && DateOnly.FromDateTime(previous) >= date)
        {
            await tx.RollbackAsync(ct);
            return 0;
        }
        var id = await NotificationWriter.CreateAsync(db, tx, property, null, null, NotificationKind.Activated, AlertSeverity.Info, title, body,
            NotificationCategories.Report, link, now, ct);
        await db.ExecuteAsync(Query($"UPDATE energy_settings SET {column} = @date WHERE property_id = @property", ct,
            new { property, date = date.ToDateTime(TimeOnly.MinValue) }, tx));
        await tx.CommitAsync(ct);
        return id;
    }

    /// <summary>A stored day when it is closed or fresh enough; otherwise computed now and stored.</summary>
    internal async Task<EnergyDay> DayAsync(MySqlConnection db, long property, DateOnly date, TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
    {
        var stored = await StoredAsync(db, property, date, ct);
        if (stored is not null && (stored.Closed || !Due(stored, date, zone, now)) && AlertJson.Read<EnergyDay>(stored.Detail) is { } day)
            return EnergyReportMath.WithShares(day);
        return await ComputeAndStoreAsync(db, property, date, zone, now, ct);
    }

    private static bool Due(StoredRow stored, DateOnly date, TimeZoneInfo zone, DateTimeOffset now)
    {
        var end = new DateTimeOffset(CalendarDays.Day(date, zone).End, TimeSpan.Zero);
        // A finished day is due once more after its grace (then it closes); today at most every refresh interval.
        return now >= end + CloseGrace || now - new DateTimeOffset(stored.ComputedAt, TimeSpan.Zero) >= Refresh;
    }

    private async Task<EnergyDay> ComputeAndStoreAsync(MySqlConnection db, long property, DateOnly date, TimeZoneInfo zone, DateTimeOffset now,
        CancellationToken ct)
    {
        var day = await ComputeAsync(db, property, date, zone, now, ct);
        await db.ExecuteAsync(Query("""
            INSERT INTO property_energy_days (property_id, local_date, day_start_utc, day_end_utc, solar_kwh, consumption_kwh, grid_import_kwh, detail,
                closed, computed_at_utc)
            VALUES (@property, @date, @start, @end, @solar, @consumption, @import, @detail, @closed, @now) AS incoming
            ON DUPLICATE KEY UPDATE day_start_utc = incoming.day_start_utc, day_end_utc = incoming.day_end_utc, solar_kwh = incoming.solar_kwh,
                consumption_kwh = incoming.consumption_kwh, grid_import_kwh = incoming.grid_import_kwh, detail = incoming.detail,
                closed = incoming.closed, computed_at_utc = incoming.computed_at_utc
            """, ct, new
        {
            property, date = date.ToDateTime(TimeOnly.MinValue), start = day.Start.UtcDateTime, end = day.End.UtcDateTime, solar = day.Solar.Kwh,
            consumption = day.Consumption.Kwh, import = day.GridImport.Kwh, detail = AlertJson.Write(day), closed = day.Closed, now = now.UtcDateTime,
        }));
        return day;
    }

    /// <summary>One local day from stored telemetry. Closed when its grace after midnight has passed.</summary>
    internal async Task<EnergyDay> ComputeAsync(MySqlConnection db, long property, DateOnly date, TimeZoneInfo zone, DateTimeOffset now,
        CancellationToken ct)
    {
        var window = CalendarDays.Day(date, zone);
        var start = new DateTimeOffset(window.Start, TimeSpan.Zero);
        var end = new DateTimeOffset(window.End, TimeSpan.Zero);
        async Task<HistoryBucket?> Bucket(long device, Metric metric)
        {
            var read = await history.ReadAsync(property, new HistoryQuery(new(null, device, null, null, metric), HistoryResolution.Day, start, end, date, date), ct);
            return read is { Status: HistoryReadStatus.Found, Result.Buckets: [var bucket, ..] } ? bucket : null;
        }
        var inverters = (await db.QueryAsync<(long Id, string Name)>(Query("""
            SELECT id, COALESCE(display_name, name) FROM devices
            WHERE property_id = @property AND retired_at_utc IS NULL AND inventory_key LIKE 'growatt:%' AND kind = 'Inverter'
            ORDER BY id
            """, ct, new { property }))).ToArray();
        var checks = new List<EnergyCheck>();
        var solar = new List<EnergyAmount>();
        var load = new List<EnergyAmount>();
        var import = new List<EnergyAmount>();
        var charged = new List<EnergyAmount>();
        var discharged = new List<EnergyAmount>();
        foreach (var (inverter, name) in inverters)
        {
            solar.Add(Counter(await Bucket(inverter, Metric.PvEnergyToday)));
            var output = Counter(await Bucket(inverter, Metric.OutputEnergyToday));
            load.Add(output);
            // Growatt's output counter is used as reported; one far from the inverter's own output power is marked suspicious.
            if (EnergyReportMath.Check(date, inverter, name, Metric.OutputEnergyToday, output,
                    Integrated(await Bucket(inverter, Metric.ActivePower), positive: true)) is { } check)
                checks.Add(check);
            import.Add(Integrated(await Bucket(inverter, Metric.AcInputPower), positive: true));
            var battery = await Bucket(inverter, Metric.BatteryPower);
            charged.Add(Integrated(battery, positive: true));
            var counter = Counter(await Bucket(inverter, Metric.BatteryDischargedEnergyToday));
            discharged.Add(counter.Kwh is not null ? counter : Integrated(battery, positive: false));
        }

        var devices = new List<EnergyDeviceDay>();
        var relays = await db.QueryAsync<(long Id, string Name)>(Query("""
            SELECT id, COALESCE(display_name, name) FROM devices
            WHERE property_id = @property AND retired_at_utc IS NULL AND inventory_key LIKE 'ewelink:%' ORDER BY id
            """, ct, new { property }));
        var relayList = relays.ToArray();
        // The relay's own daily history (migration 032) for a closed day; empty before that migration.
        var measured = await EwelinkEnergyArchive.MeasuredAsync(db, relayList.Select(relay => relay.Id).ToArray(), date, date, ct);
        foreach (var (id, name) in relayList)
        {
            var energy = await DeviceEnergyDays.ComputeAsync(property, id, date, zone, history, now, ct,
                measured.TryGetValue((id, date), out var daily) ? daily : null);
            devices.Add(new EnergyDeviceDay(id, name, "ewelink", energy.Kwh is { } kwh
                ? new EnergyAmount((double)kwh, energy.Source == "measured" ? "measured" : "estimated", energy.Source == "measured" ? null : energy.Coverage,
                    energy.Status == "incomplete")
                : EnergyAmount.None with { Partial = true }));
        }
        devices.AddRange(await HeatPumpsAsync(db, property, date, window, ct));
        var (hours, kwhSurplus, simulated) = await SurplusAsync(db, property, start, end, now, ct);
        var consumption = EnergyReportMath.Sum(load);
        var grid = EnergyReportMath.Sum(import);
        return new EnergyDay(date, start, end, now >= end + CloseGrace, EnergyReportMath.Sum(solar), consumption, grid, EnergyReportMath.Sum(charged),
            EnergyReportMath.Sum(discharged), devices, EnergyReportMath.SolarShare(EnergyReportMath.Sum(solar), consumption), hours, kwhSurplus,
            simulated, now, EnergyReportMath.GridIndependence(consumption, grid), checks);
    }

    /// <summary>A Growatt daily counter: measured, partial when History marks it incomplete or it is missing.</summary>
    internal static EnergyAmount Counter(HistoryBucket? bucket) =>
        bucket?.Energy is { Basis: "counter", Wh: { } wh } energy && energy.Status is "measured" or "incomplete"
            ? new EnergyAmount(Math.Round(wh / 1000, 3), "measured", null, energy.Status == "incomplete")
            : EnergyAmount.None with { Partial = true };

    /// <summary>Power integrated over the covered time: an estimate with its coverage. Positive or negative part of a signed power.</summary>
    internal static EnergyAmount Integrated(HistoryBucket? bucket, bool positive)
    {
        if (bucket?.Energy is not { Basis: "powerIntegration" } energy || energy.Status is not ("estimated" or "incomplete") ||
            (positive ? energy.PositiveWh : energy.NegativeWh) is not { } wh)
            return EnergyAmount.None with { Partial = true };
        return new EnergyAmount(Math.Round(Math.Abs(wh) / 1000, 3), "estimated", Math.Round(bucket.Coverage, 3), energy.Status == "incomplete");
    }

    /// <summary>The heat pump's heating consumption from the ONECTA buckets (migration 024): the day bucket, else its two-hour slots.</summary>
    private static async Task<IReadOnlyList<EnergyDeviceDay>> HeatPumpsAsync(MySqlConnection db, long property, DateOnly date, TimeWindow window,
        CancellationToken ct)
    {
        try
        {
            var rows = await db.QueryAsync<(long Id, string Name, string Resolution, decimal Kwh, long Slots, bool Preliminary)>(Query("""
                SELECT d.id, COALESCE(d.display_name, d.name), h.resolution, SUM(h.value_kwh), COUNT(*), MAX(h.preliminary)
                FROM heatpump_energy_slots h JOIN daikin_devices dd ON dd.public_id = h.device_key
                JOIN devices d ON d.property_id = dd.property_id AND d.inventory_key = CONCAT('daikin:', UPPER(SHA2(dd.external_id, 256)))
                WHERE dd.property_id = @property AND h.kind = 'electricalHeating' AND d.retired_at_utc IS NULL
                  AND ((h.resolution = 'day' AND h.local_start = @date) OR (h.resolution = '2h' AND h.start_utc >= @start AND h.start_utc < @end))
                GROUP BY d.id, d.display_name, d.name, h.resolution
                """, ct, new { property, date = date.ToDateTime(TimeOnly.MinValue), start = window.Start, end = window.End }));
            return rows.GroupBy(row => row.Id).Select(group =>
            {
                var day = group.FirstOrDefault(row => row.Resolution == "day");
                var pick = day.Resolution == "day" ? day : group.First();
                return new EnergyDeviceDay(group.Key, pick.Name, "daikin", new EnergyAmount((double)pick.Kwh, "measured", null,
                    pick.Preliminary || pick.Resolution == "2h" && pick.Slots < 12));
            }).ToArray();
        }
        catch (MySqlException error) when (error.ErrorCode is MySqlErrorCode.NoSuchTable or MySqlErrorCode.BadFieldError) { return []; }
    }

    /// <summary>Hours and estimated energy of the solar surplus automation's episodes in the day (migrations 027–029).</summary>
    private static async Task<(double? Hours, double? Kwh, bool Simulated)> SurplusAsync(MySqlConnection db, long property, DateTimeOffset start,
        DateTimeOffset end, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            // The surplus rule is found by its template family, never by name: the episode template and the stage-1 example.
            var rules = (await db.QueryAsync<long>(Query("""
                SELECT id FROM automation_rules
                WHERE property_id = @property AND deleted_at_utc IS NULL AND template_code IN @codes
                """, ct, new { property, codes = AutomationTemplates.SolarSurplusCodes }))).ToArray();
            if (rules.Length == 0) return (null, null, false);
            var intervals = await AutomationStatistics.ReadAsync(db, property, rules, start, end, now, ct);
            var period = AutomationStatistics.Period(intervals, null, start, end < now ? end : now, now);
            return (period.Hours, period.EstimatedKwh, intervals.Any(item => item.Mode == "simulate" && item.OnAt is not null));
        }
        catch (MySqlException error) when (error.ErrorCode is MySqlErrorCode.NoSuchTable or MySqlErrorCode.BadFieldError) { return (null, null, false); }
    }

    private static async Task<bool> HasDataAsync(MySqlConnection db, long property, TimeWindow window, CancellationToken ct) =>
        await db.ExecuteScalarAsync<long?>(Query("""
            SELECT 1 FROM telemetry_series ts JOIN telemetry_samples s ON s.series_id = ts.id
            WHERE ts.property_id = @property AND s.observed_at_utc >= @start AND s.observed_at_utc < @end LIMIT 1
            """, ct, new { property, start = window.Start, end = window.End })) is not null;

    internal static async Task<EnergyReportSettings> SettingsAsync(MySqlConnection db, long property, CancellationToken ct) =>
        (await db.QuerySingleOrDefaultAsync<SettingsRow>(Query("""
            SELECT grid_price_eur_per_kwh AS GridPricePerKwh, daily_enabled AS DailyEnabled, daily_time AS DailyTime, weekly_enabled AS WeeklyEnabled,
                   CAST(weekly_day AS SIGNED) AS WeeklyDay, weekly_time AS WeeklyTime
            FROM energy_settings WHERE property_id = @property
            """, ct, new { property })))?.Settings() ?? new EnergyReportSettings(null);

    private static async Task<StoredRow?> StoredAsync(MySqlConnection db, long property, DateOnly date, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<StoredRow>(Query("""
            SELECT closed AS Closed, computed_at_utc AS ComputedAt, detail AS Detail FROM property_energy_days
            WHERE property_id = @property AND local_date = @date
            """, ct, new { property, date = date.ToDateTime(TimeOnly.MinValue) }));

    private static async Task<TimeZoneInfo?> ZoneAsync(MySqlConnection db, long property, CancellationToken ct) =>
        await db.ExecuteScalarAsync<string?>(Query("SELECT time_zone FROM properties WHERE id = @property AND deleted_at_utc IS NULL", ct,
            new { property })) is { } id && TelemetryHoldPolicy.Zone(id) is { } zone ? zone : null;

    private sealed record StoredRow(bool Closed, DateTime ComputedAt, string Detail);
    private sealed record SettingsRow(decimal? GridPricePerKwh, bool DailyEnabled, string DailyTime, bool WeeklyEnabled, long WeeklyDay, string WeeklyTime)
    {
        public EnergyReportSettings Settings() => new(GridPricePerKwh, DailyEnabled, DailyTime, WeeklyEnabled, (int)WeeklyDay, WeeklyTime);
    }
}

/// <summary>
/// Keeps the energy report current independently of browsers: every 5 minutes it recomputes today (at most every 15 minutes), closes the
/// days that ended, and sends the daily and weekly summaries that are due. It reads only the database.
/// </summary>
public sealed class EnergyReportWorker(IServiceScopeFactory scopes, Migrations migrations, TimeProvider clock, ILogger<EnergyReportWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), clock, ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await migrations.VerifyEnergyReportAsync(ct)) await RunOnceAsync(ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(6320, "The energy report was not refreshed ({Error}).", error.GetType().Name);
            }
            try { await Task.Delay(TimeSpan.FromMinutes(5), clock, ct); } catch (OperationCanceledException) { return; }
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<EnergyReports>();
        var dispatcher = scope.ServiceProvider.GetService<NotificationDispatcher>();
        foreach (var property in await reports.PropertiesAsync(ct))
        {
            try
            {
                await reports.RefreshAsync(property, ct);
                var sent = (await reports.SendDueAsync(property, ct)).Where(id => id > 0).ToArray();
                if (sent.Length > 0 && dispatcher is not null) await dispatcher.DispatchAsync(new AlertEvaluationResult(property, false, sent), ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(6321, "The energy report of property {PropertyId} was not refreshed ({Error}).", property, error.GetType().Name);
            }
        }
    }
}

public static class EnergyReportRegistration
{
    public static IServiceCollection AddEnergyReports(this IServiceCollection services)
    {
        services.AddScoped<EnergyReports>();
        services.AddScoped<IEnergyReports>(provider => provider.GetRequiredService<EnergyReports>());
        services.AddHostedService<EnergyReportWorker>();
        return services;
    }
}
