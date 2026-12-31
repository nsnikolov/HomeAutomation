using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Growatt;
using HomeAutomation.Infrastructure.Simulator;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.MySql;
using HomeAutomation.Infrastructure.Tuya;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>Daily device energy: measured counters first, otherwise History's power integration with its coverage. Read-only.</summary>
public sealed class DeviceEnergyTests
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    private static HistoryBucket Bucket(double coverage, double covered, HistoryEnergy? energy) => new(DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch, null, 86400, "complete", coverage, covered, 10, null, null, null, null, null, null, null, null, null,
        energy, true, []);

    [Fact]
    public void AMeasuredCounterWinsOverTheEstimateAndNothingIsInvented()
    {
        var date = new DateOnly(2026, 11, 30);
        var day = CalendarDays.Day(date, Sofia);
        var now = new DateTimeOffset(day.Start, TimeSpan.Zero).AddHours(12);
        var counter = Bucket(1, 43200, new("measured", "counter", 3420, null, null));
        var power = Bucket(0.78, 33696, new("incomplete", "powerIntegration", null, 2100, 0));

        var measured = DeviceEnergyDays.Summarize(7, date, day, counter, power, now);
        Assert.Equal(("measured", 3.42m, "measured"), (measured.Source, measured.Kwh, measured.Status));
        var estimated = DeviceEnergyDays.Summarize(7, date, day, null, power, now);
        Assert.Equal(("estimated", 2.1m, "incomplete", 0.78), (estimated.Source, estimated.Kwh, estimated.Status, estimated.Coverage));
        Assert.Equal(43200, estimated.ElapsedSeconds);
        var none = DeviceEnergyDays.Summarize(7, date, day, null, Bucket(0, 0, new("noData", "powerIntegration", null, null, null)), now);
        Assert.Equal(("none", (decimal?)null, "noData"), (none.Source, none.Kwh, none.Status));
        Assert.Equal("none", DeviceEnergyDays.Summarize(7, date, day, null, null, now).Source);
    }

    [Theory]
    [InlineData("2026-03-29", 23)]
    [InlineData("2026-10-25", 25)]
    [InlineData("2026-11-30", 24)]
    public void TheDayStartsAtLocalMidnightIncludingDaylightSavingDays(string value, int hours)
    {
        var date = DateOnly.Parse(value);
        var day = CalendarDays.Day(date, Sofia);
        Assert.Equal(TimeSpan.Zero, TimeZoneInfo.ConvertTimeFromUtc(day.Start, Sofia).TimeOfDay);
        var after = DeviceEnergyDays.Summarize(1, date, day, null, null, new DateTimeOffset(day.End, TimeSpan.Zero).AddHours(3));
        Assert.Equal(hours * 3600, after.ElapsedSeconds);
        Assert.Equal(hours, (after.DayEnd - after.DayStart).TotalHours);
    }

    [DeviceEnergyMySqlFact]
    public async Task IntegratesStoredPowerWithCoverageRefreshesEveryFifteenMinutesAndResetsAtLocalMidnight()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(DeviceEnergyMySqlFact.Variable)!);
        Assert.Equal("homeautomation_device_energy_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var migrations = new Migrations(database);
        await migrations.ApplyAsync(default);
        var date = new DateOnly(2026, 11, 30);
        var midnight = CalendarDays.Day(date, Sofia).Start;                // 2026-11-29 22:00Z
        var clock = new ManualClock(new DateTimeOffset(midnight.AddHours(6), TimeSpan.Zero));
        var holds = new TelemetryHoldPolicy(new GrowattOptions(), new DaikinOptions(), new EwelinkOptions(), new TuyaOptions(), new SimulatorOptions());
        var history = new TelemetryHistoryReader(database, migrations, holds, new TelemetryHistoryOptions(), clock);
        var store = new DeviceEnergyDays(database, migrations, clock, new DeviceEnergyOptions());

        await using var db = await database.OpenAsync(default);
        var property = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Energy fixture','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N") });
        async Task<(long Device, long Endpoint)> Device(string key)
        {
            var device = await db.ExecuteScalarAsync<long>("""
                INSERT INTO devices(property_id,inventory_key,name,kind,manufacturer,model) VALUES(@property,@key,@key,'SmartSwitch','','PSF-X67');
                SELECT LAST_INSERT_ID();
                """, new { property, key });
            var endpoint = await db.ExecuteScalarAsync<long>("""
                INSERT INTO device_endpoints(property_id,device_id,endpoint_key,name) VALUES(@property,@device,'main','Main'); SELECT LAST_INSERT_ID();
                """, new { property, device });
            return (device, endpoint);
        }
        async Task Samples(long endpoint, Metric metric, IEnumerable<(DateTime At, double Value)> samples)
        {
            var series = await db.ExecuteScalarAsync<long>("""
                INSERT INTO telemetry_series(property_id,endpoint_id,source_key,metric) VALUES(@property,@endpoint,'ewelink',@metric); SELECT LAST_INSERT_ID();
                """, new { property, endpoint, metric = metric.ToString() });
            await db.ExecuteAsync("INSERT INTO telemetry_samples(series_id,observed_at_utc,received_at_utc,numeric_value) VALUES(@series,@At,@At,@Value)",
                samples.Select(sample => new { series, sample.At, sample.Value }));
        }
        IEnumerable<(DateTime, double)> Every(DateTime from, DateTime to, double watts)
        {
            for (var at = from; at < to; at = at.AddMinutes(1)) yield return (at, watts);
        }

        // Uniform: 600 W every minute from local midnight to 06:00 → 3.6 kWh over a fully covered morning.
        var uniform = await Device("ewelink:UNIFORM");
        await Samples(uniform.Endpoint, Metric.ActivePower, Every(midnight, midnight.AddHours(6), 600));
        // A two-hour hole: the 2-minute hold covers only its start, so coverage and energy drop.
        var gap = await Device("ewelink:GAP");
        await Samples(gap.Endpoint, Metric.ActivePower, Every(midnight, midnight.AddHours(2), 600).Concat(Every(midnight.AddHours(4), midnight.AddHours(6), 600)));
        // Stale: one reading at 00:30, nothing since. It never stands in for the rest of the morning.
        var stale = await Device("ewelink:STALE");
        await Samples(stale.Endpoint, Metric.ActivePower, [(midnight.AddMinutes(30), 2000)]);
        // Measured: a device energy counter (kWh) wins over its power estimate.
        var measured = await Device("ewelink:COUNTER");
        await Samples(measured.Endpoint, Metric.Energy, [(midnight.AddMinutes(1), 100), (midnight.AddHours(3), 101.5), (midnight.AddHours(5).AddMinutes(59), 103.42)]);
        await Samples(measured.Endpoint, Metric.ActivePower, Every(midnight, midnight.AddHours(6), 50));

        // The rollup worker materializes hourly rollups every 15 minutes in production; History day buckets read them.
        var rollups = new TelemetryRollups(database, migrations, holds, new TelemetryHistoryOptions(), clock);
        await rollups.RefreshRecentAsync(default);
        // Today for each device, and yesterday too although it has no row yet (prompt 0094).
        Assert.Equal(8, await store.RefreshPropertyAsync(property, history, default));
        var today = await store.TodayAsync(property, default);
        Assert.Equal(("estimated", 3.6m, "estimated", 1.0), (today[uniform.Device].Source, today[uniform.Device].Kwh, today[uniform.Device].Status,
            Math.Round(today[uniform.Device].Coverage, 3)));
        var withGap = today[gap.Device];
        Assert.Equal("estimated", withGap.Source);
        Assert.Equal(Math.Round((4 * 3600 + 60) / 21600.0, 3), Math.Round(withGap.Coverage, 3));
        Assert.Equal(Math.Round(0.6m * (4 + 1 / 60m), 2), Math.Round(withGap.Kwh!.Value, 2));
        Assert.Equal("incomplete", withGap.Status);
        var old = today[stale.Device];
        Assert.Equal(("estimated", "incomplete"), (old.Source, old.Status));
        Assert.True(old.Coverage < 0.01);
        Assert.Equal(Math.Round(2m * 2 / 60m, 3), Math.Round(old.Kwh!.Value, 3));
        Assert.Equal(("measured", 3.42m), (today[measured.Device].Source, today[measured.Device].Kwh));

        // At most once per 15 minutes per device; nothing here calls eWeLink.
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, await store.RefreshPropertyAsync(property, history, default));
        clock.Advance(TimeSpan.FromMinutes(10));
        await rollups.RefreshRecentAsync(default);
        Assert.Equal(4, await store.RefreshPropertyAsync(property, history, default));

        // After local midnight a new day starts from zero; yesterday is finalized exactly once.
        clock.Set(new DateTimeOffset(CalendarDays.Day(date.AddDays(1), Sofia).Start.AddMinutes(10), TimeSpan.Zero));
        await rollups.RefreshRecentAsync(default);
        Assert.Equal(8, await store.RefreshPropertyAsync(property, history, default));
        var next = await store.TodayAsync(property, default);
        Assert.All(next.Values, day => Assert.Equal(date.AddDays(1), day.Date));
        Assert.Equal("none", next[uniform.Device].Source);
        Assert.Equal(0, await store.RefreshPropertyAsync(property, history, default));
        Assert.Equal(86400, await db.ExecuteScalarAsync<int>("SELECT elapsed_seconds FROM device_energy_days WHERE device_id=@device AND local_date=@day",
            new { device = uniform.Device, day = date.ToDateTime(TimeOnly.MinValue) }));
    }

    [DeviceEnergyMySqlFact]
    public async Task AClosedDayTakesTheMeasuredValueAndMissedDaysAreCaughtUp()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(DeviceEnergyMySqlFact.Variable)!);
        Assert.Equal("homeautomation_device_energy_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var migrations = new Migrations(database);
        await migrations.ApplyAsync(default);
        Assert.True(await migrations.VerifyMeasuredEnergyAsync(default));
        var date = new DateOnly(2026, 12, 20);
        var midnight = CalendarDays.Day(date, Sofia).Start;
        var clock = new ManualClock(new DateTimeOffset(midnight.AddHours(12), TimeSpan.Zero));
        var holds = new TelemetryHoldPolicy(new GrowattOptions(), new DaikinOptions(), new EwelinkOptions(), new TuyaOptions(), new SimulatorOptions());
        var history = new TelemetryHistoryReader(database, migrations, holds, new TelemetryHistoryOptions(), clock);
        var rollups = new TelemetryRollups(database, migrations, holds, new TelemetryHistoryOptions(), clock);
        var store = new DeviceEnergyDays(database, migrations, clock, new DeviceEnergyOptions());
        var archive = new EwelinkEnergyArchive(database, migrations);

        await using var db = await database.OpenAsync(default);
        var property = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Measured fixture','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N") });
        var device = await db.ExecuteScalarAsync<long>("""
            INSERT INTO devices(property_id,inventory_key,name,kind,manufacturer,model) VALUES(@property,@key,'Inverter In','SmartSwitch','','PSF-X67');
            SELECT LAST_INSERT_ID();
            """, new { property, key = "ewelink:" + Guid.NewGuid().ToString("N") });
        var endpoint = await db.ExecuteScalarAsync<long>("""
            INSERT INTO device_endpoints(property_id,device_id,endpoint_key,name) VALUES(@property,@device,'main','Main'); SELECT LAST_INSERT_ID();
            """, new { property, device });
        var series = await db.ExecuteScalarAsync<long>("""
            INSERT INTO telemetry_series(property_id,endpoint_id,source_key,metric) VALUES(@property,@endpoint,'ewelink','ActivePower'); SELECT LAST_INSERT_ID();
            """, new { property, endpoint });
        // 500 W for the first six hours of each of four days, so every day has an estimate of 3 kWh.
        for (var day = -3; day <= 0; day++)
        {
            var start = CalendarDays.Day(date.AddDays(day), Sofia).Start;
            await db.ExecuteAsync("INSERT INTO telemetry_samples(series_id,observed_at_utc,received_at_utc,numeric_value) VALUES(@series,@At,@At,500)",
                Enumerable.Range(0, 360).Select(minute => new { series, At = start.AddMinutes(minute) }));
        }

        // Day 20 (today) and 19 (yesterday, no row yet) are computed as estimates.
        await rollups.RefreshRecentAsync(default);
        Assert.Equal(2, await store.RefreshPropertyAsync(property, history, default));
        async Task<(string Source, decimal? Kwh, decimal Coverage)?> Day(DateOnly on) =>
            await db.QuerySingleOrDefaultAsync<(string, decimal?, decimal)?>(
                "SELECT source, kwh, coverage FROM device_energy_days WHERE device_id=@device AND local_date=@on",
                new { device, on = on.ToDateTime(TimeOnly.MinValue) });
        Assert.Equal("estimated", (await Day(date.AddDays(-1)))!.Value.Source);
        Assert.Null(await Day(date.AddDays(-2)));

        // The worker misses two midnights: at 02:00 on day 23 the gap (21 and 22) is filled, older untracked days are not.
        clock.Set(new DateTimeOffset(CalendarDays.Day(date.AddDays(3), Sofia).Start.AddHours(2), TimeSpan.Zero));
        await rollups.RefreshRecentAsync(default);
        Assert.Equal(4, await store.RefreshPropertyAsync(property, history, default)); // 20 final, 21, 22, 23
        Assert.NotNull(await Day(date.AddDays(1)));
        Assert.NotNull(await Day(date.AddDays(2)));
        Assert.Null(await Day(date.AddDays(-2)));
        Assert.Equal(0, await store.RefreshPropertyAsync(property, history, default));

        // The relay's own history arrives: closed days become measured with full coverage, an untracked day is added,
        // and today stays an estimate.
        await archive.SaveDeviceDaysAsync(device, property,
            [new(date.AddDays(-2), 7.5m), new(date, 14.66m), new(date.AddDays(2), 0.05m)], 2, clock.GetUtcNow(), default);
        Assert.Equal(3, await store.RefreshPropertyAsync(property, history, default));
        Assert.Equal(("measured", 14.66m, 1m), (await Day(date))!.Value);
        Assert.Equal(("measured", 7.5m, 1m), (await Day(date.AddDays(-2)))!.Value);
        Assert.Equal(("measured", 0.05m, 1m), (await Day(date.AddDays(2)))!.Value);
        Assert.Equal("none", (await Day(date.AddDays(1)))!.Value.Source); // no readings that day and no measurement
        Assert.Equal(0, await store.RefreshPropertyAsync(property, history, default));
        // A corrected device value is picked up once.
        await archive.SaveDeviceDaysAsync(device, property, [new(date, 14.7m)], 2, clock.GetUtcNow(), default);
        Assert.Equal(1, await store.RefreshPropertyAsync(property, history, default));
        Assert.Equal(14.7m, (await Day(date))!.Value.Kwh);
        Assert.Equal(0, await store.RefreshPropertyAsync(property, history, default));
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;
        public void Advance(TimeSpan by) => current += by;
        public void Set(DateTimeOffset value) => current = value;
        public override DateTimeOffset GetUtcNow() => current;
    }

    private sealed class DeviceEnergyMySqlFact : FactAttribute
    {
        public const string Variable = "HOMEAUTOMATION_DEVICE_ENERGY_TEST_MYSQL";
        public DeviceEnergyMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for an empty disposable homeautomation_device_energy_test schema.";
        }
    }
}
