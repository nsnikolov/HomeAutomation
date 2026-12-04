using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>
/// “Излишък от солар → бойлер” end to end on a disposable MySQL schema with a mocked relay control: start conditions with fresh data, the effect
/// check failing on grid import (SUB) and passing with a modest battery discharge (SBU), the back-off, the minimum on time, the cooldown, the grid
/// outage episode taking the boiler over, the time window and the simulation. No provider is contacted and no device command leaves the process.
/// </summary>
[Collection("automation-mysql")]
public sealed class AutomationSurplusMySqlTests
{
    // 11:00 in Sofia (UTC+2 in December), inside the 10:00–16:00 window.
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private const string Variable = "HOMEAUTOMATION_AUTOMATION_TEST_MYSQL";

    [SurplusMySqlFact]
    public async Task TheEffectCheckEndsAGridImportEpisodeBacksOffAndKeepsAQuietOneForItsMinimumTime()
    {
        var f = await FixtureAsync();
        var relays = new FakeRelays(f.Clock);
        relays.Add(f.Boiler, "boiler", "off");
        IReadOnlyList<IAutomationDeviceControl> controls = [relays];
        var store = new AutomationStore(f.Db, f.Clock, controls);
        await store.SetDeviceAsync(f.Owner, f.Property, f.Boiler, new(true, Confirmed: true), default);
        await store.SetLiveAsync(f.Owner, f.Property, new(true, true), default);
        var draft = (await store.TemplatesAsync(f.Owner, f.Property, default))!.Single(item => item.TemplateCode == AutomationTemplates.SolarSurplusEpisodeCode);
        Assert.Equal(("Излишък от солар → бойлер", false, AutomationMode.Simulate, 30, 10), (draft.Name, draft.Enabled, draft.Mode, draft.CooldownMinutes, draft.Priority));
        var action = Assert.Single(draft.Actions);
        Assert.Equal((f.Boiler, "power", "on", RestoreMode.RestorePrevious, 180), (action.DeviceId, action.Operation, action.Value, action.Restore, action.Check!.DelaySeconds));
        Assert.Equal((20, 60, "template:grid-outage-episode"), (draft.Options!.MinActiveMinutes, draft.Options.EffectBackoffMinutes, draft.Options.YieldTo!.Single()));
        var rule = (await store.CreateAsync(f.Owner, f.Property, draft with { Enabled = true, Mode = AutomationMode.Live }, default)).Id!.Value;
        var engine = new AutomationEngine(f.Db, f.Clock);

        // Surplus for 10 minutes on fresh data: the boiler switches on.
        await StepAsync(f, engine, controls, relays, T0, soc: 97, input: 20, battery: 100);
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(5), soc: 97, input: 20, battery: 100);
        Assert.Empty(relays.Sent);
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(10), soc: 97, input: 20, battery: 100);
        Assert.Equal(["boiler power on"], relays.Sent);
        var episode = (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))!.Single();
        Assert.Equal(("pending", 2400d), (episode.EffectStatus, episode.LoadWatts));

        // SUB: the grid covers the boiler. Three minutes later AC input rose by more than half its power: the episode ends at once.
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(12), soc: 97, input: 1300, battery: 100);
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(13), soc: 97, input: 1300, battery: 100);
        Assert.Equal(["boiler power on", "boiler power off"], relays.Sent);
        episode = (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))!.Single();
        Assert.Equal(("closed", "effectFailed", "failed"), (episode.Status, episode.CloseReason, episode.EffectStatus));
        Assert.Contains("Внос от мрежата", episode.EffectDetail);
        var runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: rule, Limit: 50), default))!;
        Assert.Contains(runs, run => run is { Phase: "check", Reason: AutomationSkip.EffectCheckFailed });
        Assert.Equal(1L, await ScalarAsync(f, "SELECT COUNT(*) FROM notifications n JOIN alert_incidents i ON i.id = n.incident_id " +
            $"WHERE i.correlation_key = 'automation.episode:{rule}' AND n.title LIKE '%няма ефект%'"));

        // Surplus again, but the rule waits 60 minutes after the failed check: the start is recorded as held back.
        for (var minute = 14; minute <= 70; minute += 8)
            await StepAsync(f, engine, controls, relays, T0.AddMinutes(minute), soc: 97, input: 20, battery: 150);
        Assert.Equal(2, relays.Sent.Count);
        runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: rule, Limit: 50), default))!;
        Assert.Contains(runs, run => run is { Phase: "start", Result: AutomationResult.Skipped, Reason: AutomationSkip.Backoff });

        // After the back-off the condition still holds: a new episode opens. SBU: the battery covers a little, well under half the boiler.
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(74), soc: 97, input: 20, battery: 150);
        Assert.Equal(["boiler power on", "boiler power off", "boiler power on"], relays.Sent);
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(76), soc: 97, input: 20, battery: -150);
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(77), soc: 96, input: 20, battery: -150);
        episode = (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))![0];
        Assert.Equal(("active", "passed"), (episode.Status, episode.EffectStatus));
        Assert.Contains("Разреждане на батерията: +300 W", episode.EffectDetail);

        // Battery below 90% for 5 minutes ends the episode, but only after its 20 minutes.
        for (var minute = 80; minute <= 90; minute += 5)
            await StepAsync(f, engine, controls, relays, T0.AddMinutes(minute), soc: 88, input: 20, battery: -150);
        Assert.Equal(3, relays.Sent.Count);
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(95), soc: 88, input: 20, battery: -150);
        Assert.Equal(["boiler power on", "boiler power off", "boiler power on", "boiler power off"], relays.Sent);
        Assert.Equal("closed", (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))![0].Status);

        // Surplus once more: 30 minutes between episodes.
        for (var minute = 96; minute <= 120; minute += 6)
            await StepAsync(f, engine, controls, relays, T0.AddMinutes(minute), soc: 97, input: 20, battery: 150);
        Assert.Equal(4, relays.Sent.Count);
        runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: rule, Limit: 100), default))!;
        Assert.Contains(runs, run => run is { Phase: "start", Reason: AutomationSkip.Cooldown });
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(126), soc: 97, input: 20, battery: 150);
        Assert.Equal(5, relays.Sent.Count);

        // Statistics: two finished episodes on (3 + 21 minutes) and the one just started, at 2400 W.
        var stats = (await store.StatsAsync(f.Viewer, f.Property, default))!.Single(item => item.RuleId == rule);
        Assert.Equal(3, stats.Today.Episodes);
        Assert.Equal(0.4, stats.Today.Hours, 3);
        Assert.Equal(0.96, stats.Today.EstimatedKwh!.Value, 3);
        Assert.Equal(stats.Today.Hours, stats.Week.Hours, 3);
        Assert.All(relays.Rules, sent => Assert.Equal(rule, sent));
    }

    [SurplusMySqlFact]
    public async Task AGridOutageEpisodeTakesTheBoilerOverAndAManualBoilerIsLeftAlone()
    {
        var f = await FixtureAsync();
        var relays = new FakeRelays(f.Clock);
        relays.Add(f.Boiler, "boiler", "on");
        IReadOnlyList<IAutomationDeviceControl> controls = [relays];
        var store = new AutomationStore(f.Db, f.Clock, controls);
        await store.SetDeviceAsync(f.Owner, f.Property, f.Boiler, new(true, Confirmed: true), default);
        await store.SetLiveAsync(f.Owner, f.Property, new(true, true), default);
        await store.SetManualHoldAsync(f.Owner, f.Property, new(0), default);
        var templates = (await store.TemplatesAsync(f.Owner, f.Property, default))!;
        var grid = (await store.CreateAsync(f.Owner, f.Property, templates.Single(item => item.TemplateCode == AutomationTemplates.GridOutageEpisodeCode)
            with { Enabled = true, Mode = AutomationMode.Live }, default)).Id!.Value;
        var surplus = (await store.CreateAsync(f.Owner, f.Property, templates.Single(item => item.TemplateCode == AutomationTemplates.SolarSurplusEpisodeCode)
            with { Enabled = true, Mode = AutomationMode.Live }, default)).Id!.Value;
        var engine = new AutomationEngine(f.Db, f.Clock);

        // The boiler is on by hand: the surplus rule never starts.
        for (var minute = 0; minute <= 12; minute += 4)
            await StepAsync(f, engine, controls, relays, T0.AddMinutes(minute), soc: 97, input: 20, battery: 100);
        Assert.Empty(relays.Sent);
        Assert.Equal(0L, await ScalarAsync(f, $"SELECT COUNT(*) FROM automation_episodes WHERE rule_id = {surplus}"));

        // Switched off by hand (no manual hold in this property); after 10 minutes of surplus the boiler goes on.
        relays.Set(f.Boiler, "off", T0.AddMinutes(13));
        for (var minute = 14; minute <= 26; minute += 4)
            await StepAsync(f, engine, controls, relays, T0.AddMinutes(minute), soc: 97, input: 20, battery: 100);
        Assert.Equal(["boiler power on"], relays.Sent);

        // The grid drops on both inverters for 2 minutes: the outage episode switches the boiler off and takes it over from the surplus episode,
        // even though the surplus episode has not run its 20 minutes.
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(28), soc: 97, input: 0, battery: -900, volts: 0);
        await StepAsync(f, engine, controls, relays, T0.AddMinutes(30.5), soc: 97, input: 0, battery: -900, volts: 0);
        Assert.Equal(["boiler power on", "boiler power off"], relays.Sent);
        var surplusEpisode = (await store.EpisodesAsync(f.Owner, f.Property, surplus, 5, default))!.Single();
        Assert.Equal(("closed", "yielded"), (surplusEpisode.Status, surplusEpisode.CloseReason));
        Assert.Equal(("kept", AutomationSkip.TakenOver), (surplusEpisode.Entries.Single().Status, surplusEpisode.Entries.Single().Reason));
        var gridEpisode = (await store.EpisodesAsync(f.Owner, f.Property, grid, 5, default))!.Single();
        // The outage remembers the boiler as it was before the surplus episode: off.
        Assert.Equal(("active", "off", "off"), (gridEpisode.Status, gridEpisode.Entries.Single().Before, gridEpisode.Entries.Single().Applied));

        // Surplus cannot start while the outage episode is open.
        for (var minute = 32; minute <= 48; minute += 4)
            await StepAsync(f, engine, controls, relays, T0.AddMinutes(minute), soc: 96, input: 0, battery: 100, volts: 0);
        Assert.Single(await IdsAsync(f, $"SELECT id FROM automation_episodes WHERE rule_id = {surplus}"));
        Assert.Equal(2, relays.Sent.Count);
    }

    [SurplusMySqlFact]
    public async Task OutsideTheWindowNothingStartsAndASimulationSendsNoCommand()
    {
        var f = await FixtureAsync();
        var relays = new FakeRelays(f.Clock);
        relays.Add(f.Boiler, "boiler", "off");
        IReadOnlyList<IAutomationDeviceControl> controls = [relays];
        var store = new AutomationStore(f.Db, f.Clock, controls);
        await store.SetDeviceAsync(f.Owner, f.Property, f.Boiler, new(true, Confirmed: true), default);
        // Coordinates of Sofia: the window runs from an hour after sunrise to an hour before sunset.
        Assert.Equal(ManagementStatus.Done, (await store.SetLocationAsync(f.Owner, f.Property, new(42.69751, 23.32415), default)).Status);
        Assert.Equal(ManagementStatus.Forbidden, (await store.SetLocationAsync(f.Viewer, f.Property, new(1, 1), default)).Status);
        var draft = (await store.TemplatesAsync(f.Owner, f.Property, default))!.Single(item => item.TemplateCode == AutomationTemplates.SolarSurplusEpisodeCode);
        var rule = (await store.CreateAsync(f.Owner, f.Property, draft with { Enabled = true }, default)).Id!.Value;
        var engine = new AutomationEngine(f.Db, f.Clock);

        // 16:30 local, after sunset − 1 h: the start is recorded as outside the window.
        var evening = new DateTimeOffset(2026, 12, 7, 14, 30, 0, TimeSpan.Zero);
        for (var minute = 0; minute <= 12; minute += 4)
            await StepAsync(f, engine, controls, relays, evening.AddMinutes(minute), soc: 97, input: 20, battery: 100);
        var runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: rule, Limit: 50), default))!;
        Assert.Contains(runs, run => run is { Reason: AutomationSkip.OutsideWindow } && run.ReasonDetail!.StartsWith("Прозорец по слънцето", StringComparison.Ordinal));
        Assert.Equal(0L, await ScalarAsync(f, $"SELECT COUNT(*) FROM automation_episodes WHERE rule_id = {rule}"));

        // Next morning inside the window, simulated: the boiler would switch on, the effect check runs on the real readings, nothing is sent.
        var morning = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
        for (var minute = 0; minute <= 15; minute += 5)
            await StepAsync(f, engine, controls, relays, morning.AddMinutes(minute), soc: 97, input: 20, battery: 100);
        Assert.Empty(relays.Sent);
        var episode = (await store.EpisodesAsync(f.Owner, f.Property, rule, 5, default))!.Single();
        Assert.Equal((AutomationMode.Simulate, "passed"), (episode.Mode, episode.EffectStatus));
        runs = (await store.RunsAsync(f.Owner, f.Property, new(RuleId: rule, Limit: 50), default))!;
        Assert.Contains(runs, run => run is { Phase: "start", Result: AutomationResult.WouldRun });
        Assert.DoesNotContain(runs, run => run.Result is AutomationResult.Sent or AutomationResult.Confirmed);
    }

    /// <summary>One poll: Growatt and the boiler relay report fresh readings, then the engine evaluates.</summary>
    private static async Task StepAsync(Fixture f, AutomationEngine engine, IReadOnlyList<IAutomationDeviceControl> controls, FakeRelays relays,
        DateTimeOffset at, double soc, double input, double battery, double volts = 230)
    {
        f.Clock.Now = at;
        foreach (var (external, name) in new[] { ("inverter-a", "Inverter A"), ("inverter-b", "Inverter B") })
            await WriteAsync(f, "growatt", external, name, DeviceKind.Inverter, "main",
                [Sample.Numeric(Metric.GridVoltage, at, volts), Sample.Numeric(Metric.AcInputPower, at, input / 2),
                    Sample.Numeric(Metric.BatteryPower, at, battery / 2)], at);
        await WriteAsync(f, "growatt", "battery", "Battery", DeviceKind.Battery, "main", [Sample.Numeric(Metric.BatterySoc, at, soc)], at);
        await WriteAsync(f, "ewelink", "boiler", "Boiler", DeviceKind.SmartSwitch, "main", [Sample.Boolean(Metric.SwitchOn, at, relays.Power(f.Boiler) == "on")], at);
        await engine.EvaluateAsync(f.Property, controls, default);
    }

    private static async Task WriteAsync(Fixture f, string provider, string external, string name, DeviceKind kind, string endpoint, Sample[] samples,
        DateTimeOffset at)
    {
        var id = $"{f.Prefix}-{external}";
        var capabilities = samples.Select(sample => sample.Metric switch
        {
            Metric.GridVoltage => Capability.VoltageMeasurement,
            Metric.BatterySoc => Capability.BatteryLevel,
            Metric.BatteryPower => Capability.BatteryPower,
            Metric.SwitchOn => Capability.Switch,
            _ => Capability.PowerMeasurement,
        }).Distinct().ToArray();
        var device = new DiscoveredDevice(id, name, kind, "", "Fixture", "Model", [new DeviceEndpoint(endpoint, endpoint, capabilities)]);
        var batch = new ObservationBatch(at, [new DeviceObservation(id, Connectivity.Online, null, [new EndpointObservation(endpoint, samples)], at)], []);
        await new TelemetryWriter(f.Db, f.Clock).StoreCloudDeviceAsync(provider, f.Property, null, device, batch, default);
    }

    private static async Task<long> ScalarAsync(Fixture f, string sql)
    {
        await using var db = await f.Db.OpenAsync(default);
        return await db.ExecuteScalarAsync<long>(sql, new { f.Property });
    }

    private static async Task<long[]> IdsAsync(Fixture f, string sql)
    {
        await using var db = await f.Db.OpenAsync(default);
        return (await db.QueryAsync<long>(sql)).ToArray();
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
            """, new { key = Guid.NewGuid().ToString("N"), name = "Surplus House " + prefix });
        var users = Enumerable.Range(0, 2).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
        foreach (var user in users)
            await db.ExecuteAsync("""
                INSERT INTO identity_users (id, email, normalized_email, password_hash, security_stamp, concurrency_stamp)
                VALUES (@user, CONCAT(@user, '@example.test'), UPPER(CONCAT(@user, '@example.test')), 'x', 'x', 'x')
                """, new { user });
        await db.ExecuteAsync("INSERT INTO property_memberships (property_id, user_id, role_code) VALUES (@property, @owner, 'Owner'), (@property, @viewer, 'Viewer')",
            new { property, owner = users[0], viewer = users[1] });
        var start = T0.AddDays(-1);
        var f = new Fixture(database, property, users[0], users[1], prefix, new MutableClock(start));
        // The boiler drew 2400 W the last time it was on; the effect check uses it as the boiler's power.
        await WriteAsync(f, "ewelink", "boiler", "Boiler", DeviceKind.SmartSwitch, "main",
            [Sample.Boolean(Metric.SwitchOn, start, true), Sample.Numeric(Metric.ActivePower, start, 2400)], start);
        await WriteAsync(f, "growatt", "battery", "Battery", DeviceKind.Battery, "main", [Sample.Numeric(Metric.BatterySoc, start, 80)], start);
        foreach (var (external, name) in new[] { ("inverter-a", "Inverter A"), ("inverter-b", "Inverter B") })
            await WriteAsync(f, "growatt", external, name, DeviceKind.Inverter, "main",
                [Sample.Numeric(Metric.GridVoltage, start, 230), Sample.Numeric(Metric.AcInputPower, start, 0), Sample.Numeric(Metric.BatteryPower, start, 0)], start);
        var boiler = await db.ExecuteScalarAsync<long>("SELECT id FROM devices WHERE property_id = @property AND name = 'Boiler'", new { property });
        return f with { Boiler = boiler };
    }

    private sealed record Fixture(Database Db, long Property, string Owner, string Viewer, string Prefix, MutableClock Clock, long Boiler = 0);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A mocked eWeLink control that keeps each relay's state and applies commands to it instead of sending anything.</summary>
    private sealed class FakeRelays(MutableClock clock) : IAutomationDeviceControl
    {
        private readonly Dictionary<long, (string Name, string Power, DateTimeOffset? Manual)> devices = [];
        public List<string> Sent { get; } = [];
        public List<long> Rules { get; } = [];
        public string Provider => "ewelink";

        public void Add(long id, string name, string power) => devices[id] = (name, power, null);
        public void Set(long id, string power, DateTimeOffset manual) => devices[id] = (devices[id].Name, power, manual);
        public string Power(long id) => devices[id].Power;

        public Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ProviderTargetFacts>>(devices.Select(pair => new ProviderTargetFacts(pair.Key, pair.Value.Name, true, true,
                [new AutomationCapability(AutomationOperations.Power, ["on", "off"])],
                new AutomationDeviceState(pair.Value.Power, ObservedAt: clock.Now.AddMinutes(-1)), pair.Value.Manual, 15)).ToArray());

        public Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct)
        {
            var device = devices[action.DeviceId];
            Sent.Add($"{device.Name} {action.Operation} {action.Value}");
            Rules.Add(ruleId);
            devices[action.DeviceId] = device with { Power = action.Value };
            return Task.FromResult(new AutomationDispatch(AutomationResult.Confirmed, Guid.NewGuid().ToString("N")));
        }

        public Task<string> CommandStatusAsync(string commandId, CancellationToken ct) => Task.FromResult("confirmed");
    }

    private sealed class SurplusMySqlFactAttribute : FactAttribute
    {
        public SurplusMySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable homeautomation_automation_test schema.";
        }
    }
}
