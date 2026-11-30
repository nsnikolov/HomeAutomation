using System.Text.Json;
using Dapper;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>ONECTA heat-pump consumption arrays: parsing, local labels, DST, rollover, aggregation and COP. Read-only data only.</summary>
public sealed class HeatPumpEnergyTests
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    // The shape the 22.11 inventory verified: unit kWh, d 24 values starting with 0, w 14 and m 24 starting with null.
    private static string Fixture(string unit = "kWh", int dLength = 24, string extra = "")
    {
        var d = string.Join(",", Enumerable.Range(0, dLength).Select(index => index >= 19 ? "null" : index == 0 ? "0" : (index / 10m).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
        var w = "null,null," + string.Join(",", Enumerable.Range(2, 12).Select(index => $"{index}.5"));
        var m = "null," + string.Join(",", Enumerable.Range(1, 23).Select(index => index > 22 ? "null" : $"{index * 10}"));
        return """
            [{"_id":"gw","type":"heating-wlan","deviceModel":"altherma","lastUpdateReceived":"2026-11-29T10:30:00Z",
              "isCloudConnectionUp":{"value":true},"managementPoints":[
              {"embeddedId":"zone","managementPointType":"climateControl","managementPointSubType":"mainZone","name":{"value":"Altherma"},
               "onOffMode":{"settable":true,"values":["on","off"],"value":"on"},
               "operationMode":{"settable":false,"values":["heating"],"value":"heating"},
               "sensoryData":{"value":{"leavingWaterTemperature":{"value":40,"unit":"C"},"outdoorTemperature":{"value":5}}},
               "consumptionData":{"value":{"electrical":{"unit":"__UNIT__","heating":{"d":[__D__],"w":[__W__],"m":[__M__]}}__EXTRA__}}},
              {"embeddedId":"hydro","managementPointType":"indoorUnitHydro"}]}]
            """.Replace("__UNIT__", unit).Replace("__D__", d).Replace("__W__", w).Replace("__M__", m).Replace("__EXTRA__", extra);
    }

    private static DaikinDevice Device(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Assert.Single(DaikinMapping.Discover(document.RootElement, DateTimeOffset.Parse("2026-11-29T10:31:00Z")));
    }

    private static DaikinConsumption Consumption(decimal?[]? d = null, decimal?[]? w = null, decimal?[]? m = null, DaikinEnergySeries? heat = null) =>
        new(new(d, w, m), heat, ["electrical.heating"]);

    [Fact]
    public void ParsesOnlyKilowattHourArraysOfTheVerifiedLengthsAndFindsNoHeatInTheObservedResponse()
    {
        var device = Device(Fixture());
        Assert.Equal(DaikinEquipment.HeatPump, device.Equipment);
        var consumption = Assert.IsType<DaikinConsumption>(device.Consumption);
        Assert.Equal(["electrical.heating"], consumption.Keys);
        Assert.Null(consumption.HeatProduced);
        var series = Assert.IsType<DaikinEnergySeries>(consumption.ElectricalHeating);
        Assert.Equal(24, series.D!.Length);
        Assert.Equal(0m, series.D[0]);
        Assert.Null(series.D[23]);
        Assert.Equal(14, series.W!.Length);
        Assert.Null(series.W[0]);
        Assert.Equal(24, series.M!.Length);
        Assert.Null(series.M[0]);

        Assert.Null(Device(Fixture(unit: "Wh")).Consumption!.ElectricalHeating);
        Assert.Null(Device(Fixture(dLength: 23)).Consumption!.ElectricalHeating!.D);
        var heatD = string.Join(",", Enumerable.Repeat("1", 24));
        var withHeat = Device(Fixture(extra: ",\"thermal\":{\"unit\":\"kWh\",\"heating\":{\"d\":[" + heatD + "]}}"));
        Assert.Equal(["electrical.heating", "thermal.heating"], withHeat.Consumption!.Keys);
        Assert.Equal(24, withHeat.Consumption.HeatProduced!.D!.Length);
    }

    [Fact]
    public void LabelsYesterdayTodayWeeksAndMonthsInPropertyLocalTime()
    {
        // 2026-11-29 is a Sunday; the device's source time is 12:30 in Sofia (10:30Z).
        var slots = HeatPumpEnergy.Slots(Device(Fixture()).Consumption!, DateTimeOffset.Parse("2026-11-29T10:30:00Z"), Sofia);
        EnergySlot At(string resolution, int index) => slots.Single(slot => slot.Resolution == resolution && slot.Index == index);

        Assert.Equal(new DateTime(2026, 11, 28, 0, 0, 0), At("2h", 0).LocalStart);
        Assert.Equal(new DateTime(2026, 11, 29, 0, 0, 0), At("2h", 11).LocalEnd);
        Assert.Equal(new DateTime(2026, 11, 29, 0, 0, 0), At("2h", 12).LocalStart);
        Assert.Equal(DateTimeOffset.Parse("2026-11-28T22:00:00Z"), At("2h", 12).StartUtc);
        Assert.False(At("2h", 17).Preliminary);                       // 10:00–12:00 is closed
        Assert.True(At("2h", 18).Preliminary);                        // 12:00–14:00 is the open slot
        Assert.DoesNotContain(slots, slot => slot.Resolution == "2h" && slot.Index > 18);  // later buckets are null
        Assert.Equal(19, slots.Count(slot => slot.Resolution == "2h"));

        Assert.Equal(new DateTime(2026, 11, 16), At("day", 2).LocalStart.AddDays(-2));   // w[0] is last week's Monday
        Assert.Equal(new DateTime(2026, 11, 23), At("day", 7).LocalStart);                // this week starts Monday 23rd
        Assert.Equal(new DateTime(2026, 11, 29), At("day", 13).LocalStart);
        Assert.True(At("day", 13).Preliminary);
        Assert.False(At("day", 12).Preliminary);
        Assert.Equal(new DateTime(2025, 2, 1), At("month", 1).LocalStart);               // m[0] is last January
        Assert.Equal(new DateTime(2026, 1, 1), At("month", 12).LocalStart);
        Assert.Equal(new DateTime(2026, 11, 1), At("month", 22).LocalStart);
        Assert.True(At("month", 22).Preliminary);
        Assert.DoesNotContain(slots, slot => slot.Resolution == "month" && slot.Index == 23);

        var raw = HeatPumpEnergy.Raw(Device(Fixture()).Consumption!, DateTimeOffset.Parse("2026-11-29T10:30:00Z"), Sofia);
        Assert.Equal(["d", "w", "m"], raw.Select(series => series.Array));
        Assert.Equal(24, raw[0].Buckets.Count);
        Assert.Null(raw[1].Buckets[0].Value);
    }

    [Fact]
    public void AfterMidnightTodayBecomesYesterdayUnderTheSameKeys()
    {
        var before = HeatPumpEnergy.Slots(Consumption(d: Values(24, 1m)), DateTimeOffset.Parse("2026-11-29T21:50:00Z"), Sofia);
        var after = HeatPumpEnergy.Slots(Consumption(d: Values(24, 2m)), DateTimeOffset.Parse("2026-11-29T22:20:00Z"), Sofia);
        // 23:50 local on the 29th: today = 29th, so d[12..23] are the 29th. 00:20 on the 30th: d[0..11] are the 29th.
        var todayBefore = before.Where(slot => slot.Index >= 12).Select(slot => slot.LocalStart).ToArray();
        var yesterdayAfter = after.Where(slot => slot.Index < 12).Select(slot => slot.LocalStart).ToArray();
        Assert.Equal(todayBefore, yesterdayAfter);
        Assert.All(after.Where(slot => slot.Index < 12), slot => Assert.False(slot.Preliminary));
        Assert.Equal(new DateTime(2026, 11, 30), after.Single(slot => slot.Index == 12).LocalStart);
    }

    [Theory]
    [InlineData("2026-03-29", 23)]   // spring forward 03:00 → 04:00
    [InlineData("2026-10-25", 25)]   // fall back 04:00 → 03:00
    public void ADaylightSavingDayKeepsTwelveSlotsWithoutGapsOrDuplicates(string date, int hours)
    {
        var day = DateTime.Parse(date);
        var source = HeatPumpEnergy.ToUtc(day.AddHours(23).AddMinutes(30), Sofia);
        var slots = HeatPumpEnergy.Slots(Consumption(d: Values(24, 1m)), source, Sofia).Where(slot => slot.LocalStart.Date == day).ToArray();
        Assert.Equal(12, slots.Length);
        Assert.Equal(12, slots.Select(slot => slot.LocalStart).Distinct().Count());
        for (var index = 1; index < slots.Length; index++) Assert.Equal(slots[index - 1].EndUtc, slots[index].StartUtc);
        Assert.Equal(hours, (slots[^1].EndUtc - slots[0].StartUtc).TotalHours);
        var odd = slots.Single(slot => slot.LocalStart.Hour == 2);
        Assert.Equal(hours == 23 ? 1 : 3, (odd.EndUtc - odd.StartUtc).TotalHours);
    }

    [Fact]
    public void TwoHourSlotsDaysAndMondayToSundayWeeksGiveTheSameTotals()
    {
        // Two full weeks (Mon 16 – Sun 29 Nov) of 2-hour slots with varied values, plus provider daily values that must not double count.
        var rows = new List<EnergySlot>();
        var random = new Random(7);
        for (var day = new DateTime(2026, 11, 16); day <= new DateTime(2026, 11, 29); day = day.AddDays(1))
        {
            for (var slot = 0; slot < 12; slot++)
            {
                var start = day.AddHours(slot * 2);
                rows.Add(new(HeatPumpEnergy.Electrical, "2h", start, start.AddHours(2), HeatPumpEnergy.ToUtc(start, Sofia),
                    HeatPumpEnergy.ToUtc(start.AddHours(2), Sofia), random.Next(0, 300) / 100m, false, 'd', slot));
            }
            rows.Add(new(HeatPumpEnergy.Electrical, "day", day, day.AddDays(1), HeatPumpEnergy.ToUtc(day, Sofia),
                HeatPumpEnergy.ToUtc(day.AddDays(1), Sofia), 999m, false, 'w', 0));
        }
        var today = new DateTime(2026, 11, 30);
        var (twoHour, twoHourTotal) = HeatPumpEnergy.Aggregate(rows, "2h", new(2026, 11, 16), new(2026, 11, 29), Sofia, today);
        var (days, dayTotal) = HeatPumpEnergy.Aggregate(rows, "day", new(2026, 11, 16), new(2026, 11, 29), Sofia, today);
        var (weeks, weekTotal) = HeatPumpEnergy.Aggregate(rows, "week", new(2026, 11, 16), new(2026, 11, 29), Sofia, today);
        Assert.Equal(168, twoHour.Count);
        Assert.Equal(14, days.Count);
        Assert.Equal(2, weeks.Count);
        Assert.Equal(DayOfWeek.Monday, weeks[0].LocalStart.DayOfWeek);
        Assert.Equal(twoHourTotal.ElectricalKwh, dayTotal.ElectricalKwh);
        Assert.Equal(dayTotal.ElectricalKwh, weekTotal.ElectricalKwh);
        Assert.Equal(days.Take(7).Sum(day => day.ElectricalKwh), weeks[0].ElectricalKwh);
        Assert.DoesNotContain(days, day => day.ElectricalKwh == 999m);

        // An older day without complete 2-hour slots falls back to the provider's daily value from w.
        rows.RemoveAll(row => row.Resolution == "2h" && row.LocalStart.Date == new DateTime(2026, 11, 17) && row.Index > 3);
        var (fallback, _) = HeatPumpEnergy.Aggregate(rows, "day", new(2026, 11, 17), new(2026, 11, 17), Sofia, today);
        Assert.Equal(999m, Assert.Single(fallback).ElectricalKwh);
        Assert.Null(weekTotal.HeatKwh);
        Assert.Null(weekTotal.Cop);
    }

    [Fact]
    public void CopNeedsHeatAndElectricityAboveZero()
    {
        Assert.Equal(3m, HeatPumpEnergy.Cop(2m, 6m));
        Assert.Null(HeatPumpEnergy.Cop(0m, 5m));
        Assert.Null(HeatPumpEnergy.Cop(null, 5m));
        Assert.Null(HeatPumpEnergy.Cop(2m, null));
        var start = new DateTime(2026, 11, 29, 8, 0, 0);
        EnergySlot Row(string kind, decimal value, int hour) => new(kind, "2h", start.AddHours(hour), start.AddHours(hour + 2),
            HeatPumpEnergy.ToUtc(start.AddHours(hour), Sofia), HeatPumpEnergy.ToUtc(start.AddHours(hour + 2), Sofia), value, false, 'd', 16);
        var (points, totals) = HeatPumpEnergy.Aggregate([Row(HeatPumpEnergy.Electrical, 1.5m, 0), Row(HeatPumpEnergy.Heat, 4.5m, 0),
            Row(HeatPumpEnergy.Electrical, 0m, 2), Row(HeatPumpEnergy.Heat, 0.4m, 2)], "2h", new(2026, 11, 29), new(2026, 11, 29), Sofia,
            new DateTime(2026, 11, 30));
        Assert.Equal(3m, points[0].Cop);
        Assert.Null(points[1].Cop);
        Assert.Equal(1.5m, totals.ElectricalKwh);
        Assert.Equal(4.9m, totals.HeatKwh);
        Assert.Equal(3.27m, totals.Cop);
    }

    [HeatPumpMySqlFact]
    public async Task RepeatedPollsUpsertWithoutDuplicatesAndTheReadEndpointAggregates()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(HeatPumpMySqlFact.Variable)!);
        Assert.Equal("homeautomation_heatpump_energy_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var clock = new ManualClock(DateTimeOffset.Parse("2026-11-29T21:50:00Z"));
        var store = new HeatPumpEnergyStore(database, new Migrations(database), clock);
        await using var db = await database.OpenAsync(ct);
        var property = await db.ExecuteScalarAsync<long>("SELECT id FROM properties WHERE name='Countryside House'");
        var device = new DaikinDevice("gw", "zone", "Altherma", "altherma", HomeAutomation.Domain.Connectivity.Online,
            clock.GetUtcNow(), clock.GetUtcNow(), "on", "heating", null, 5, null, null, null, null, DaikinMapping.ReadOnlyControls, null,
            DaikinEquipment.HeatPump, Consumption: Consumption(d: Values(24, 0.5m), w: Values(14, 6m), m: Values(24, 150m)));
        await db.ExecuteAsync("INSERT INTO daikin_devices(public_id,owner_id,external_id,property_id,snapshot) VALUES('heatpump','owner','gw:zone',@property,@snapshot)",
            new { property, snapshot = JsonSerializer.Serialize(device) });

        Assert.Equal(await store.SaveAsync("heatpump", device, ct), await store.SaveAsync("heatpump", device, ct));
        var count = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM heatpump_energy_slots WHERE device_key='heatpump'");
        // Today's open slot is updated in place by the next poll.
        var later = device with { SourceAt = DateTimeOffset.Parse("2026-11-29T21:55:00Z"), Consumption = Consumption(d: Values(24, 0.75m)) };
        await store.SaveAsync("heatpump", later, ct);
        Assert.Equal(count, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM heatpump_energy_slots WHERE device_key='heatpump'"));
        Assert.Equal(0.75m, await db.ExecuteScalarAsync<decimal>(
            "SELECT value_kwh FROM heatpump_energy_slots WHERE device_key='heatpump' AND resolution='2h' AND local_start='2026-11-29 22:00:00'"));
        // After midnight the 29th arrives as yesterday under the same keys; its slots close.
        var nextDay = device with { SourceAt = DateTimeOffset.Parse("2026-11-29T22:20:00Z"), Consumption = Consumption(d: Values(24, 1m)) };
        await store.SaveAsync("heatpump", nextDay, ct);
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM heatpump_energy_slots WHERE device_key='heatpump' AND resolution='2h'
              AND local_start>='2026-11-29' AND local_start<'2026-11-30' AND (preliminary OR value_kwh<>1)
            """));
        Assert.Equal(count + 1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM heatpump_energy_slots WHERE device_key='heatpump'"));

        clock.Set(DateTimeOffset.Parse("2026-11-29T22:30:00Z"));
        var view = Assert.IsType<HeatPumpEnergyView>(await store.ReadAsync(property, "heatpump", "day", null, null, true, ct));
        Assert.Equal(new DateOnly(2026, 11, 30), view.To);
        Assert.False(view.HeatAvailable);
        Assert.Equal(12m, view.Points.Single(point => point.LocalStart == new DateTime(2026, 11, 29)).ElectricalKwh);
        Assert.NotNull(view.Raw);
        Assert.Null(await store.ReadAsync(property + 1, "heatpump", "day", null, null, false, ct));
    }

    private static decimal?[] Values(int length, decimal value) => Enumerable.Repeat<decimal?>(value, length).ToArray();

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;
        public void Set(DateTimeOffset value) => current = value;
        public override DateTimeOffset GetUtcNow() => current;
    }

    private sealed class HeatPumpMySqlFact : FactAttribute
    {
        public const string Variable = "HOMEAUTOMATION_HEATPUMP_ENERGY_TEST_MYSQL";
        public HeatPumpMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable, migrated homeautomation_heatpump_energy_test schema.";
        }
    }
}
