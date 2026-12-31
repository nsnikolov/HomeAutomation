using System.Net;
using System.Text.Json;
using Dapper;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.Growatt;
using HomeAutomation.Infrastructure.MySql;
using HomeAutomation.Infrastructure.Simulator;
using HomeAutomation.Infrastructure.Tuya;
using Microsoft.AspNetCore.DataProtection;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>
/// Milestone 7D end to end on the disposable <c>homeautomation_history_test</c> schema: background activation with no
/// browser lease, the shared request budget, receipt-timed persistence through <see cref="TelemetryWriter"/>, and 7A
/// rollups that report only the coverage the readings support. No provider is contacted: HTTP fails closed and the
/// socket is a fixture channel.
/// </summary>
// Shares homeautomation_history_test with TelemetryHistoryMySqlTests, whose upgrade test drops and recreates tables.
[Collection("history-mysql")]
public sealed class EwelinkCollectionMySqlTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private const string Owner = "collection-owner";
    private const string App = "fixture-app";
    private const string AccountKey = "fixture-account-key";

    [CollectionMySqlFact]
    public async Task BackgroundWindowsPersistHonestHistoryWithoutAnyViewer()
    {
        var database = await ReadyAsync();
        var clock = new SettableClock(Start);
        var store = new EwelinkStore(database, new Migrations(database));
        var (property, foreign) = await PropertiesAsync(database);
        var vault = new EwelinkVault(new EphemeralDataProtectionProvider());
        var tokens = new EwelinkTokens("eu", "fixture-access", "fixture-refresh", Start.AddDays(1), Start.AddDays(2), AccountKey);
        var envelope = vault.Seal(Owner, App, tokens);
        await store.SaveTokensAsync(Owner, envelope, default);
        await store.ReportAsync(Owner, "connected", Start, Start.AddMinutes(5), default, Start);

        await DeviceAsync(store, Meter("meter-a"), property);
        await DeviceAsync(store, Meter("meter-offline") with { Connectivity = Connectivity.Offline }, property);
        await DeviceAsync(store, Meter("thermostat") with { Model = "THR320D", Uiid = 181 }, property);
        await DeviceAsync(store, Meter("meter-elsewhere"), foreign);
        await DeviceAsync(store, Meter("meter-unassigned"), null);

        var options = new EwelinkOptions { AppId = App, EnableWebSocket = true, ContinuousElectricalCollection = true, PollMinutes = 5 };
        var electrical = new EwelinkElectricalReporting(clock, options);
        var stats = new EwelinkCollectionStats(clock);
        using var http = new HttpClient(new RefusingHandler());
        using var gate = new EwelinkGate();
        var writer = new TelemetryWriter(database, clock);
        var service = new EwelinkService(options, new EwelinkClient(http, options, clock, new EwelinkPace(clock), store: store),
            store, gate, vault, new MonitoringReader(database, clock, new(), new()), writer, clock, new EwelinkRelayAudit(database),
            electrical);
        var identity = new EwelinkSocketIdentity(Owner, envelope, tokens);
        var sent = new List<string>();
        var channel = new EwelinkActivationChannel(AccountKey, clock, (text, _) =>
        {
            sent.Add(text);
            return ValueTask.CompletedTask;
        }, Start.ToUnixTimeMilliseconds());

        // A restart waits for its startup delay and stagger before the first window.
        Assert.Empty(await service.ElectricalTargetsAsync(identity, default, stats));
        clock.Now = Start.AddMinutes(6);
        await RefreshSeenAsync(store, clock.Now);
        var target = Assert.Single(await service.ElectricalTargetsAsync(identity, default, stats));
        Assert.Equal("meter-a", target.ExternalId);
        // Two scans so far: the offline meter and the meter in a property the account cannot read were skipped each time.
        var skipped = stats.Drain(TimeSpan.FromMinutes(15)).Counters;
        Assert.Contains("skipped.offlineOrStale=2", skipped, StringComparison.Ordinal);
        Assert.Contains("skipped.propertyScope=2", skipped, StringComparison.Ordinal);
        Assert.Empty(electrical.ViewedProperties(Owner));

        await ActivateAsync(target);
        var command = JsonDocument.Parse(Assert.Single(sent)).RootElement;
        Assert.Equal("update", command.GetProperty("action").GetString());
        Assert.Equal("uiActive", Assert.Single(command.GetProperty("params").EnumerateObject()).Name);
        Assert.Equal(1, await RequestsAsync(database, clock.Now));

        var firstAt = clock.Now.AddSeconds(3);
        clock.Now = firstAt;
        Assert.Equal((property, 3), await IngestAsync("120.50", "230.10", "0.52", firstAt));
        clock.Now = firstAt.AddSeconds(4);
        Assert.Null(await IngestAsync("120.50", "230.10", "0.52", clock.Now));

        // The next window is one interval later. An identical report there is current and is kept.
        clock.Now = Start.AddMinutes(14);
        await RefreshSeenAsync(store, clock.Now);
        Assert.Empty(await service.ElectricalTargetsAsync(identity, default, stats));
        clock.Now = firstAt.AddSeconds(-3).AddSeconds(900);
        await RefreshSeenAsync(store, clock.Now);
        await ActivateAsync(Assert.Single(await service.ElectricalTargetsAsync(identity, default, stats)));
        var secondAt = clock.Now.AddSeconds(2);
        clock.Now = secondAt;
        Assert.Equal((property, 3), await IngestAsync("120.50", "230.10", "0.52", secondAt));

        await using (var db = await database.OpenAsync(default))
        {
            var rows = (await db.QueryAsync<(string Metric, DateTime At, double Value, string? Source)>("""
                SELECT s.metric, h.observed_at_utc, h.numeric_value, h.timestamp_source
                FROM telemetry_samples h JOIN telemetry_series s ON s.id=h.series_id
                WHERE s.property_id=@property AND s.source_key='ewelink' AND s.metric IN ('ActivePower','Voltage','Current')
                ORDER BY s.metric, h.observed_at_utc
                """, new { property })).ToList();
            Assert.Equal(6, rows.Count);
            Assert.All(rows, row => Assert.Equal("serverReceived", row.Source));
            Assert.Equal([firstAt.UtcDateTime, secondAt.UtcDateTime],
                rows.Where(row => row.Metric == "ActivePower").Select(row => row.At).ToArray());
            Assert.DoesNotContain(rows, row => row.Value == 0);
            Assert.Equal(0, await db.ExecuteScalarAsync<int>("""
                SELECT COUNT(*) FROM telemetry_samples h JOIN telemetry_series s ON s.id=h.series_id
                WHERE s.property_id=@foreign
                """, new { foreign }));
        }

        // 7A: two readings, each held for the eWeLink electrical hold, give low coverage and partial estimated energy.
        clock.Now = Start.AddHours(1).AddMinutes(30);
        var holds = new TelemetryHoldPolicy(new GrowattOptions(), new DaikinOptions(), options, new TuyaOptions(), new SimulatorOptions());
        // Scoped to this test's property, so parallel tests sharing the fixture schema keep their own rollup state.
        var rollups = new TelemetryRollups(database, new Migrations(database), holds, new TelemetryHistoryOptions(), clock);
        await rollups.ExecuteBackfillAsync(await rollups.PlanBackfillAsync(new(property, null, null, null), default), default);
        var hold = holds.Hold("ewelink", Metric.ActivePower).TotalSeconds;
        await using (var db = await database.OpenAsync(default))
        {
            var hour = await db.QuerySingleAsync<(long Samples, double Covered, double? Positive)>("""
                SELECT CAST(r.sample_count AS SIGNED), r.covered_seconds, r.estimated_positive_wh
                FROM telemetry_rollups_hourly r JOIN telemetry_series s ON s.id=r.series_id
                WHERE s.property_id=@property AND s.metric='ActivePower' AND r.bucket_start_utc=@hour
                """, new { property, hour = Start.UtcDateTime });
            Assert.Equal(2, hour.Samples);
            Assert.Equal(2 * hold, hour.Covered, 6);
            Assert.True(hour.Covered / 3600 < 0.8);
            Assert.Equal(2 * 120.5 * hold / 3600, hour.Positive!.Value, 6);
        }

        // The daily electrical share stops activations for the rest of the UTC day; HTTP reconciliation still reserves.
        await using (var db = await database.OpenAsync(default))
            await db.ExecuteAsync("UPDATE ewelink_request_days SET requests=@share WHERE region='eu' AND day_utc=@day",
                new { share = EwelinkCollectionBudget.DailyElectricalShare, day = clock.Now.UtcDateTime.Date });
        await RefreshSeenAsync(store, clock.Now);
        var due = Assert.Single(await service.ElectricalTargetsAsync(identity, default, stats));
        var limited = await Assert.ThrowsAsync<EwelinkFailure>(() => service.SendElectricalActivationAsync(identity, due, channel, default));
        Assert.Equal("quotaExceeded", limited.Status);
        Assert.Equal(new DateTimeOffset(clock.Now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero), limited.RetryAt);
        await store.ReserveRequestAsync("eu", clock.Now, default);
        Assert.Equal(EwelinkCollectionBudget.DailyElectricalShare + 1, await RequestsAsync(database, clock.Now));
        Assert.Equal(2, sent.Count);

        async Task ActivateAsync(EwelinkRow row)
        {
            var reply = await service.SendElectricalActivationAsync(identity, row, channel, default);
            Assert.NotNull(reply);
            using var latest = JsonDocument.Parse(sent[^1]);
            using var ack = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                error = 0, apikey = AccountKey, deviceid = row.ExternalId, sequence = latest.RootElement.GetProperty("sequence").GetString()
            }));
            Assert.True(channel.Receive(ack.RootElement));
            Assert.Equal(0, await reply);
            electrical.Accepted(row.ExternalId);
        }

        Task<(long Property, int ElectricalSamples)?> IngestAsync(string power, string voltage, string current, DateTimeOffset at)
        {
            using var parameters = JsonDocument.Parse(JsonSerializer.Serialize(new { power, voltage, current }));
            return service.IngestSocketEventAsync(identity, "meter-a", parameters.RootElement.Clone(),
                new(at, EwelinkSocketTimeSource.ServerReceived), default, null);
        }
    }

    /// <summary>
    /// Prompt 0093: the manual hundredDaysKwh probe charges one request and writes nothing else: no telemetry, no
    /// device_energy_days, no snapshot change, even when the data arrives as a device update that goes on to ingestion.
    /// </summary>
    [CollectionMySqlFact]
    public async Task EnergyHistoryProbeWritesNoTelemetryAndNoEnergyDays()
    {
        var database = await ReadyAsync();
        var clock = new SettableClock(Start);
        var store = new EwelinkStore(database, new Migrations(database));
        var (property, _) = await PropertiesAsync(database);
        var vault = new EwelinkVault(new EphemeralDataProtectionProvider());
        var tokens = new EwelinkTokens("eu", "fixture-access", "fixture-refresh", Start.AddDays(1), Start.AddDays(2), AccountKey);
        var envelope = vault.Seal(Owner, App, tokens);
        await store.SaveTokensAsync(Owner, envelope, default);
        await store.ReportAsync(Owner, "connected", Start, Start.AddMinutes(5), default, Start);
        await DeviceAsync(store, Meter("meter-a") with { TimeZone = 2 }, property);
        var row = (await store.DevicesAsync(Owner, default)).Single();

        var options = new EwelinkOptions { AppId = App, EnableWebSocket = true, PollMinutes = 5 };
        var link = new EwelinkSocketLink(clock);
        using var http = new HttpClient(new RefusingHandler());
        using var gate = new EwelinkGate();
        var service = new EwelinkService(options, new EwelinkClient(http, options, clock, new EwelinkPace(clock), store: store),
            store, gate, vault, new MonitoringReader(database, clock, new(), new()), new TelemetryWriter(database, clock), clock,
            new EwelinkRelayAudit(database), new EwelinkElectricalReporting(clock, options), link);
        var identity = new EwelinkSocketIdentity(Owner, envelope, tokens);
        var sent = new List<string>();
        EwelinkActivationChannel channel = null!;
        channel = new EwelinkActivationChannel(AccountKey, clock, (text, _) =>
        {
            sent.Add(text);
            using var request = JsonDocument.Parse(text);
            using var ack = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                error = 0, apikey = AccountKey, deviceid = "meter-a", sequence = request.RootElement.GetProperty("sequence").GetString()
            }));
            Assert.True(channel.Receive(ack.RootElement));
            using var update = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                action = "update", apikey = AccountKey, userAgent = "device", deviceid = "meter-a",
                @params = new { hundredDaysKwhData = "010203000000" }
            }));
            // A device update is passed on to normal processing; the field maps to no measurement.
            Assert.False(channel.Receive(update.RootElement));
            return ValueTask.CompletedTask;
        }, Start.ToUnixTimeMilliseconds());
        link.Attach(identity, channel);
        var before = await CountsAsync();

        var result = await service.ProbeEnergyHistoryAsync(Owner, property, row.Id, default);
        Assert.Equal("ok", result.Status);
        Assert.Equal("010203000000", result.Raw);
        Assert.Equal([1.23, 0], result.Days.Select(day => day.Kwh));
        Assert.Equal(2, result.DeviceTimeZone);
        Assert.Single(sent);
        using (var parameters = JsonDocument.Parse("""{"hundredDaysKwhData":"010203000000"}"""))
            Assert.Null(await service.IngestSocketEventAsync(identity, "meter-a", parameters.RootElement.Clone(),
                new(Start, EwelinkSocketTimeSource.ServerReceived), default, null));

        var after = await CountsAsync();
        Assert.Equal(before with { Requests = before.Requests + 1 }, after);
        Assert.Equal(0, after.Samples);
        Assert.Equal(0, after.EnergyDays);
        Assert.Equal(row.Snapshot, (await store.DevicesAsync(Owner, default)).Single().Snapshot);
        var limited = await Assert.ThrowsAsync<EwelinkFailure>(() => service.ProbeEnergyHistoryAsync(Owner, property, row.Id, default));
        Assert.Equal(("rateLimited", Start.AddMinutes(10)), (limited.Status, limited.RetryAt));
        Assert.Equal(after, await CountsAsync());

        async Task<(long Samples, long EnergyDays, long Requests)> CountsAsync()
        {
            await using var db = await database.OpenAsync(default);
            return await db.QuerySingleAsync<(long, long, long)>("""
                SELECT (SELECT COUNT(*) FROM telemetry_samples h JOIN telemetry_series s ON s.id=h.series_id WHERE s.property_id=@property),
                       (SELECT COUNT(*) FROM device_energy_days WHERE property_id=@property),
                       (SELECT COALESCE(SUM(requests),0) FROM ewelink_request_days)
                """, new { property });
        }
    }

    [CollectionMySqlFact]
    public async Task TheArchiveStoresClosedDaysOnceAndKeepsDeviceValuesOverExports()
    {
        var database = await ReadyAsync();
        var migrations = new Migrations(database);
        Assert.True(await migrations.VerifyMeasuredEnergyAsync(default));
        var clock = new SettableClock(Start);
        var store = new EwelinkStore(database, migrations);
        var (property, _) = await PropertiesAsync(database);
        var vault = new EwelinkVault(new EphemeralDataProtectionProvider());
        var tokens = new EwelinkTokens("eu", "fixture-access", "fixture-refresh", Start.AddDays(1), Start.AddDays(2), AccountKey);
        var envelope = vault.Seal(Owner, App, tokens);
        await store.SaveTokensAsync(Owner, envelope, default);
        await store.ReportAsync(Owner, "connected", Start, Start.AddMinutes(5), default, Start);
        await DeviceAsync(store, Meter("meter-a") with { TimeZone = 2 }, property);
        await DeviceAsync(store, Meter("meter-b"), property);
        // The device rows that the first telemetry write creates in production.
        await using (var db = await database.OpenAsync(default))
            await db.ExecuteAsync("""
                INSERT INTO devices(property_id,inventory_key,name,kind,manufacturer,model)
                VALUES(@property,CONCAT('ewelink:',UPPER(SHA2(@external,256))),@external,'SmartSwitch','','PSF-X67')
                """, new[] { new { property, external = "meter-a" }, new { property, external = "meter-b" } });
        var rows = await store.DevicesAsync(Owner, default);
        var row = rows.Single(item => item.ExternalId == "meter-a");
        var device = row.DeviceId ?? throw new InvalidOperationException("The assigned meter has no device row.");
        var other = rows.Single(item => item.ExternalId == "meter-b").DeviceId!.Value;

        var options = new EwelinkOptions { AppId = App, EnableWebSocket = true, PollMinutes = 5 };
        var link = new EwelinkSocketLink(clock);
        var archive = new EwelinkEnergyArchive(database, migrations);
        using var http = new HttpClient(new RefusingHandler());
        using var gate = new EwelinkGate();
        var service = new EwelinkService(options, new EwelinkClient(http, options, clock, new EwelinkPace(clock), store: store),
            store, gate, vault, new MonitoringReader(database, clock, new(), new()), new TelemetryWriter(database, clock), clock,
            new EwelinkRelayAudit(database), new EwelinkElectricalReporting(clock, options), link, null, archive,
            new EwelinkEnergyHistoryOptions { Enabled = true });
        var identity = new EwelinkSocketIdentity(Owner, envelope, tokens);
        var sent = new List<string>();
        EwelinkActivationChannel channel = null!;
        channel = new EwelinkActivationChannel(AccountKey, clock, (text, _) =>
        {
            sent.Add(text);
            using var request = JsonDocument.Parse(text);
            using var ack = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                error = 0, apikey = AccountKey, deviceid = "meter-a", sequence = request.RootElement.GetProperty("sequence").GetString(),
                config = new { hundredDaysKwhData = EwelinkEnergyHistoryTests.LiveRaw }
            }));
            Assert.True(channel.Receive(ack.RootElement));
            return ValueTask.CompletedTask;
        }, Start.ToUnixTimeMilliseconds());
        link.Attach(identity, channel);

        // The probe with the archive on: 99 closed days, never today's open day (the fixture property is in UTC).
        var probe = await service.ProbeEnergyHistoryAsync(Owner, property, row.Id, default);
        Assert.Equal(("ok", true, 1079.74), (probe.Status, probe.Archived, probe.ClosedKwh));
        var stored = await StoredAsync(device);
        Assert.Equal(99, stored.Count);
        Assert.DoesNotContain(stored, day => day.Date == DateOnly.FromDateTime(Start.UtcDateTime));
        Assert.Equal((DateOnly.FromDateTime(Start.UtcDateTime).AddDays(-1), 14.66m, "device"), stored[^1]);
        Assert.Equal(1079.74m, stored.Sum(day => day.Kwh));
        Assert.All(stored, day => Assert.Equal("device", day.Source));
        await using (var db = await database.OpenAsync(default))
            Assert.Equal(2.00m, await db.ExecuteScalarAsync<decimal>(
                "SELECT DISTINCT device_time_zone FROM device_energy_measured_days WHERE device_id=@device", new { device }));

        // The daily schedule sees today's probe and stores again without a second request; nothing is duplicated.
        var source = (IEwelinkEnergyArchiveSource)service;
        var candidates = await source.CandidatesAsync(default);
        var candidate = Assert.Single(candidates, item => item.DeviceId == device);
        Assert.True(candidate.Online);
        Assert.Equal(Start, candidate.LastFetched);
        clock.Now = Start.AddHours(1);
        var reused = await source.ArchiveAsync(candidate, default);
        Assert.Equal(("ok", false), (reused.Status, reused.Sent));
        Assert.Equal((0, 0, 99), (reused.Saved!.Inserted, reused.Saved.Updated, reused.Saved.Unchanged));
        Assert.Single(sent);
        Assert.Equal(99, (await StoredAsync(device)).Count);

        // Export import for the second meter: only the window exported-on − 99 … − 1, dry run first.
        var exportedOn = new DateOnly(2026, 11, 26);
        EwelinkMeasuredDay[] export =
        [
            new(exportedOn.AddDays(-100), 9m), new(exportedOn.AddDays(-99), 1.5m), new(exportedOn.AddDays(-2), 2.25m),
            new(exportedOn.AddDays(-1), 3m), new(exportedOn, 4m)
        ];
        var dry = await archive.ImportExportAsync(other, export, exportedOn, true, Start, default);
        Assert.Equal((5, 3, 3, 0, 6.75m, property), (dry.InFile, dry.InWindow, dry.Inserted, dry.AlreadyStored, dry.InsertedKwh, dry.PropertyId));
        Assert.Empty(await StoredAsync(other));
        var imported = await archive.ImportExportAsync(other, export, exportedOn, false, Start, default);
        Assert.Equal(3, imported.Inserted);
        Assert.All(await StoredAsync(other), day => Assert.Equal("export", day.Source));
        Assert.Equal(0, (await archive.ImportExportAsync(other, export, exportedOn, false, Start, default)).Inserted);
        // An export never replaces a device value.
        var onDevice = await archive.ImportExportAsync(device, [new(exportedOn.AddDays(-1), 99m)], exportedOn, false, Start, default);
        Assert.Equal((0, 1), (onDevice.Inserted, onDevice.AlreadyStored));
        Assert.Equal(14.66m, (await StoredAsync(device))[^1].Kwh);
        await Assert.ThrowsAsync<InvalidOperationException>(() => archive.ImportExportAsync(-1, export, exportedOn, true, Start, default));

        // A device value replaces an export value; a change above 0.005 kWh updates and is reported; within it, unchanged.
        var replaced = await archive.SaveDeviceDaysAsync(other, property,
            [new(exportedOn.AddDays(-2), 2.25m), new(exportedOn.AddDays(-1), 3.1m), new(exportedOn.AddDays(-3), 0.4m)], null, Start, default);
        Assert.Equal((1, 0, 2, 0), (replaced.Inserted, replaced.Updated, replaced.ReplacedExport, replaced.Unchanged));
        Assert.Empty(replaced.Changed);
        var later = await archive.SaveDeviceDaysAsync(other, property,
            [new(exportedOn.AddDays(-2), 2.254m), new(exportedOn.AddDays(-1), 3.2m)], null, Start.AddDays(1), default);
        Assert.Equal((0, 1, 0, 1), (later.Inserted, later.Updated, later.ReplacedExport, later.Unchanged));
        Assert.Equal((exportedOn.AddDays(-1), 3.1m, 3.2m), Assert.Single(later.Changed));
        var final = await StoredAsync(other);
        Assert.Equal(4, final.Count);
        Assert.Equal([(exportedOn.AddDays(-99), 1.5m, "export"), (exportedOn.AddDays(-3), 0.4m, "device"),
            (exportedOn.AddDays(-2), 2.25m, "device"), (exportedOn.AddDays(-1), 3.2m, "device")], final);
        Assert.Equal(new Dictionary<long, DateTimeOffset> { [device] = Start, [other] = Start.AddDays(1) },
            await archive.LastFetchedAsync([device, other], default));

        async Task<List<(DateOnly Date, decimal Kwh, string Source)>> StoredAsync(long id)
        {
            await using var db = await database.OpenAsync(default);
            return (await db.QueryAsync<(DateTime Date, decimal Kwh, string Source)>(
                "SELECT local_date, kwh, source FROM device_energy_measured_days WHERE device_id=@id ORDER BY local_date", new { id }))
                .Select(day => (DateOnly.FromDateTime(day.Date), day.Kwh, day.Source)).ToList();
        }
    }

    private static EwelinkDevice Meter(string id) => new(id, "Fixture " + id, "PSF-X67", "", false, Connectivity.Online,
        Start, true, false, Start, Uiid: 32);

    private static async Task DeviceAsync(EwelinkStore store, EwelinkDevice device, long? property)
    {
        await store.SaveAsync(Owner, device, default);
        if (property is { } assigned)
        {
            var row = (await store.DevicesAsync(Owner, default)).Single(item => item.ExternalId == device.ExternalId);
            await store.AssignAsync(row, Owner, assigned, null, default);
        }
    }

    /// <summary>What the five-minute HTTP synchronization does to reachability; socket measurements are preserved.</summary>
    private static async Task RefreshSeenAsync(EwelinkStore store, DateTimeOffset at)
    {
        foreach (var row in await store.DevicesAsync(Owner, default))
            await store.SaveAsync(Owner, row.Device with { SeenAt = at }, default);
    }

    private static async Task<long> RequestsAsync(Database database, DateTimeOffset at)
    {
        await using var db = await database.OpenAsync(default);
        return await db.ExecuteScalarAsync<long>("SELECT COALESCE(SUM(requests),0) FROM ewelink_request_days WHERE day_utc=@day",
            new { day = at.UtcDateTime.Date });
    }

    private static async Task<(long Property, long Foreign)> PropertiesAsync(Database database)
    {
        await using var db = await database.OpenAsync(default);
        var property = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Collection fixture','UTC'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N") });
        var foreign = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Other fixture','UTC'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N") });
        await db.ExecuteAsync("""
            INSERT INTO identity_users(id,email,normalized_email,password_hash,security_stamp,concurrency_stamp)
            VALUES(@Owner,'collection@example.test','COLLECTION@EXAMPLE.TEST','fixture','fixture','fixture');
            INSERT INTO property_memberships(property_id,user_id,role_code) VALUES(@property,@Owner,'viewer');
            """, new { Owner, property });
        return (property, foreign);
    }

    private static async Task<Database> ReadyAsync()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(CollectionMySqlFact.Variable)
            ?? throw new InvalidOperationException("A disposable history MySQL test database is required."));
        Assert.Equal("homeautomation_history_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        await new Migrations(database).ApplyAsync(default);
        await using var db = await database.OpenAsync(default);
        await db.ExecuteAsync("""
            DELETE FROM ewelink_relay_commands; DELETE FROM ewelink_devices; DELETE FROM ewelink_account; DELETE FROM ewelink_request_days;
            DELETE FROM property_memberships WHERE user_id=@Owner; DELETE FROM identity_users WHERE id=@Owner;
            """, new { Owner });
        return database;
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Milestone 7D tests never contact the provider.");
    }

    private sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CollectionMySqlFact : FactAttribute
    {
        public const string Variable = "HOMEAUTOMATION_HISTORY_TEST_MYSQL";

        public CollectionMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable homeautomation_history_test schema.";
        }
    }
}
