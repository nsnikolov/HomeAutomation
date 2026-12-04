using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>
/// Grid outage episodes end to end on a disposable MySQL schema with mocked controls that keep device state: snapshot, shed, battery step,
/// restart, stale data, a repeated outage during restoring, a manual change, paced restore, notifications, and the same episode in simulation.
/// No provider is contacted and no device command leaves the process.
/// </summary>
[Collection("automation-mysql")]
public sealed class AutomationEpisodeMySqlTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 20, 0, 0, TimeSpan.Zero);
    private const string Variable = "HOMEAUTOMATION_AUTOMATION_TEST_MYSQL";

    [EpisodeMySqlFact]
    public async Task ALiveOutageEpisodeShedsRestoresAndSurvivesARestartAndARepeatedOutage()
    {
        var f = await FixtureAsync();
        var relays = new FakeControl("ewelink", f.Clock);
        var climate = new FakeControl("daikin", f.Clock);
        relays.Add(f.Boiler, "boiler", power: "on");
        relays.Add(f.Cooker, "cooker", power: "on");
        climate.Add(f.Ac, "ac", power: "on", mode: "cooling", target: 22, fan: "auto");
        IReadOnlyList<IAutomationDeviceControl> controls = [relays, climate];
        var store = new AutomationStore(f.Db, f.Clock, controls);
        foreach (var device in new[] { f.Boiler, f.Cooker, f.Ac })
            Assert.Equal(ManagementStatus.Done, (await store.SetDeviceAsync(f.Owner, f.Property, device, new(true, Confirmed: true), default)).Status);
        Assert.Equal(ManagementStatus.Done, (await store.SetLiveAsync(f.Owner, f.Property, new(true, true), default)).Status);

        // The template is built from the property's inverters, relays and air conditioners.
        var draft = Assert.Single((await store.TemplatesAsync(f.Owner, f.Property, default))!);
        Assert.Equal(("Отпадане на мрежата", false, AutomationMode.Simulate), (draft.Name, draft.Enabled, draft.Mode));
        Assert.Equal([(f.Boiler, "power", "off", RestoreMode.RestorePrevious), (f.Cooker, "power", "off", RestoreMode.None),
            (f.Ac, "fan", "quiet", RestoreMode.RestorePrevious), (f.Ac, "target", "-2", RestoreMode.RestorePrevious)],
            draft.Actions.Select(action => (action.DeviceId, action.Operation, action.Value, action.Restore)));
        Assert.All(draft.Steps!, step => Assert.False(step.Enabled));
        // Live with the 50% battery step enabled, for this test.
        var rule = (await store.CreateAsync(f.Owner, f.Property, draft with
        {
            Enabled = true, Mode = AutomationMode.Live, Steps = [draft.Steps![0] with { Enabled = true }, draft.Steps[1]],
        }, default)).Id!.Value;
        var engine = new AutomationEngine(f.Db, f.Clock);

        // Grid present, then lost on both inverters: the episode starts after the 2-minute hold.
        await GridAsync(f, 230, T0);
        await EvaluateAsync(f, engine, controls, T0);
        await GridAsync(f, 0, T0.AddMinutes(1));
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(1));
        Assert.Empty(relays.Sent);
        await GridAsync(f, 0, T0.AddMinutes(3));
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(3));
        Assert.Equal(["boiler power off", "cooker power off"], relays.Sent);
        Assert.Equal(["ac fan quiet", "ac target 20"], climate.Sent);
        Assert.All(relays.Rules.Concat(climate.Rules), sent => Assert.Equal(rule, sent));
        var episode = Assert.Single((await store.OverviewAsync(f.Viewer, f.Property, default))!.Episodes!);
        Assert.Equal(("active", AutomationMode.Live, "стабилна мрежа", 300), (episode.Status, episode.Mode, episode.RecoveryLabel, episode.EndHoldSeconds));
        Assert.Equal([("power", "on", "off"), ("power", "on", "off"), ("fan", "auto", "quiet"), ("target", "22", "20")],
            episode.Entries.Select(entry => (entry.Operation, entry.Before, entry.Applied)));
        Assert.Equal(1L, await ScalarAsync(f, $"SELECT COUNT(*) FROM alert_incidents WHERE correlation_key = 'automation.episode:{rule}' AND status = 'active'"));
        Assert.Equal(1L, await ScalarAsync(f, "SELECT COUNT(*) FROM notifications n JOIN alert_incidents i ON i.id = n.incident_id " +
            $"WHERE i.correlation_key = 'automation.episode:{rule}' AND n.kind = 'activated'"));

        // Battery below 50% for 2 minutes: the step switches the air conditioner off, recorded in the same episode.
        await GridAsync(f, 0, T0.AddMinutes(4), soc: 45);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(4));
        await GridAsync(f, 0, T0.AddMinutes(6), soc: 44);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(6));
        Assert.Equal(["ac fan quiet", "ac target 20", "ac power off"], climate.Sent);

        // A restart: a new engine continues the same episode from the database.
        engine = new AutomationEngine(f.Db, f.Clock);
        // Stale readings neither end the episode nor start anything.
        await GridAsync(f, 230, T0.AddMinutes(8), soc: 44);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(8));
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(24));
        Assert.Equal("active", await TextAsync(f, $"SELECT status FROM automation_episodes WHERE rule_id = {rule}"));

        // Grid stable for 5 minutes: restoring starts, newest change first: the air conditioner (power, target, fan) in one step.
        await GridAsync(f, 230, T0.AddMinutes(25), soc: 50);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(25));
        await GridAsync(f, 230, T0.AddMinutes(30), soc: 52);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(30));
        Assert.Equal("restoring", await TextAsync(f, $"SELECT status FROM automation_episodes WHERE rule_id = {rule}"));
        Assert.Equal(["ac fan quiet", "ac target 20", "ac power off", "ac power on", "ac target 22", "ac fan auto"], climate.Sent);
        Assert.Equal(["boiler power off", "cooker power off"], relays.Sent);

        // The grid drops again during restoring: restoring stops, the loads are shed again and the first snapshot is kept.
        await GridAsync(f, 0, T0.AddMinutes(30.5), soc: 52);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(30.5));
        await GridAsync(f, 0, T0.AddMinutes(33), soc: 52);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(33));
        Assert.Equal("active", await TextAsync(f, $"SELECT status FROM automation_episodes WHERE rule_id = {rule}"));
        Assert.Equal(1L, await ScalarAsync(f, $"SELECT interruptions FROM automation_episodes WHERE rule_id = {rule}"));
        Assert.Equal(["ac fan quiet", "ac target 20", "ac power off", "ac power on", "ac target 22", "ac fan auto", "ac fan quiet", "ac target 20", "ac power off"],
            climate.Sent);
        Assert.Equal(["boiler power off", "cooker power off"], relays.Sent);
        var kept = (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))!.Single().Entries;
        Assert.Equal(["on", "on", "auto", "22", "on"], kept.Select(entry => entry.Before));

        // Someone switches the boiler on by hand during the episode: it is left as it is.
        relays.Manual(f.Boiler, T0.AddMinutes(35));
        await GridAsync(f, 230, T0.AddMinutes(36), soc: 55);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(36));
        await GridAsync(f, 230, T0.AddMinutes(41), soc: 56);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(41));
        Assert.Equal("restoring", await TextAsync(f, $"SELECT status FROM automation_episodes WHERE rule_id = {rule}"));
        // Paced: nothing else until 45 seconds have passed.
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(41).AddSeconds(30));
        Assert.Equal(12, climate.Sent.Count);
        Assert.Equal(["ac power on", "ac target 22", "ac fan auto"], climate.Sent[9..]);
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(41).AddSeconds(50));
        Assert.Equal("closed", await TextAsync(f, $"SELECT status FROM automation_episodes WHERE rule_id = {rule}"));
        Assert.Equal(["boiler power off", "cooker power off"], relays.Sent);
        var closed = (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))!.Single();
        Assert.Equal([("boiler", "not_restored", AutomationSkip.ManualChange), ("cooker", "kept", AutomationSkip.RestoreNone),
            ("bedroom ac", "restored", null), ("bedroom ac", "restored", null), ("bedroom ac", "restored", null)],
            closed.Entries.Select(entry => (entry.DeviceName.ToLowerInvariant(), entry.Status, entry.Reason)));
        Assert.Equal("resolved", await TextAsync(f, $"SELECT status FROM alert_incidents WHERE correlation_key = 'automation.episode:{rule}'"));
        var summary = await TextAsync(f, "SELECT n.body FROM notifications n JOIN alert_incidents i ON i.id = n.incident_id " +
            $"WHERE i.correlation_key = 'automation.episode:{rule}' AND n.kind = 'resolved'");
        Assert.Contains("Върнати: Bedroom AC", summary!);
        Assert.Contains("оставени: Cooker", summary!);
        Assert.Contains("не са върнати: Boiler (manualChange)", summary!);
        var runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: rule, Limit: 200), default))!;
        Assert.Contains(runs, run => run is { Phase: "restore", Result: AutomationResult.Confirmed });
        Assert.Contains(runs, run => run is { Phase: "reapply" });
        Assert.Contains(runs, run => run is { Phase: "step", Operation: "power", Value: "off" });
        Assert.All(runs.Where(run => run.Phase != "single"), run => Assert.NotNull(run.EpisodeId));
    }

    [EpisodeMySqlFact]
    public async Task ASimulatedEpisodeRecordsWouldRunAndWouldRestoreWithoutCommands()
    {
        var f = await FixtureAsync();
        var relays = new FakeControl("ewelink", f.Clock);
        var climate = new FakeControl("daikin", f.Clock);
        relays.Add(f.Boiler, "boiler", power: "on");
        relays.Add(f.Cooker, "cooker", power: "on");
        climate.Add(f.Ac, "ac", power: "on", mode: "cooling", target: 22, fan: "auto");
        IReadOnlyList<IAutomationDeviceControl> controls = [relays, climate];
        var store = new AutomationStore(f.Db, f.Clock, controls);
        foreach (var device in new[] { f.Boiler, f.Cooker, f.Ac })
            await store.SetDeviceAsync(f.Owner, f.Property, device, new(true, Confirmed: true), default);
        var draft = Assert.Single((await store.TemplatesAsync(f.Owner, f.Property, default))!);
        // The property's live switch is off (and a live rule could not even be saved): everything is a simulation.
        var rule = (await store.CreateAsync(f.Owner, f.Property, draft with { Enabled = true }, default)).Id!.Value;
        var engine = new AutomationEngine(f.Db, f.Clock);
        await GridAsync(f, 0, T0);
        await EvaluateAsync(f, engine, controls, T0);
        await GridAsync(f, 0, T0.AddMinutes(2));
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(2));
        await GridAsync(f, 230, T0.AddMinutes(3));
        await EvaluateAsync(f, engine, controls, T0.AddMinutes(3));
        await GridAsync(f, 230, T0.AddMinutes(8));
        for (var seconds = 0; seconds <= 180; seconds += 50) await EvaluateAsync(f, engine, controls, T0.AddMinutes(8).AddSeconds(seconds));
        Assert.Empty(relays.Sent);
        Assert.Empty(climate.Sent);
        var episode = (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))!.Single();
        Assert.Equal(("closed", AutomationMode.Simulate), (episode.Status, episode.Mode));
        // The snapshot is taken from the current readings, so the history shows what would have come back.
        Assert.Equal([("on", "off", "would_restore"), ("on", "off", "kept"), ("auto", "quiet", "would_restore"), ("22", "20", "would_restore")],
            episode.Entries.Select(entry => (entry.Before, entry.Applied, entry.Status)));
        var runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: rule, Limit: 100), default))!;
        Assert.Equal(4, runs.Count(run => run.Result == AutomationResult.WouldRun));
        Assert.Equal(3, runs.Count(run => run.Result == AutomationResult.WouldRestore));
        Assert.All(runs, run => Assert.Equal(AutomationMode.Simulate, run.Mode));
        Assert.Equal("info", await TextAsync(f, $"SELECT severity FROM alert_incidents WHERE correlation_key = 'automation.episode:{rule}'"));
    }

    private static async Task EvaluateAsync(Fixture f, AutomationEngine engine, IReadOnlyList<IAutomationDeviceControl> controls, DateTimeOffset at)
    {
        f.Clock.Now = at;
        await engine.EvaluateAsync(f.Property, controls, default);
    }

    private static async Task GridAsync(Fixture f, double volts, DateTimeOffset at, double soc = 80)
    {
        await WriteAsync(f, "growatt", "inverter-a", "Inverter A", DeviceKind.Inverter, "ac", Capability.VoltageMeasurement,
            Sample.Numeric(Metric.GridVoltage, at, volts), at);
        await WriteAsync(f, "growatt", "inverter-b", "Inverter B", DeviceKind.Inverter, "ac", Capability.VoltageMeasurement,
            Sample.Numeric(Metric.GridVoltage, at, volts), at);
        await WriteAsync(f, "growatt", "battery", "Battery", DeviceKind.Battery, "battery", Capability.BatteryLevel, Sample.Numeric(Metric.BatterySoc, at, soc), at);
    }

    private static async Task WriteAsync(Fixture f, string provider, string external, string name, DeviceKind kind, string endpoint, Capability capability,
        Sample sample, DateTimeOffset at)
    {
        var id = $"{f.Prefix}-{external}";
        var device = new DiscoveredDevice(id, name, kind, "", "Fixture", "Model", [new DeviceEndpoint(endpoint, endpoint, [capability])]);
        var batch = new ObservationBatch(at, [new DeviceObservation(id, Connectivity.Online, null, [new EndpointObservation(endpoint, [sample])], at)], []);
        await new TelemetryWriter(f.Db, f.Clock).StoreCloudDeviceAsync(provider, f.Property, null, device, batch, default);
    }

    private static async Task<long> ScalarAsync(Fixture f, string sql)
    {
        await using var db = await f.Db.OpenAsync(default);
        return await db.ExecuteScalarAsync<long>(sql, new { f.Property });
    }

    private static async Task<string?> TextAsync(Fixture f, string sql)
    {
        await using var db = await f.Db.OpenAsync(default);
        return await db.ExecuteScalarAsync<string?>(sql, new { f.Property });
    }

    private static async Task<Fixture> FixtureAsync()
    {
        var configured = Environment.GetEnvironmentVariable(Variable) ?? throw new InvalidOperationException("A disposable automation MySQL test database is required.");
        var builder = new MySqlConnectionStringBuilder(configured);
        Assert.Equal("homeautomation_automation_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        await new Migrations(database).ApplyAsync(default);
        await using var db = await database.OpenAsync(default);
        var prefix = Guid.NewGuid().ToString("N")[..8];
        var property = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties (site_key, name, time_zone) VALUES (@key, @name, 'Europe/Sofia'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N"), name = "Episode House " + prefix });
        var users = Enumerable.Range(0, 2).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
        foreach (var user in users)
            await db.ExecuteAsync("""
                INSERT INTO identity_users (id, email, normalized_email, password_hash, security_stamp, concurrency_stamp)
                VALUES (@user, CONCAT(@user, '@example.test'), UPPER(CONCAT(@user, '@example.test')), 'x', 'x', 'x')
                """, new { user });
        await db.ExecuteAsync("INSERT INTO property_memberships (property_id, user_id, role_code) VALUES (@property, @owner, 'Owner'), (@property, @viewer, 'Viewer')",
            new { property, owner = users[0], viewer = users[1] });
        var f = new Fixture(database, property, users[0], users[1], prefix, new MutableClock(T0.AddMinutes(-1)));
        await GridAsync(f, 230, T0.AddMinutes(-1));
        foreach (var (external, name, kind, provider) in new[] { ("boiler", "Boiler", DeviceKind.SmartSwitch, "ewelink"),
                     ("cooker", "Cooker", DeviceKind.SmartSwitch, "ewelink"), ("ac", "Bedroom AC", DeviceKind.AirConditioner, "daikin") })
            await WriteAsync(f, provider, external, name, kind, "main", Capability.Switch, Sample.Boolean(Metric.SwitchOn, T0.AddMinutes(-1), true), T0.AddMinutes(-1));
        var ids = (await db.QueryAsync<(string Name, long Id)>("SELECT name, id FROM devices WHERE property_id = @property", new { property }))
            .ToDictionary(row => row.Name, row => row.Id);
        return f with { Boiler = ids["Boiler"], Cooker = ids["Cooker"], Ac = ids["Bedroom AC"] };
    }

    private sealed record Fixture(Database Db, long Property, string Owner, string Viewer, string Prefix, MutableClock Clock, long Boiler = 0, long Cooker = 0,
        long Ac = 0);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A mocked provider control that keeps each device's state and applies commands to it instead of sending anything.</summary>
    private sealed class FakeControl(string provider, MutableClock clock) : IAutomationDeviceControl
    {
        private readonly Dictionary<long, Device> devices = [];
        public List<string> Sent { get; } = [];
        public List<long> Rules { get; } = [];
        public string Provider => provider;

        public void Add(long id, string name, string power, string? mode = null, decimal? target = null, string? fan = null) =>
            devices[id] = new Device(name, new AutomationDeviceState(power, mode, target, fan), null);

        public void Manual(long id, DateTimeOffset at) => devices[id] = devices[id] with { Manual = at };

        public Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ProviderTargetFacts>>(devices.Select(pair => new ProviderTargetFacts(pair.Key, pair.Value.Name, true, true,
                provider == "daikin"
                    ? [new(AutomationOperations.Power, ["on", "off"]), new(AutomationOperations.Mode, ["cooling", "heating"]),
                        new(AutomationOperations.Target, [], new AutomationRange(16, 30, 0.5m)), new(AutomationOperations.Fan, ["auto", "quiet"], new AutomationRange(1, 5, 1))]
                    : [new AutomationCapability(AutomationOperations.Power, ["on", "off"])],
                pair.Value.State with { ObservedAt = clock.Now.AddMinutes(-1) }, pair.Value.Manual, 15)).ToArray());

        public Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct)
        {
            var device = devices[action.DeviceId];
            Sent.Add($"{device.Name} {action.Operation} {action.Value}");
            Rules.Add(ruleId);
            devices[action.DeviceId] = device with
            {
                State = action.Operation switch
                {
                    AutomationOperations.Power => device.State with { Power = action.Value },
                    AutomationOperations.Mode => device.State with { Mode = action.Value },
                    AutomationOperations.Target => device.State with { Target = AutomationRules.ParseNumber(action.Value) },
                    _ => device.State with { Fan = action.Value },
                },
            };
            return Task.FromResult(new AutomationDispatch(AutomationResult.Confirmed, Guid.NewGuid().ToString("N")));
        }

        public Task<string> CommandStatusAsync(string commandId, CancellationToken ct) => Task.FromResult("confirmed");

        private sealed record Device(string Name, AutomationDeviceState State, DateTimeOffset? Manual);
    }

    private sealed class EpisodeMySqlFactAttribute : FactAttribute
    {
        public EpisodeMySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable homeautomation_automation_test schema.";
        }
    }
}
