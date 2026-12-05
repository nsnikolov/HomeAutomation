using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>
/// The automation engine end to end on a disposable MySQL schema with a mocked relay control: device settings and roles, a condition
/// trigger with a hold period, incident triggers, the emergency stop, simulation by default and live execution with readback and a failure
/// incident. No provider is contacted and no device command leaves the process.
/// </summary>
[Collection("automation-mysql")]
public sealed class AutomationMySqlTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private const string Variable = "HOMEAUTOMATION_AUTOMATION_TEST_MYSQL";

    [AutomationMySqlFact]
    public async Task SimulatesByDefaultHonoursSafeguardsAndRunsLiveOnlyWhenAllowed()
    {
        var f = await FixtureAsync();
        var control = new RelayControl(f.Boiler, f.Clock) { Power = "off" };
        var store = new AutomationStore(f.Db, f.Clock, [control]);
        var engine = new AutomationEngine(f.Db, f.Clock);

        // Device settings: Owner only, enabling needs a confirmation, read-only equipment is refused.
        Assert.Equal(ManagementStatus.Forbidden, (await store.SetDeviceAsync(f.Operator, f.Property, f.Boiler, new(true, Confirmed: true), default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await store.SetDeviceAsync(f.Owner, f.Property, f.Boiler, new(true), default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await store.SetDeviceAsync(f.Owner, f.Property, f.Altherma, new(true, Confirmed: true), default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await store.SetDeviceAsync(f.Owner, f.Property, f.Sensor, new(true, Confirmed: true), default)).Status);
        var boiler = (await store.TargetsAsync(f.Owner, f.Property, default))!.Single(target => target.DeviceId == f.Boiler);
        Assert.False(boiler.AllowAutomation);
        Assert.True(boiler.Eligible);

        // A rule is saved for a device that does not allow automation yet, and its action is skipped.
        var solar = Solar(f, AutomationMode.Simulate);
        Assert.Equal(ManagementStatus.Forbidden, (await store.CreateAsync(f.Viewer, f.Property, solar, default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await store.CreateAsync(f.Owner, f.Property, solar with { Mode = AutomationMode.Live }, default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await store.CreateAsync(f.Owner, f.Property, solar with
            { Actions = [new AutomationAction(f.Altherma, AutomationOperations.Power, "off")] }, default)).Status);
        var solarId = (await store.CreateAsync(f.Operator, f.Property, solar, default)).Id!.Value;
        var overview = (await store.OverviewAsync(f.Viewer, f.Property, default))!;
        Assert.False(overview.CanManage);
        Assert.False(overview.Settings.Live);
        Assert.Contains(overview.Rules.Single().Warnings, warning => warning.Contains("не разрешава автоматизация", StringComparison.Ordinal));

        // Hold period: 800 + 900 W and 95% must hold for 10 minutes.
        await SolarAsync(f, 800, 900, 95, T0.AddSeconds(-30));
        await EvaluateAsync(f, engine, control, T0);
        await SolarAsync(f, 800, 900, 95, T0.AddMinutes(10).AddSeconds(-30));
        await EvaluateAsync(f, engine, control, T0.AddMinutes(10));
        var skipped = Assert.Single((await store.RunsAsync(f.Owner, f.Property, new(), default))!);
        Assert.Equal((AutomationResult.Skipped, AutomationSkip.NotAllowed, AutomationMode.Simulate), (skipped.Result, skipped.Reason, skipped.Mode));
        Assert.Equal(AutomationTriggerKind.Condition, skipped.TriggerKind);
        Assert.NotEmpty(skipped.Trigger!.Evidence!);

        // Allowed: the next firing records what would have run, and the command pipeline is never called.
        Assert.Equal(ManagementStatus.Done, (await store.SetDeviceAsync(f.Owner, f.Property, f.Boiler, new(true, Confirmed: true), default)).Status);
        Assert.Equal(1L, await ScalarAsync(f, "SELECT COUNT(*) FROM management_audit WHERE property_id = @Property AND action = 'deviceAutomationChanged'"));
        await SolarAsync(f, 500, 500, 95, T0.AddMinutes(11));
        await EvaluateAsync(f, engine, control, T0.AddMinutes(11));
        await EvaluateAsync(f, engine, control, T0.AddMinutes(17));
        await SolarAsync(f, 900, 900, 95, T0.AddMinutes(18));
        await EvaluateAsync(f, engine, control, T0.AddMinutes(18));
        await SolarAsync(f, 900, 900, 95, T0.AddMinutes(28));
        await EvaluateAsync(f, engine, control, T0.AddMinutes(28));
        await EvaluateAsync(f, engine, control, T0.AddMinutes(29));
        var wouldRun = Assert.Single((await store.RunsAsync(f.Owner, f.Property, new(Result: AutomationResult.WouldRun), default))!);
        Assert.Equal((f.Boiler, AutomationOperations.Power, "on"), (wouldRun.DeviceId, wouldRun.Operation, wouldRun.Value));
        Assert.Equal(0, control.Calls);

        // Incident trigger: a rule starts after existing incidents and fires once per new opening.
        await IncidentAsync(f);
        var outage = new AutomationRuleInput("Outage", null, true, AutomationMode.Simulate,
            new AutomationTrigger(AutomationTriggerKind.Incident, IncidentFamily: "grid.outage", IncidentEdge: IncidentEdge.Opened),
            [new AutomationAction(f.Boiler, AutomationOperations.Power, "off")], Priority: 50);
        var outageId = (await store.CreateAsync(f.Owner, f.Property, outage, default)).Id!.Value;
        await EvaluateAsync(f, engine, control, T0.AddMinutes(30));
        Assert.Equal(0L, await ScalarAsync(f, $"SELECT COUNT(*) FROM automation_runs WHERE rule_id = {outageId}"));
        await IncidentAsync(f);
        await EvaluateAsync(f, engine, control, T0.AddMinutes(31));
        Assert.Equal("alreadyInState", await TextAsync(f, $"SELECT reason FROM automation_runs WHERE rule_id = {outageId} ORDER BY id DESC LIMIT 1"));
        control.Power = "on";
        await IncidentAsync(f);
        await EvaluateAsync(f, engine, control, T0.AddMinutes(32));
        Assert.Equal("would_run", await TextAsync(f, $"SELECT result FROM automation_runs WHERE rule_id = {outageId} ORDER BY id DESC LIMIT 1"));

        // Emergency stop: anyone who manages stops everything, simulation included; only an Owner resumes, without replaying.
        Assert.Equal(ManagementStatus.Done, (await store.StopAsync(f.Operator, f.Property, default)).Status);
        var before = await ScalarAsync(f, "SELECT COUNT(*) FROM automation_runs WHERE property_id = @Property");
        await IncidentAsync(f);
        await EvaluateAsync(f, engine, control, T0.AddMinutes(33));
        Assert.Equal(before, await ScalarAsync(f, "SELECT COUNT(*) FROM automation_runs WHERE property_id = @Property"));
        Assert.True((await store.OverviewAsync(f.Owner, f.Property, default))!.Settings.Stopped);
        Assert.Equal(ManagementStatus.Forbidden, (await store.ResumeAsync(f.Operator, f.Property, default)).Status);
        Assert.Equal(ManagementStatus.Done, (await store.ResumeAsync(f.Owner, f.Property, default)).Status);
        await EvaluateAsync(f, engine, control, T0.AddMinutes(34));
        Assert.Equal(before, await ScalarAsync(f, "SELECT COUNT(*) FROM automation_runs WHERE property_id = @Property"));

        // Live: needs the confirmed property switch; then the control is called with the rule, and a failure opens an incident.
        Assert.Equal(ManagementStatus.Forbidden, (await store.SetLiveAsync(f.Operator, f.Property, new(true, true), default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await store.SetLiveAsync(f.Owner, f.Property, new(true), default)).Status);
        Assert.Equal(ManagementStatus.Done, (await store.SetLiveAsync(f.Owner, f.Property, new(true, true), default)).Status);
        var revision = (await store.OverviewAsync(f.Owner, f.Property, default))!.Rules.Single(rule => rule.Id == outageId).Revision;
        Assert.Equal(ManagementStatus.Done, (await store.UpdateAsync(f.Owner, f.Property, outageId,
            outage with { Mode = AutomationMode.Live, ExpectedRevision = revision }, default)).Status);
        await EvaluateAsync(f, engine, control, T0.AddMinutes(35));
        control.Next = new AutomationDispatch(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, "relayUnavailable");
        await IncidentAsync(f);
        await EvaluateAsync(f, engine, control, T0.AddMinutes(36));
        Assert.Equal(1, control.Calls);
        Assert.Equal(outageId, control.Rule);
        Assert.Equal("failed", await TextAsync(f, $"SELECT result FROM automation_runs WHERE rule_id = {outageId} ORDER BY id DESC LIMIT 1"));
        var family = $"automation.rule:{outageId}";
        Assert.Equal(1L, await ScalarAsync(f, $"SELECT COUNT(*) FROM alert_incidents WHERE property_id = @Property AND correlation_key = '{family}' AND status = 'active'"));
        Assert.True(await ScalarAsync(f, "SELECT COUNT(*) FROM notifications n JOIN alert_incidents i ON i.id = n.incident_id " +
            $"WHERE i.correlation_key = '{family}' AND n.kind = 'activated'") == 1);
        // The alert evaluator leaves the automation incident alone.
        await new AlertEvaluator(f.Db, f.Clock, new AlertOptions()).EvaluateAsync(f.Property, default);
        Assert.Equal("active", await TextAsync(f, $"SELECT status FROM alert_incidents WHERE correlation_key = '{family}'"));

        // A sent command is confirmed by readback in a later step and resolves the failure incident.
        control.Next = new AutomationDispatch(AutomationResult.Sent, "fixture-command");
        control.Status = "pending";
        await IncidentAsync(f);
        await EvaluateAsync(f, engine, control, T0.AddMinutes(37));
        Assert.Equal("sent", await TextAsync(f, $"SELECT result FROM automation_runs WHERE rule_id = {outageId} ORDER BY id DESC LIMIT 1"));
        control.Status = "confirmed";
        await EvaluateAsync(f, engine, control, T0.AddMinutes(38));
        Assert.Equal("confirmed", await TextAsync(f, $"SELECT result FROM automation_runs WHERE rule_id = {outageId} ORDER BY id DESC LIMIT 1"));
        Assert.Equal("resolved", await TextAsync(f, $"SELECT status FROM alert_incidents WHERE correlation_key = '{family}'"));
        Assert.Equal(2, control.Calls);

        // Filters and the soft delete keep the history.
        var runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: outageId), default))!;
        Assert.All(runs, run => Assert.Equal(outageId, run.RuleId));
        Assert.Contains(runs, run => run.Mode == AutomationMode.Live);
        var current = (await store.OverviewAsync(f.Owner, f.Property, default))!.Rules.Single(rule => rule.Id == solarId);
        Assert.Equal(ManagementStatus.Done, (await store.DeleteAsync(f.Owner, f.Property, solarId, current.Revision, default)).Status);
        Assert.NotEmpty((await store.RunsAsync(f.Owner, f.Property, new(RuleId: solarId), default))!);
    }

    private static AutomationRuleInput Solar(Fixture f, AutomationMode mode) => new("Solar surplus", null, true, mode,
        new AutomationTrigger(AutomationTriggerKind.Condition, new RuleGroup(LogicalOperator.And,
        [
            new RuleNode(new RuleCondition("c1",
            [
                new SignalRef(SignalKind.Measurement, DeviceId: f.InverterA, EndpointKey: "pv", Metric: Metric.PvPower),
                new SignalRef(SignalKind.Measurement, DeviceId: f.InverterB, EndpointKey: "pv", Metric: Metric.PvPower),
            ], SignalAggregation.Sum, ConditionOperator.GreaterThan, 1500, Unit: "W", RecoveryNumber: 1200, FreshnessSeconds: 900)),
            new RuleNode(new RuleCondition("c2", [new SignalRef(SignalKind.Measurement, DeviceId: f.Battery, EndpointKey: "battery", Metric: Metric.BatterySoc)],
                SignalAggregation.Single, ConditionOperator.GreaterThan, 90, Unit: "%", RecoveryNumber: 85, FreshnessSeconds: 900)),
        ]), HoldSeconds: 600, RecoverySeconds: 300),
        [new AutomationAction(f.Boiler, AutomationOperations.Power, "on")], CooldownMinutes: 0, MaxRunsPerHour: 4, Priority: 10);

    private static async Task EvaluateAsync(Fixture f, AutomationEngine engine, RelayControl control, DateTimeOffset at)
    {
        f.Clock.Now = at;
        await engine.EvaluateAsync(f.Property, [control], default);
    }

    private static async Task SolarAsync(Fixture f, double a, double b, double soc, DateTimeOffset at)
    {
        await WriteAsync(f, "growatt", "inverter-a", "Inverter A", DeviceKind.Inverter, "pv", Capability.SolarProduction, Sample.Numeric(Metric.PvPower, at, a), at);
        await WriteAsync(f, "growatt", "inverter-b", "Inverter B", DeviceKind.Inverter, "pv", Capability.SolarProduction, Sample.Numeric(Metric.PvPower, at, b), at);
        await WriteAsync(f, "growatt", "battery", "Battery", DeviceKind.Battery, "battery", Capability.BatteryLevel, Sample.Numeric(Metric.BatterySoc, at, soc), at);
    }

    private static async Task IncidentAsync(Fixture f)
    {
        await using var db = await f.Db.OpenAsync(default);
        var now = f.Clock.Now.UtcDateTime;
        await db.ExecuteAsync("UPDATE alert_incidents SET status = 'resolved', resolved_at_utc = @now WHERE property_id = @Property AND correlation_key = 'grid.outage'",
            new { now, f.Property });
        var incident = await db.ExecuteScalarAsync<long>("""
            INSERT INTO alert_incidents (property_id, correlation_key, title, status, severity, original_severity, max_severity, started_at_utc, last_changed_at_utc)
            VALUES (@Property, 'grid.outage', 'Grid power unavailable', 'active', 'warning', 'warning', 'warning', @now, @now); SELECT LAST_INSERT_ID();
            """, new { f.Property, now });
        await db.ExecuteAsync("INSERT INTO alert_incident_events (incident_id, property_id, occurred_at_utc, kind) VALUES (@incident, @Property, @now, 'opened')",
            new { incident, f.Property, now });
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
            """, new { key = Guid.NewGuid().ToString("N"), name = "Automation House " + prefix });
        var users = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
        foreach (var user in users)
            await db.ExecuteAsync("""
                INSERT INTO identity_users (id, email, normalized_email, password_hash, security_stamp, concurrency_stamp)
                VALUES (@user, CONCAT(@user, '@example.test'), UPPER(CONCAT(@user, '@example.test')), 'x', 'x', 'x')
                """, new { user });
        await db.ExecuteAsync("""
            INSERT INTO property_memberships (property_id, user_id, role_code) VALUES (@property, @owner, 'Owner'), (@property, @operator, 'Operator'),
                (@property, @viewer, 'Viewer')
            """, new { property, owner = users[0], @operator = users[1], viewer = users[2] });
        var f = new Fixture(database, property, users[0], users[1], users[2], prefix, new MutableClock(T0.AddMinutes(-1)));
        await SolarAsync(f, 0, 0, 50, T0.AddMinutes(-1));
        await WriteAsync(f, "ewelink", "boiler", "Boiler", DeviceKind.SmartSwitch, "relay", Capability.Switch, Sample.Boolean(Metric.SwitchOn, T0.AddMinutes(-1), false),
            T0.AddMinutes(-1));
        await WriteAsync(f, "daikin", "altherma", "Altherma", DeviceKind.HeatPump, "climate", Capability.WaterTemperature,
            Sample.Numeric(Metric.LeavingWaterTemperature, T0.AddMinutes(-1), 35), T0.AddMinutes(-1));
        await WriteAsync(f, "tuya", "sensor", "Room sensor", DeviceKind.Sensor, "main", Capability.TemperatureMeasurement,
            Sample.Numeric(Metric.Temperature, T0.AddMinutes(-1), 21), T0.AddMinutes(-1));
        var ids = (await db.QueryAsync<(string Name, long Id)>("SELECT name, id FROM devices WHERE property_id = @property", new { property }))
            .ToDictionary(row => row.Name, row => row.Id);
        return f with
        {
            InverterA = ids["Inverter A"], InverterB = ids["Inverter B"], Battery = ids["Battery"], Boiler = ids["Boiler"], Altherma = ids["Altherma"],
            Sensor = ids["Room sensor"],
        };
    }

    private sealed record Fixture(Database Db, long Property, string Owner, string Operator, string Viewer, string Prefix, MutableClock Clock,
        long InverterA = 0, long InverterB = 0, long Battery = 0, long Boiler = 0, long Altherma = 0, long Sensor = 0);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A mocked eWeLink relay control: it reports one controllable relay and records calls instead of sending anything.</summary>
    private sealed class RelayControl(long device, MutableClock clock) : IAutomationDeviceControl
    {
        public string Power { get; set; } = "off";
        public int Calls { get; private set; }
        public long Rule { get; private set; }
        public AutomationDispatch Next { get; set; } = new(AutomationResult.Confirmed, "fixture-confirmed");
        public string Status { get; set; } = "pending";
        public string Provider => "ewelink";

        public Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ProviderTargetFacts>>([new ProviderTargetFacts(device, "fixture-relay", true, true,
                [new AutomationCapability(AutomationOperations.Power, ["on", "off"])], new AutomationDeviceState(Power, ObservedAt: clock.Now.AddMinutes(-1)),
                null, 15)]);

        public Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct)
        {
            Calls++;
            Rule = ruleId;
            return Task.FromResult(Next);
        }

        public Task<string> CommandStatusAsync(string commandId, CancellationToken ct) => Task.FromResult(Status);
    }

    private sealed class AutomationMySqlFactAttribute : FactAttribute
    {
        public AutomationMySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable homeautomation_automation_test schema.";
        }
    }
}
