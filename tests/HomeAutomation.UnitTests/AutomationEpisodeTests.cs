using HomeAutomation.Application;
using HomeAutomation.Domain;

namespace HomeAutomation.UnitTests;

/// <summary>Episode restores without a database: snapshot values, restore modes, manual changes, pacing, retries, simulation and relative targets.</summary>
public sealed class AutomationEpisodeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 20, 0, 0, TimeSpan.Zero);

    private static AutomationTarget Climate(long id = 20, string power = "off", string mode = "cooling", decimal target = 20, string fan = "quiet",
        bool online = true, DateTimeOffset? manual = null) =>
        new(id, "Bedroom AC", "daikin", nameof(DeviceKind.AirConditioner), "dk", true, null, true, 0, 0, online, true,
        [
            new AutomationCapability(AutomationOperations.Power, ["on", "off"]), new AutomationCapability(AutomationOperations.Mode, ["cooling", "heating"]),
            new AutomationCapability(AutomationOperations.Target, [], new AutomationRange(16, 30, 0.5m)),
            new AutomationCapability(AutomationOperations.Fan, ["auto", "quiet"], new AutomationRange(1, 5, 1)),
        ], new AutomationDeviceState(power, mode, target, fan, T0.AddMinutes(-1)), manual, 35);

    private static AutomationTarget Relay(long id, string name, string power = "off", DateTimeOffset? manual = null, bool online = true) =>
        new(id, name, "ewelink", nameof(DeviceKind.SmartSwitch), $"pub{id}", true, null, true, 0, 0, online, true,
            [new AutomationCapability(AutomationOperations.Power, ["on", "off"])], new AutomationDeviceState(power, ObservedAt: T0.AddMinutes(-1)), manual, 15);

    private static SnapshotEntry Entry(long id, long device, string name, string operation, string? before, string applied, int sequence,
        RestoreMode restore = RestoreMode.RestorePrevious, string? value = null) =>
        new(id, device, name, operation, 0, sequence, before, applied, T0.AddMinutes(-30), restore, value, SnapshotStatus.Applied, 0);

    private static RestoreContext Context(AutomationMode mode, IReadOnlyList<SnapshotEntry> entries, params AutomationTarget[] targets) =>
        new(1, 9, T0, mode, 45, null, entries, targets.ToDictionary(target => target.DeviceId));

    [Fact]
    public async Task RestorePreviousReturnsPowerModeTargetAndFanExactlyAsSnapshotted()
    {
        var control = new Control();
        // The episode switched the unit off, to heating, to 18 °C and the quiet fan; before it was on, cooling, 22 °C, fixed speed 3.
        var entries = new[]
        {
            Entry(1, 20, "Bedroom AC", AutomationOperations.Fan, "3", "quiet", 1), Entry(2, 20, "Bedroom AC", AutomationOperations.Target, "22", "18", 2),
            Entry(3, 20, "Bedroom AC", AutomationOperations.Mode, "cooling", "heating", 3), Entry(4, 20, "Bedroom AC", AutomationOperations.Power, "on", "off", 4),
        };
        var result = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, Climate(mode: "heating", target: 18)), _ => control, default);
        Assert.Equal(["power:on", "mode:cooling", "target:22", "fan:3"], control.Sent);
        Assert.All(result.Updates, update => Assert.Equal(SnapshotStatus.Restored, update.Status));
        Assert.Equal(["on", "cooling", "22", "3"], result.Updates.OrderByDescending(update => update.Id).Select(update => update.RestoredValue));
        Assert.True(result.Done);
        Assert.All(result.Runs, run => Assert.Equal((AutomationResult.Confirmed, 9L), (run.Result, control.Rule)));
    }

    [Fact]
    public async Task NoneKeepsTheChangeAndSetSpecificSetsTheGivenValue()
    {
        var control = new Control();
        var entries = new[]
        {
            Entry(1, 7, "Boiler", AutomationOperations.Power, "on", "off", 1),
            Entry(2, 8, "Cooker", AutomationOperations.Power, "on", "off", 2, RestoreMode.None),
            Entry(3, 20, "Bedroom AC", AutomationOperations.Target, "24", "18", 3, RestoreMode.SetSpecific, "20"),
        };
        var targets = new[] { Relay(7, "Boiler"), Relay(8, "Cooker"), Climate(power: "on", target: 18) };
        var first = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, targets), _ => control, default);
        Assert.Equal(["target:20"], control.Sent);
        Assert.Equal(SnapshotStatus.Kept, first.Updates.Single(update => update.Id == 2).Status);
        Assert.Equal(AutomationSkip.RestoreNone, first.Updates.Single(update => update.Id == 2).Reason);
        Assert.False(first.Done);
        Assert.Equal(T0.AddSeconds(45), first.NextAt);

        var after = Apply(entries, first);
        // Before the pause has passed nothing happens; after it the next device is restored.
        var early = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, after, targets) with { Now = T0.AddSeconds(30), NextAt = first.NextAt },
            _ => control, default);
        Assert.Empty(early.Runs);
        var second = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, after, targets) with { Now = T0.AddSeconds(46), NextAt = first.NextAt },
            _ => control, default);
        Assert.Equal(["target:20", "power:on"], control.Sent);
        Assert.True(second.Done);
        Assert.DoesNotContain(control.Devices, device => device == 8);
    }

    [Fact]
    public async Task AManualChangeDuringTheEpisodeIsNotRestored()
    {
        var control = new Control();
        var entries = new[] { Entry(1, 7, "Boiler", AutomationOperations.Power, "on", "off", 1) };
        var result = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, Relay(7, "Boiler", manual: T0.AddMinutes(-10))), _ => control,
            default);
        Assert.Empty(control.Sent);
        var update = Assert.Single(result.Updates);
        Assert.Equal((SnapshotStatus.NotRestored, AutomationSkip.ManualChange), (update.Status, update.Reason));
        Assert.Equal(AutomationSkip.ManualChange, Assert.Single(result.Runs).Reason);
        Assert.True(result.Done);
        // A manual command before the episode changed the device does not count.
        var earlier = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, Relay(7, "Boiler", manual: T0.AddMinutes(-40))), _ => control,
            default);
        Assert.Equal(SnapshotStatus.Restored, Assert.Single(earlier.Updates).Status);
    }

    [Fact]
    public async Task AnOfflineDeviceIsRetriedThreeTimesThenReported()
    {
        var control = new Control();
        var entries = (IReadOnlyList<SnapshotEntry>)[Entry(1, 7, "Boiler", AutomationOperations.Power, "on", "off", 1)];
        var now = T0;
        DateTimeOffset? next = null;
        RestoreStepResult result = null!;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            result = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, Relay(7, "Boiler", online: false)) with { Now = now, NextAt = next },
                _ => control, default);
            entries = Apply(entries, result);
            if (attempt < 3)
            {
                Assert.Equal((SnapshotStatus.Retry, attempt), (entries[0].Status, entries[0].Attempts));
                Assert.Empty(result.Problems);
                Assert.False(result.Done);
                Assert.Equal(now + AutomationLimits.RestoreRetry, entries[0].NextAttemptAt);
                now = entries[0].NextAttemptAt!.Value;
                next = result.NextAt;
            }
        }
        Assert.Equal(SnapshotStatus.Failed, entries[0].Status);
        Assert.Equal(["Boiler"], result.Problems);
        Assert.True(result.Done);
        Assert.Empty(control.Sent);
    }

    [Fact]
    public async Task AFailedCommandIsRetriedAndACommandAwaitingReadbackHoldsTheQueue()
    {
        var control = new Control { Next = new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, "relayUnavailable") };
        var entries = (IReadOnlyList<SnapshotEntry>)
            [Entry(1, 7, "Boiler", AutomationOperations.Power, "on", "off", 1), Entry(2, 8, "Heater", AutomationOperations.Power, "on", "off", 2)];
        var targets = new[] { Relay(7, "Boiler"), Relay(8, "Heater") };
        var first = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, targets), _ => control, default);
        entries = Apply(entries, first);
        Assert.Equal(SnapshotStatus.Retry, entries.Single(entry => entry.Id == 2).Status);
        control.Next = new(AutomationResult.Sent, "audit-7");
        var second = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, targets) with { Now = T0.AddSeconds(50), NextAt = first.NextAt },
            _ => control, default);
        entries = Apply(entries, second);
        Assert.Equal(SnapshotStatus.Restoring, entries.Single(entry => entry.Id == 1).Status);
        // While Boiler awaits readback the retry of Heater waits, even when it is due.
        control.Status = "pending";
        var waiting = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, targets) with { Now = T0.AddMinutes(3), NextAt = second.NextAt },
            _ => control, default);
        Assert.Empty(waiting.Updates);
        control.Status = "confirmed";
        var confirmed = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, targets) with { Now = T0.AddMinutes(4), NextAt = second.NextAt },
            _ => control, default);
        entries = Apply(entries, confirmed);
        Assert.Equal(SnapshotStatus.Restored, entries.Single(entry => entry.Id == 1).Status);
        Assert.Equal(SnapshotStatus.Restoring, entries.Single(entry => entry.Id == 2).Status);
    }

    [Fact]
    public async Task SimulationRecordsWouldRestoreAndSendsNothing()
    {
        var control = new Control();
        var entries = new[]
        {
            Entry(1, 7, "Boiler", AutomationOperations.Power, "on", "off", 1), Entry(2, 8, "Cooker", AutomationOperations.Power, "on", "off", 2, RestoreMode.None),
        };
        var result = await AutomationRestorer.StepAsync(Context(AutomationMode.Simulate, entries, Relay(7, "Boiler", power: "on"), Relay(8, "Cooker", power: "on")),
            _ => control, default);
        Assert.Empty(control.Sent);
        Assert.Equal(AutomationResult.WouldRestore, Assert.Single(result.Runs).Result);
        Assert.Equal([SnapshotStatus.WouldRestore, SnapshotStatus.Kept], result.Updates.OrderBy(update => update.Id).Select(update => update.Status));
        Assert.True(result.Done);
    }

    [Fact]
    public async Task ReadOnlyAndNotAllowedDevicesAreNeverRestoredOrTargeted()
    {
        var control = new Control();
        var altherma = Climate(30) with { Name = "Altherma", Kind = nameof(DeviceKind.HeatPump) };
        var cooker = Relay(8, "Cooker") with { AllowAutomation = false };
        var entries = new[]
        {
            Entry(1, 30, "Altherma", AutomationOperations.Power, "on", "off", 1), Entry(2, 8, "Cooker", AutomationOperations.Power, "on", "off", 2),
        };
        var first = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, entries, altherma, cooker), _ => control, default);
        var second = await AutomationRestorer.StepAsync(Context(AutomationMode.Live, Apply(entries, first), altherma, cooker) with
            { Now = T0.AddMinutes(1), NextAt = first.NextAt }, _ => control, default);
        Assert.Empty(control.Sent);
        Assert.Equal(AutomationSkip.NotAllowed, first.Updates.Single().Reason);
        Assert.Equal(AutomationSkip.UnsupportedTarget, second.Updates.Single().Reason);

        var fire = new AutomationFire(1, 1, "Outage", 0, AutomationMode.Live, AutomationTriggerKind.Condition, new("Conditions held"), true,
            [new AutomationAction(30, AutomationOperations.Power, "off"), new AutomationAction(8, AutomationOperations.Power, "off")], new(0, 10, null, 0), "start",
            0, 5);
        var records = await AutomationExecutor.RunAsync(new AutomationCycle(1, T0, true, false, 60, [fire],
            new Dictionary<long, AutomationTarget> { [30] = altherma with { State = altherma.State with { Power = "on" } }, [8] = cooker with { State = cooker.State with { Power = "on" } } }),
            _ => control, default);
        Assert.Equal([AutomationSkip.UnsupportedTarget, AutomationSkip.NotAllowed], records.Select(record => record.Reason));
        Assert.Empty(control.Sent);
    }

    [Fact]
    public async Task ARelativeTargetUsesTheSnapshotAndNeverCompounds()
    {
        var control = new Control();
        var lower = new AutomationAction(20, AutomationOperations.Target, "-2", RestoreMode.RestorePrevious, Relative: true);
        AutomationFire Fire(string phase, IReadOnlyDictionary<(long, string), string>? baselines) => new(1, 1, "Outage", 0, AutomationMode.Live,
            AutomationTriggerKind.Condition, new("Conditions held"), true, [lower], new(0, 10, null, 0), phase, 0, 5, baselines);
        var start = await AutomationExecutor.RunAsync(new AutomationCycle(1, T0, true, false, 60, [Fire("start", null)],
            new Dictionary<long, AutomationTarget> { [20] = Climate(power: "on", target: 22) }), _ => control, default);
        var applied = Assert.Single(start);
        Assert.Equal(("20", "22", RestoreMode.RestorePrevious), (applied.Action.Value, applied.Before, applied.Action.Restore));
        // A repeated start while the unit is already at 20 °C: computed from the snapshot (22), so it stays 20 and is not sent again.
        var again = await AutomationExecutor.RunAsync(new AutomationCycle(1, T0.AddMinutes(5), true, false, 60,
            [Fire("reapply", new Dictionary<(long, string), string> { [(20L, AutomationOperations.Target)] = "22" })],
            new Dictionary<long, AutomationTarget> { [20] = Climate(power: "on", target: 20) }), _ => control, default);
        Assert.Equal(AutomationSkip.AlreadyInState, Assert.Single(again).Reason);
        Assert.Equal(["target:20"], control.Sent);
        // Rounded to the device's step and kept within its range.
        Assert.Equal("16", AutomationRules.Resolve(Climate(target: 17), lower with { Value = "-2" }).Action!.Value);
        Assert.Equal("19.5", AutomationRules.Resolve(Climate(target: 21.5m), lower with { Value = "-2" }).Action!.Value);
        Assert.Equal(AutomationSkip.NoBaseline, AutomationRules.Resolve(Climate() with { State = new() }, lower).Skip);
    }

    [Fact]
    public void EpisodeValidationNeedsAnEndTriggerForStepsAndValidRestoreValues()
    {
        var condition = new RuleGroup(LogicalOperator.And, [new RuleNode(new RuleCondition("c1",
            [new SignalRef(SignalKind.Measurement, DeviceId: 3, EndpointKey: "battery", Metric: Metric.BatterySoc)], SignalAggregation.Single,
            ConditionOperator.LessThan, 50, Unit: "%"))]);
        var end = new AutomationTrigger(AutomationTriggerKind.Condition, condition, 300);
        var step = new AutomationStep("Battery", true, condition, 120, [new AutomationAction(7, AutomationOperations.Power, "off")]);
        Assert.Empty(AutomationRules.ValidateEpisode(end, [step, step with { Enabled = false, Actions = [] }], 45, 2));
        Assert.NotEmpty(AutomationRules.ValidateEpisode(null, [step], 45, 2));
        Assert.NotEmpty(AutomationRules.ValidateEpisode(end, [step with { Actions = [] }], 45, 2));
        Assert.NotEmpty(AutomationRules.ValidateEpisode(end, [], 2, 2));
        var trigger = new AutomationTrigger(AutomationTriggerKind.Schedule, Schedule: new("07:00", [DayOfWeek.Monday]));
        Assert.Empty(AutomationRules.Validate(trigger, [new AutomationAction(7, AutomationOperations.Power, "off", RestoreMode.SetSpecific, "on")]));
        Assert.NotEmpty(AutomationRules.Validate(trigger, [new AutomationAction(7, AutomationOperations.Power, "off", RestoreMode.SetSpecific)]));
        Assert.NotEmpty(AutomationRules.Validate(trigger, [new AutomationAction(7, AutomationOperations.Power, "off", RestoreMode.None, "on")]));
        Assert.NotEmpty(AutomationRules.Validate(trigger, [new AutomationAction(7, AutomationOperations.Power, "-2", Relative: true)]));
        Assert.NotEmpty(AutomationRules.Validate(trigger, [new AutomationAction(7, AutomationOperations.Target, "-20", Relative: true)]));
    }

    /// <summary>Applies a step's updates to the entries, as the database would.</summary>
    private static IReadOnlyList<SnapshotEntry> Apply(IReadOnlyList<SnapshotEntry> entries, RestoreStepResult result) =>
        entries.Select(entry => result.Updates.FirstOrDefault(update => update.Id == entry.Id) is { } update
            ? entry with { Status = update.Status, Attempts = update.Attempts, NextAttemptAt = update.NextAttemptAt, CommandId = update.CommandId, Reason = update.Reason }
            : entry).ToArray();

    private sealed class Control : IAutomationDeviceControl
    {
        public List<string> Sent { get; } = [];
        public List<long> Devices { get; } = [];
        public long Rule { get; private set; }
        public AutomationDispatch Next { get; set; } = new(AutomationResult.Confirmed, "audit");
        public string Status { get; set; } = "confirmed";
        public string Provider => "any";
        public Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderTargetFacts>>([]);
        public Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct)
        {
            Sent.Add($"{action.Operation}:{action.Value}");
            Devices.Add(action.DeviceId);
            Rule = ruleId;
            return Task.FromResult(Next);
        }
        public Task<string> CommandStatusAsync(string commandId, CancellationToken ct) => Task.FromResult(Status);
    }
}
