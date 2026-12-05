using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.Growatt;
using HomeAutomation.Infrastructure.MySql;
using HomeAutomation.Infrastructure.Simulator;
using HomeAutomation.Infrastructure.Tuya;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>Energy report sums, cost and summaries, and the stored daily report on a disposable MySQL schema.</summary>
public sealed class EnergyReportTests
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private static EnergyDay Day(DateOnly date, double? solar, double? load, double? import, string importSource = "estimated", double? surplus = null) =>
        new(date, Now, Now, true, new(solar, solar is null ? "none" : "measured", Partial: solar is null), new(load, load is null ? "none" : "measured"),
            new(import, import is null ? "none" : importSource, importSource == "estimated" ? 0.95 : null), EnergyAmount.None, EnergyAmount.None,
            [new EnergyDeviceDay(7, "Boiler", "ewelink", new(2, "estimated", 0.5))], EnergyReportMath.SolarShare(new(solar, "measured"), new(load, "measured")),
            surplus, surplus * 2, false, Now, EnergyReportMath.GridIndependence(new(load, "measured"), new(import, "estimated")));

    [Fact]
    public void SumsKeepMeasuredAndEstimatedApartAndMarkMissingPartsPartial()
    {
        Assert.Equal(new EnergyAmount(3.5, "measured"), EnergyReportMath.Sum([new(1.5, "measured"), new(2, "measured")]));
        Assert.Equal(new EnergyAmount(3.5, "estimated", 0.8), EnergyReportMath.Sum([new(1.5, "measured"), new(2, "estimated", 0.8)]));
        Assert.Equal(new EnergyAmount(1.5, "measured", null, true), EnergyReportMath.Sum([new(1.5, "measured"), EnergyAmount.None]));
        Assert.Equal(EnergyAmount.None, EnergyReportMath.Sum([]));
        Assert.True(EnergyReportMath.Sum([EnergyAmount.None with { Partial = true }]).Partial);
        // „Дял на солара“ = PV ÷ consumption (at most 100%); „Без внос от мрежата“ = (consumption − import) ÷ consumption.
        Assert.Equal(0.054, EnergyReportMath.SolarShare(new(1.89, "measured"), new(35, "measured")));
        Assert.Equal(1, EnergyReportMath.SolarShare(new(17, "measured"), new(11, "measured")));
        Assert.Null(EnergyReportMath.SolarShare(new(5, "measured"), new(0, "measured")));
        Assert.Equal(0.891, EnergyReportMath.GridIndependence(new(11, "measured"), new(1.2, "estimated")));
        Assert.Equal(0, EnergyReportMath.GridIndependence(new(1, "measured"), new(3, "estimated")));
        Assert.Null(EnergyReportMath.GridIndependence(new(0, "measured"), new(0, "estimated")));
        Assert.Equal(new DateOnly(2026, 11, 30), EnergyReportMath.Monday(new DateOnly(2026, 12, 6)));
        Assert.Equal(new DateOnly(2026, 11, 30), EnergyReportMath.Monday(new DateOnly(2026, 11, 30)));
    }

    [Fact]
    public void CostSavingsWeeklyTotalsAndTheSummaryText()
    {
        var day = Day(new DateOnly(2026, 11, 30), 17, 11, 1.2, surplus: 2.5);
        Assert.Equal(new EnergyCost(0.25m, "EUR", 0.30m, 2.45m), EnergyReportMath.Cost(day, 0.25m));
        Assert.Equal(new EnergyCost(null, "EUR", null, null), EnergyReportMath.Cost(day, null));
        Assert.Equal("Солар 17,0 kWh · консумация 11,0 kWh · внос ~1,2 kWh (0,30 €) · дял на солара 100% · без внос ~89% · бойлер от излишък 2,5 ч",
            EnergyReportMath.Summary(day, EnergyReportMath.Cost(day, 0.25m)));

        var week = EnergyReportMath.Total([day, Day(new DateOnly(2026, 12, 1), 4, null, 0.5, surplus: 1)], new DateOnly(2026, 11, 30),
            new DateOnly(2026, 12, 6), Now);
        Assert.Equal(new EnergyAmount(21, "measured"), week.Solar);
        Assert.Equal((11d, true), (week.Consumption.Kwh!.Value, week.Consumption.Partial));
        Assert.Equal((1.7, "estimated"), (week.GridImport.Kwh!.Value, week.GridImport.Source));
        Assert.Equal((3.5, 7.0), (week.SurplusHours!.Value, week.SurplusKwh!.Value));
        Assert.Equal(4, Assert.Single(week.Devices).Energy.Kwh);
        Assert.Equal(new DateOnly(2026, 11, 30), week.Date);
    }

    [Fact]
    public void CountersAreMeasuredAndPowerIntegrationIsAnEstimateWithCoverage()
    {
        HistoryBucket Bucket(HistoryEnergy energy, double coverage = 1) => new(Now, Now, null, 86400, "good", coverage, 86400 * coverage, 10, null, null,
            null, null, null, null, null, null, null, energy, false, []);
        Assert.Equal(new EnergyAmount(9.2, "measured"), EnergyReports.Counter(Bucket(new("measured", "counter", 9200, null, null))));
        Assert.True(EnergyReports.Counter(Bucket(new("incomplete", "counter", 9200, null, null))).Partial);
        Assert.Equal(EnergyAmount.None with { Partial = true }, EnergyReports.Counter(null));
        Assert.Equal(new EnergyAmount(1.2, "estimated", 0.9, true),
            EnergyReports.Integrated(Bucket(new("incomplete", "powerIntegration", 900, 1200, -300), 0.9), positive: true));
        Assert.Equal(0.3, EnergyReports.Integrated(Bucket(new("estimated", "powerIntegration", 900, 1200, -300)), positive: false).Kwh);
    }

    [EnergyReportMySqlFact]
    public async Task ClosesDaysAtLocalMidnightHandlesA25HourDayPricesImportAndSendsTheSummariesOnce()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(EnergyReportMySqlFact.Variable)!);
        Assert.Equal("homeautomation_energy_report_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var migrations = new Migrations(database);
        await migrations.ApplyAsync(default);
        var clock = new ManualClock(Local(2026, 11, 30, 12, 0));
        var holds = new TelemetryHoldPolicy(new GrowattOptions(), new DaikinOptions(), new EwelinkOptions(), new TuyaOptions(), new SimulatorOptions());
        var history = new TelemetryHistoryReader(database, migrations, holds, new TelemetryHistoryOptions(), clock);
        var rollups = new TelemetryRollups(database, migrations, holds, new TelemetryHistoryOptions(), clock);
        var reports = new EnergyReports(database, clock, history);

        await using var db = await database.OpenAsync(default);
        var property = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Report fixture','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N") });
        var owner = Guid.NewGuid().ToString("D");
        await db.ExecuteAsync("""
            INSERT INTO identity_users (id, email, normalized_email, password_hash, security_stamp, concurrency_stamp)
            VALUES (@owner, CONCAT(@owner, '@example.test'), UPPER(CONCAT(@owner, '@example.test')), 'x', 'x', 'x');
            INSERT INTO property_memberships (property_id, user_id, role_code) VALUES (@property, @owner, 'Owner');
            """, new { owner, property });
        var current = property;
        async Task<long> Endpoint(string key, string kind)
        {
            var property = current;
            var device = await db.ExecuteScalarAsync<long>("""
                INSERT INTO devices(property_id,inventory_key,name,kind,manufacturer,model) VALUES(@property,@key,@key,@kind,'',''); SELECT LAST_INSERT_ID();
                """, new { property, key, kind });
            return await db.ExecuteScalarAsync<long>("""
                INSERT INTO device_endpoints(property_id,device_id,endpoint_key,name) VALUES(@property,@device,'main','Main'); SELECT LAST_INSERT_ID();
                """, new { property, device });
        }
        var series = new Dictionary<(long, Metric), long>();
        async Task Samples(long endpoint, string source, Metric metric, IEnumerable<(DateTime At, double Value)> samples)
        {
            var property = current;
            if (!series.TryGetValue((endpoint, metric), out var id))
                series[(endpoint, metric)] = id = await db.ExecuteScalarAsync<long>("""
                    INSERT INTO telemetry_series(property_id,endpoint_id,source_key,metric) VALUES(@property,@endpoint,@source,@metric); SELECT LAST_INSERT_ID();
                    """, new { property, endpoint, source, metric = metric.ToString() });
            await db.ExecuteAsync("INSERT INTO telemetry_samples(series_id,observed_at_utc,received_at_utc,numeric_value) VALUES(@id,@At,@At,@Value)",
                samples.Select(sample => new { id, sample.At, sample.Value }));
        }
        // Every 5 minutes over a local day (25 hours on the day the clocks go back), and a counter rising to its total by 23:55.
        IEnumerable<(DateTime, double)> Day(DateOnly date, Func<double, double> value)
        {
            var window = CalendarDays.Day(date, Sofia);
            for (var at = window.Start; at < window.End; at = at.AddMinutes(5)) yield return (at, value((at - window.Start).TotalHours));
        }
        Func<double, double> Rising(double total, double hours = 24) => elapsed => Math.Round(total * Math.Min(1, elapsed / (hours - 5 / 60.0)), 3);

        var master = await Endpoint("growatt:MASTER", "Inverter");
        var slave = await Endpoint("growatt:SLAVE", "Inverter");
        var boiler = await Endpoint("ewelink:BOILER", "SmartSwitch");
        var monday = new DateOnly(2026, 11, 30);
        await Samples(master, "growatt", Metric.PvEnergyToday, Day(monday, Rising(9)));
        await Samples(slave, "growatt", Metric.PvEnergyToday, Day(monday, Rising(8)));
        await Samples(master, "growatt", Metric.OutputEnergyToday, Day(monday, Rising(6)));
        await Samples(slave, "growatt", Metric.OutputEnergyToday, Day(monday, Rising(5)));
        await Samples(master, "growatt", Metric.BatteryDischargedEnergyToday, Day(monday, Rising(2)));
        await Samples(slave, "growatt", Metric.BatteryDischargedEnergyToday, Day(monday, Rising(1.5)));
        // No grid import counter: AC input 200 W on the master from midnight to 06:00 is integrated (1.2 kWh, an estimate).
        await Samples(master, "growatt", Metric.AcInputPower, Day(monday, hours => hours < 6 ? 200 : 0));
        await Samples(slave, "growatt", Metric.AcInputPower, Day(monday, _ => 0));
        // The battery charges 1000 W from 10:00 to 14:00 (positive while charging): 4 kWh, an estimate.
        await Samples(master, "growatt", Metric.BatteryPower, Day(monday, hours => hours is >= 10 and < 14 ? 1000 : 0));
        await Samples(slave, "growatt", Metric.BatteryPower, Day(monday, _ => 0));
        var noon = CalendarDays.Day(monday, Sofia).Start.AddHours(11);
        await Samples(boiler, "ewelink", Metric.ActivePower, Enumerable.Range(0, 61).Select(minute => (noon.AddMinutes(minute), minute < 60 ? 2000.0 : 0)));
        // Tuesday has solar only.
        await Samples(master, "growatt", Metric.PvEnergyToday, Day(monday.AddDays(1), Rising(4)));

        Assert.Equal(ManagementStatus.Done, (await reports.SaveSettingsAsync(owner, property, new EnergyReportSettings(0.25m), default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await reports.SaveSettingsAsync(owner, property, new EnergyReportSettings(0.25m, DailyTime: "8"), default)).Status);

        // Monday 23:58: the day is still open.
        clock.Set(Local(2026, 11, 30, 23, 58));
        await rollups.RefreshRecentAsync(default);
        Assert.Equal(1, await reports.RefreshAsync(property, default));
        Assert.False(await db.ExecuteScalarAsync<bool>("SELECT closed FROM property_energy_days WHERE property_id=@property", new { property }));
        // 00:05: midnight passed, but readings of the last minutes may still arrive. 00:12: Monday closes with its last values.
        clock.Set(Local(2026, 12, 1, 0, 5));
        await rollups.RefreshRecentAsync(default);
        await reports.RefreshAsync(property, default);
        Assert.False(await db.ExecuteScalarAsync<bool>("SELECT closed FROM property_energy_days WHERE property_id=@property AND local_date='2026-11-30'",
            new { property }));
        clock.Set(Local(2026, 12, 1, 0, 12));
        await reports.RefreshAsync(property, default);
        Assert.True(await db.ExecuteScalarAsync<bool>("SELECT closed FROM property_energy_days WHERE property_id=@property AND local_date='2026-11-30'",
            new { property }));

        var report = (await reports.ReportAsync(owner, property, "day", monday, default))!;
        var day = Assert.Single(report.Days);
        Assert.True(day.Closed);
        Assert.Equal(new EnergyAmount(17, "measured"), day.Solar);
        Assert.Equal(new EnergyAmount(11, "measured"), day.Consumption);
        Assert.Equal(new EnergyAmount(3.5, "measured"), day.BatteryDischarged);
        Assert.Equal((1.2, "estimated", 1.0), (day.GridImport.Kwh!.Value, day.GridImport.Source, Math.Round(day.GridImport.Coverage!.Value, 2)));
        Assert.Equal((4.0, "estimated"), (day.BatteryCharged.Kwh!.Value, day.BatteryCharged.Source));
        var boilerDay = Assert.Single(day.Devices);
        Assert.Equal(("ewelink:BOILER", 2.0, "estimated"), (boilerDay.Name, Math.Round(boilerDay.Energy.Kwh!.Value, 2), boilerDay.Energy.Source));
        Assert.Equal(1, day.SolarShare);
        Assert.Equal(0.891, day.GridIndependence);
        Assert.Equal(new EnergyCost(0.25m, "EUR", 0.30m, 2.45m), report.Cost);
        Assert.True(report.CanEdit);

        // A closed day never changes: a late reading does not reach it.
        await Samples(master, "growatt", Metric.PvEnergyToday, [(CalendarDays.Day(monday, Sofia).End.AddMinutes(-1), 12)]);
        Assert.Equal(17, (await reports.ReportAsync(owner, property, "day", monday, default))!.Days[0].Solar.Kwh);

        // The daily summary goes out at 08:00 local, once, with a link to the report.
        clock.Set(Local(2026, 12, 1, 7, 59));
        Assert.Empty(await reports.SendDueAsync(property, default));
        clock.Set(Local(2026, 12, 1, 8, 0));
        var sent = Assert.Single(await reports.SendDueAsync(property, default));
        Assert.Empty(await reports.SendDueAsync(property, default));
        var notification = await db.QuerySingleAsync<(long? Incident, string Category, string Link, string Title, string Body)>(
            "SELECT incident_id, category, link, title, body FROM notifications WHERE id=@sent", new { sent });
        Assert.Equal((null, "report", $"/properties/{property}/report?date=2026-11-30", "Енергиен отчет за 30.11.2026"),
            (notification.Incident, notification.Category, notification.Link, notification.Title));
        Assert.StartsWith("Солар 17,0 kWh · консумация 11,0 kWh · внос ~1,2 kWh (0,30 €)", notification.Body);
        var page = await new NotificationStore(database, clock, migrations).NotificationsAsync(owner, new NotificationQuery(PropertyId: property), default);
        var item = Assert.Single(page.Items);
        Assert.Equal((null, "report", null), (item.IncidentId, item.Category, item.IncidentStatus));

        // The week so far on Wednesday: Monday, Tuesday and today; consumption is partial because Tuesday has none.
        clock.Set(Local(2026, 12, 2, 0, 20));
        await rollups.RefreshRecentAsync(default);
        var week = (await reports.ReportAsync(owner, property, "week", monday.AddDays(2), default))!;
        Assert.Equal(("week", monday, monday.AddDays(6), 3), (week.Period, week.From, week.To, week.Days.Count));
        Assert.Equal(21, week.Totals.Solar.Kwh);
        Assert.True(week.Totals.Consumption.Partial);

        // The weekly summary on Monday 08:00 covers the last full week.
        clock.Set(Local(2026, 12, 7, 8, 1));
        var weekly = await reports.SendDueAsync(property, default);
        Assert.Equal(2, weekly.Count);
        Assert.Equal($"/properties/{property}/report?period=week&date=2026-11-30",
            await db.ExecuteScalarAsync<string>("SELECT link FROM notifications WHERE id=@id", new { id = weekly[1] }));
        Assert.Empty(await reports.SendDueAsync(property, default));

        // The day the clocks go back lasts 25 hours: its window and the integrated AC input follow the local day (a second property, whose
        // series are aggregated from that day on).
        current = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Autumn fixture','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N") });
        await db.ExecuteAsync("INSERT INTO property_memberships (property_id, user_id, role_code) VALUES (@current, @owner, 'Owner')", new { current, owner });
        var autumnInverter = await Endpoint("growatt:AUTUMN", "Inverter");
        var autumn = new DateOnly(2026, 10, 25);
        await Samples(autumnInverter, "growatt", Metric.PvEnergyToday, Day(autumn, Rising(5, 25)));
        await Samples(autumnInverter, "growatt", Metric.AcInputPower, Day(autumn, _ => 100));
        clock.Set(Local(2026, 10, 26, 0, 30));
        await rollups.RefreshRecentAsync(default);
        var dst = Assert.Single((await reports.ReportAsync(owner, current, "day", autumn, default))!.Days);
        Assert.Equal(25, (dst.End - dst.Start).TotalHours);
        Assert.Equal(5, dst.Solar.Kwh);
        Assert.Equal(2.5, dst.GridImport.Kwh);
    }

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Sofia.GetUtcOffset(local)).ToUniversalTime();
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;
        public void Set(DateTimeOffset value) => current = value;
        public override DateTimeOffset GetUtcNow() => current;
    }

    private sealed class EnergyReportMySqlFact : FactAttribute
    {
        public const string Variable = "HOMEAUTOMATION_ENERGY_REPORT_TEST_MYSQL";
        public EnergyReportMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for an empty disposable homeautomation_energy_report_test schema.";
        }
    }

    [Fact]
    public void ACounterFarFromTheInvertersIntegratedPowerIsSuspicious()
    {
        var date = new DateOnly(2026, 12, 5);
        var check = EnergyReportMath.Check(date, 2, "Slave", Metric.OutputEnergyToday, new(34.7, "measured"), new(17.4, "estimated", 0.9));
        Assert.Equal(new EnergyCheck(date, 2, "Slave", "OutputEnergyToday", 34.7, 17.4, 0.9), check);
        Assert.Null(EnergyReportMath.Check(date, 1, "Master", Metric.OutputEnergyToday, new(17.6, "measured"), new(16.9, "estimated", 0.9)));
        // Too little coverage or energy to judge.
        Assert.Null(EnergyReportMath.Check(date, 2, "Slave", Metric.OutputEnergyToday, new(34.7, "measured"), new(10, "estimated", 0.3)));
        Assert.Null(EnergyReportMath.Check(date, 2, "Slave", Metric.OutputEnergyToday, new(3, "measured"), new(0.5, "estimated", 1)));
        Assert.NotNull(EnergyReportMath.Check(date, 2, "Slave", Metric.OutputEnergyToday, new(5, "measured"), new(12, "estimated", 1)));

        // A stored day written with the older share definition reads with both current shares.
        var old = Day(date, 1.89, 35, 24) with { SolarShare = 0.314, GridIndependence = null };
        var read = EnergyReportMath.WithShares(old);
        Assert.Equal((0.054, 0.314), (read.SolarShare, read.GridIndependence));
    }

    [Fact]
    public void TheSurplusRuleIsFoundByItsTemplateFamilyNotItsName() =>
        Assert.Equal(["solar-surplus-episode", "solar-surplus-boiler"], AutomationTemplates.SolarSurplusCodes);
}
