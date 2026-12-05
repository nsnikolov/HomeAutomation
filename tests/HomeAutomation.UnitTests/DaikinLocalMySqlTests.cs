using System.Text.Json;
using Dapper;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.DaikinLocal;
using HomeAutomation.Infrastructure.Growatt;
using HomeAutomation.Infrastructure.MySql;
using HomeAutomation.Infrastructure.Simulator;
using HomeAutomation.Infrastructure.Tuya;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>
/// The local Daikin stream in the real telemetry store: written beside ONECTA on the same endpoint, never touching device state,
/// and chosen the same way by the property state, the dashboard and the alert catalog; ONECTA stays the preferred history.
/// </summary>
public sealed class DaikinLocalMySqlTests
{
    private const string Variable = "HOMEAUTOMATION_DAIKIN_LOCAL_TEST_MYSQL";
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [DaikinLocalMySqlFact]
    public async Task LocalReadingsAreAnAdditionalStreamThatFallsBackToOnecta()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)!);
        Assert.Equal("homeautomation_daikin_local_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        var clock = new Clock(Start);
        await using var db = await database.OpenAsync(ct);
        var property = await db.ExecuteScalarAsync<long>("SELECT id FROM properties WHERE name='Countryside House'");

        // ONECTA's view: on, heating, 21 °C inside, observed six minutes ago.
        var cloud = new DaikinDevice("gw", "climate", "Sturgel Kitchen", "dx4", Connectivity.Online, Start.AddMinutes(-6), Start.AddMinutes(-6),
            "on", "heating", 21m, 5m, 21m, null, null, "auto", DaikinMapping.ReadOnlyControls, null, DaikinEquipment.AirConditioner,
            Available: true, ProviderReceivedAt: Start.AddMinutes(-5));
        var (discovery, batch) = DaikinService.TelemetryFor(cloud);
        await new TelemetryWriter(database, clock).StoreDaikinAsync(property, null, discovery, batch, ct);
        await db.ExecuteAsync("""
            INSERT INTO daikin_account(id,owner_id,status) VALUES(1,'owner','connected');
            INSERT INTO daikin_devices(public_id,owner_id,external_id,property_id,snapshot) VALUES('0000000000000000000000000kitchen','owner','gw:climate',@property,@snapshot);
            """, new { property, snapshot = JsonSerializer.Serialize(cloud) });
        var device = await db.ExecuteScalarAsync<long>("SELECT device_id FROM provider_bindings WHERE external_id='gw:climate'");
        var state = await StateRowAsync(db, device);

        var store = new DaikinLocalStore(database, clock);
        var target = Assert.IsType<DaikinLocalTarget>(await store.TargetAsync(device, ct));
        Assert.Equal(("Sturgel Kitchen", "gw:climate", property), (target.Name, target.ExternalId, target.PropertyId));
        Assert.Null(await store.TargetAsync(device + 1000, ct));

        clock.Now = Start.AddSeconds(-20);
        var reading = DaikinLocalReading.From(DaikinLocalParser.Parse("ret=OK,pow=0,mode=3,stemp=24.0,f_rate=4"),
            DaikinLocalParser.Parse("ret=OK,htemp=25.5,hhum=-,otemp=-,err=0,cmpfreq=999"), clock.GetUtcNow());
        await store.SaveAsync(target, reading.Samples(), ct);
        clock.Now = Start;

        // Same endpoint, own source, receipt-time provenance; device state, connectivity and inventory untouched.
        Assert.Equal(state, await StateRowAsync(db, device));
        Assert.Equal(5, await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM telemetry_samples x JOIN telemetry_series s ON s.id=x.series_id
            WHERE s.source_key='daikin-local' AND x.timestamp_source='serverReceived' AND s.endpoint_id=@EndpointId
            """, new { target.EndpointId }));
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM integration_connections WHERE provider_code='daikin-local'"));

        var holds = new TelemetryHoldPolicy(new(), new(), new(), new(), new(), new DaikinLocalOptions());
        var reader = new MonitoringReader(database, clock, new SimulatorOptions(), new GrowattOptions(), holds);
        var fresh = await reader.DeviceAsync(property, device, ct);
        Assert.Equal((25.5, false, "cooling"), (Number(fresh!, Metric.Temperature), Flag(fresh!, Metric.SwitchOn), Code(fresh!, Metric.OperatingMode)));
        Assert.Equal(Connectivity.Online, fresh!.Connectivity);
        Assert.Equal(25.5, (await DashboardAsync(db, property, holds, clock))[Metric.Temperature]);
        Assert.Equal(25.5, (await CatalogAsync(db, property, holds, clock))[Metric.Temperature]);

        // Five minutes without a local reading (no VPN): ONECTA again everywhere, and the device stays online.
        clock.Now = Start.AddMinutes(5);
        var fallback = await reader.DeviceAsync(property, device, ct);
        Assert.Equal((21.0, true, "heating"), (Number(fallback!, Metric.Temperature), Flag(fallback!, Metric.SwitchOn), Code(fallback!, Metric.OperatingMode)));
        Assert.Equal(Connectivity.Online, fallback!.Connectivity);
        Assert.Equal(21, (await DashboardAsync(db, property, holds, clock))[Metric.Temperature]);
        Assert.Equal(21, (await CatalogAsync(db, property, holds, clock))[Metric.Temperature]);
        Assert.Equal(state, await StateRowAsync(db, device));

        // History: ONECTA stays preferred; the local series is listed with its own 150-second hold.
        var history = new TelemetryHistoryReader(database, new Migrations(database), holds, new TelemetryHistoryOptions(), clock);
        var series = (await history.SeriesAsync(property, device, Metric.Temperature, ct)).ToList();
        Assert.Equal(("daikin", true), (series.Single(item => item.Preferred).Source, true));
        Assert.Equal(150, series.Single(item => item.Source == SourceSelection.DaikinLocal).MaximumHoldSeconds);
    }

    private static Task<StateRow> StateRowAsync(MySqlConnection db, long device) => db.QuerySingleAsync<StateRow>(
        "SELECT connectivity AS Connectivity, observed_at_utc AS Observed, fault_code AS Fault FROM device_state WHERE device_id=@device",
        new { device });

    private static IEnumerable<Application.MetricReading> Readings(Application.DeviceDetails device) =>
        device.Endpoints.SelectMany(endpoint => endpoint.Measurements);
    private static double? Number(Application.DeviceDetails device, Metric metric) => Readings(device).Single(item => item.Metric == metric).Number;
    private static bool? Flag(Application.DeviceDetails device, Metric metric) => Readings(device).Single(item => item.Metric == metric).Flag;
    private static string? Code(Application.DeviceDetails device, Metric metric) => Readings(device).Single(item => item.Metric == metric).Code;

    private static async Task<Dictionary<Metric, double?>> DashboardAsync(MySqlConnection db, long property, TelemetryHoldPolicy holds, Clock clock)
    {
        await using var tx = await db.BeginTransactionAsync();
        var sources = await DashboardSources.ReadAsync(tx, property, new TuyaOptions(), false, default, holds: holds, now: clock.GetUtcNow());
        await tx.CommitAsync();
        return sources.Where(source => source.Provider == "daikin").ToDictionary(source => source.Metric, source => source.Reading?.Number);
    }

    private static async Task<Dictionary<Metric, double?>> CatalogAsync(MySqlConnection db, long property, TelemetryHoldPolicy holds, Clock clock) =>
        (await AlertSignalReader.CatalogAsync(db, property, holds, clock.GetUtcNow(), default))
            .Where(entry => entry.Signal.Metric is not null && entry.DeviceId is not null)
            .ToDictionary(entry => entry.Signal.Metric!.Value, entry => entry.Number);

    private sealed record StateRow(string Connectivity, DateTime Observed, string? Fault);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class DaikinLocalMySqlFact : FactAttribute
    {
        public DaikinLocalMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable, migrated homeautomation_daikin_local_test schema.";
        }
    }
}
