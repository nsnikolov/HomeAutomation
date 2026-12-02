using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;

namespace HomeAutomation.UnitTests;

/// <summary>Automation rules without a database: triggers, schedules across DST, safeguards, conflicts, and simulate versus live with a mocked control.</summary>
public sealed class AutomationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");
    private static readonly SignalRef PvA = new(SignalKind.Measurement, DeviceId: 1, EndpointKey: "pv", Metric: Metric.PvPower);
    private static readonly SignalRef PvB = new(SignalKind.Measurement, DeviceId: 2, EndpointKey: "pv", Metric: Metric.PvPower);
    private static readonly SignalRef Soc = new(SignalKind.Measurement, DeviceId: 3, EndpointKey: "battery", Metric: Metric.BatterySoc);

    private static RuleGroup Solar() => new(LogicalOperator.And,
    [
        new RuleNode(new RuleCondition("c1", [PvA, PvB], SignalAggregation.Sum, ConditionOperator.GreaterThan, 1500, Unit: "W", RecoveryNumber: 1200,
            FreshnessSeconds: 900)),
        new RuleNode(new RuleCondition("c2", [Soc], SignalAggregation.Single, ConditionOperator.GreaterThan, 90, Unit: "%", RecoveryNumber: 85,
            FreshnessSeconds: 900)),
    ]);

    private static Func<RuleCondition, SignalRef, SignalReading> Readings(double a, double b, double soc, DateTimeOffset at, DateTimeOffset? staleB = null) =>
        (_, signal) => signal == PvA ? new(signal, "A", Number: a, ObservedAt: at)
            : signal == PvB ? new(signal, "B", Number: b, ObservedAt: staleB ?? at)
            : new(signal, "SOC", Number: soc, ObservedAt: at);

    [Fact]
    public void ConditionTriggerNeedsTheHoldPeriodAndKeepsItsStateWithinTheHysteresisBand()
    {
        Assert.Empty(AlertSignals.Validate(Solar()));
        var hold = TimeSpan.FromMinutes(10);
        var recovery = TimeSpan.FromMinutes(5);
        var state = RuleRuntime.Initial;
        RuleTransition Step(DateTimeOffset now, double a, double b, double soc)
        {
            var evaluation = RuleEvaluator.Evaluate(Solar(), Readings(a, b, soc, now.AddSeconds(-30)), now, state.Latched);
            (state, var transition) = RuleStateMachine.Step(state, evaluation.Result, evaluation.NewestObservation, now, hold, recovery);
            return transition;
        }

        // 800 W + 900 W = 1700 W > 1500 W and 95% > 90%: pending until the hold period has passed.
        Assert.Equal(RuleTransition.None, Step(T0, 800, 900, 95));
        Assert.Equal(RulePhase.Pending, state.Phase);
        Assert.Equal(RuleTransition.None, Step(T0.AddMinutes(9), 800, 900, 95));
        Assert.Equal(RuleTransition.Activated, Step(T0.AddMinutes(10), 800, 900, 95));
        // 1300 W is below the threshold but above the recovery level, so the rule stays active and never fires twice.
        Assert.Equal(RuleTransition.None, Step(T0.AddMinutes(12), 600, 700, 88));
        Assert.Equal(RulePhase.Active, state.Phase);
        // Below 1200 W the recovery period starts; after it the rule clears and can fire again later.
        Assert.Equal(RuleTransition.None, Step(T0.AddMinutes(13), 500, 600, 88));
        Assert.Equal(RulePhase.Recovering, state.Phase);
        Assert.Equal(RuleTransition.Cleared, Step(T0.AddMinutes(18), 500, 600, 88));

        // A dip during the hold period restarts it.
        state = RuleRuntime.Initial;
        Step(T0, 800, 900, 95);
        Step(T0.AddMinutes(5), 500, 500, 95);
        Assert.Equal(RulePhase.Inactive, state.Phase);
        Assert.Equal(RuleTransition.None, Step(T0.AddMinutes(10), 800, 900, 95));
    }

    [Fact]
    public void ASumWithAStaleOrMissingReadingIsUnknownAndNeverActivates()
    {
        var stale = RuleEvaluator.Evaluate(Solar(), Readings(800, 900, 95, T0.AddSeconds(-30), staleB: T0.AddHours(-2)), T0, latched: false);
        Assert.Equal(Truth.Unknown, stale.Result);
        var sum = stale.Conditions.Single(condition => condition.ConditionId == "c1");
        Assert.Equal(SignalQuality.Stale, sum.Signals.Single(signal => signal.Signal == PvB).Quality);
        var (state, transition) = RuleStateMachine.Step(RuleRuntime.Initial, stale.Result, stale.NewestObservation, T0, TimeSpan.Zero, TimeSpan.Zero);
        Assert.Equal(RuleTransition.None, transition);
        Assert.Equal(RulePhase.Inactive, state.Phase);
        Assert.Contains(AlertSignals.Validate(new RuleGroup(LogicalOperator.And,
            [new RuleNode(new RuleCondition("c1", [PvA], SignalAggregation.Sum, ConditionOperator.GreaterThan, 1, Unit: "W"))])),
            error => error.Contains("at least two", StringComparison.Ordinal));
    }

    [Fact]
    public void SchedulesUseThePropertyZoneAcrossDaylightSavingChanges()
    {
        var weekdays = new AutomationSchedule("07:00", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]);
        // Tuesday 1 December 2026, 10:00 UTC = 12:00 in Sofia (UTC+2): today's 07:00 local is 05:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero), AutomationSchedules.LatestOccurrence(weekdays, Sofia, T0)!.Value.ToUniversalTime());
        // In summer the same local time is 04:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 4, 0, 0, TimeSpan.Zero),
            AutomationSchedules.LatestOccurrence(weekdays, Sofia, new DateTimeOffset(2026, 7, 1, 6, 0, 0, TimeSpan.Zero))!.Value.ToUniversalTime());

        // 29 March 2026: 03:00 local jumps to 04:00. 03:30 does not exist and runs once at 04:00 local (01:00 UTC).
        var gap = new AutomationSchedule("03:30", [DayOfWeek.Sunday]);
        var spring = AutomationSchedules.LatestOccurrence(gap, Sofia, new DateTimeOffset(2026, 3, 29, 3, 0, 0, TimeSpan.Zero))!.Value;
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), spring.ToUniversalTime());

        // 25 October 2026: 04:00 local goes back to 03:00, so 03:30 happens twice. It runs at the first one (00:30 UTC) only.
        var lastWeek = AutomationSchedules.LatestOccurrence(gap, Sofia, new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero));
        var first = AutomationSchedules.LatestOccurrence(gap, Sofia, new DateTimeOffset(2026, 10, 25, 0, 31, 0, TimeSpan.Zero))!.Value;
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), first.ToUniversalTime());
        Assert.True(AutomationSchedules.ShouldFire(first, lastWeek, new DateTimeOffset(2026, 10, 25, 0, 31, 0, TimeSpan.Zero)));
        var second = AutomationSchedules.LatestOccurrence(gap, Sofia, new DateTimeOffset(2026, 10, 25, 1, 31, 0, TimeSpan.Zero))!.Value;
        Assert.Equal(first, second);
        Assert.False(AutomationSchedules.ShouldFire(second, first, new DateTimeOffset(2026, 10, 25, 1, 31, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void ASchedulePassedLongAgoOrWithoutABaselineDoesNotFire()
    {
        var schedule = new AutomationSchedule("07:00", [DayOfWeek.Tuesday]);
        var slot = AutomationSchedules.LatestOccurrence(schedule, Sofia, T0)!.Value;
        Assert.False(AutomationSchedules.ShouldFire(slot, null, slot.AddMinutes(1)));
        Assert.True(AutomationSchedules.ShouldFire(slot, slot.AddDays(-7), slot.AddMinutes(9)));
        Assert.False(AutomationSchedules.ShouldFire(slot, slot.AddDays(-7), slot.AddMinutes(11)));
    }

    [Fact]
    public void ValidationRejectsMalformedRules()
    {
        var power = new AutomationAction(5, AutomationOperations.Power, "off");
        Assert.Empty(AutomationRules.Validate(new AutomationTrigger(AutomationTriggerKind.Incident, IncidentFamily: "grid.outage",
            IncidentEdge: IncidentEdge.Opened), [power]));
        Assert.NotEmpty(AutomationRules.Validate(new AutomationTrigger(AutomationTriggerKind.Incident, IncidentFamily: "automation.rule:4",
            IncidentEdge: IncidentEdge.Opened), [power]));
        Assert.NotEmpty(AutomationRules.Validate(new AutomationTrigger(AutomationTriggerKind.Schedule, Schedule: new("7:00", [DayOfWeek.Monday])), [power]));
        Assert.NotEmpty(AutomationRules.Validate(new AutomationTrigger(AutomationTriggerKind.Schedule, Schedule: new("07:00", [])), [power]));
        var schedule = new AutomationTrigger(AutomationTriggerKind.Schedule, Schedule: new("07:00", [DayOfWeek.Monday]));
        Assert.NotEmpty(AutomationRules.Validate(schedule, []));
        Assert.NotEmpty(AutomationRules.Validate(schedule, [power with { Value = "toggle" }]));
        Assert.NotEmpty(AutomationRules.Validate(schedule, [power, power with { Value = "on" }]));
        Assert.NotEmpty(AutomationRules.Validate(schedule, [new AutomationAction(5, "reboot", "now")]));
        Assert.True(AutomationRules.ValidFamily("rule:12"));
    }

    private static AutomationTarget Relay(long id = 10, bool allow = true, string? power = "on", DateTimeOffset? observed = null, bool online = true,
        bool writes = true, DateTimeOffset? manual = null, int minOn = 0, int minOff = 0, DateTimeOffset? since = null) =>
        new(id, $"Relay {id}", "ewelink", nameof(DeviceKind.SmartSwitch), $"pub{id}", true, null, allow, minOn, minOff, online, writes,
            [new AutomationCapability(AutomationOperations.Power, ["on", "off"])],
            new AutomationDeviceState(power, ObservedAt: observed ?? T0.AddMinutes(-1), PowerSince: since), manual, 15);

    private static AutomationTarget Climate(long id = 20) =>
        new(id, "Bedroom AC", "daikin", nameof(DeviceKind.AirConditioner), "dk", true, null, true, 0, 0, true, true,
        [
            new AutomationCapability(AutomationOperations.Power, ["on", "off"]), new AutomationCapability(AutomationOperations.Mode, ["cooling", "heating"]),
            new AutomationCapability(AutomationOperations.Target, [], new AutomationRange(16, 30, 0.5m)),
            new AutomationCapability(AutomationOperations.Fan, ["auto", "quiet"], new AutomationRange(1, 5, 1)),
        ], new AutomationDeviceState("on", "heating", 21, "auto", T0.AddMinutes(-2)), null, 35);

    private static AutomationCandidate Candidate(AutomationAction action, bool fresh = true, long rule = 1, int priority = 0) =>
        new(rule, $"Rule {rule}", priority, 0, action, fresh);

    [Fact]
    public void SafeguardsSkipWithAReason()
    {
        var off = new AutomationAction(10, AutomationOperations.Power, "off");
        string? Skip(AutomationTarget? target, AutomationAction? action = null, bool fresh = true) =>
            AutomationGuards.ActionSkip(Candidate(action ?? off, fresh), target, 60, T0);

        Assert.Null(Skip(Relay()));
        Assert.Equal(AutomationSkip.DeviceMissing, Skip(null));
        Assert.Equal(AutomationSkip.NotAllowed, Skip(Relay(allow: false)));
        Assert.Equal(AutomationSkip.Offline, Skip(Relay(online: false)));
        Assert.Equal(AutomationSkip.WritesDisabled, Skip(Relay(writes: false)));
        Assert.Equal(AutomationSkip.StaleData, Skip(Relay(), fresh: false));
        Assert.Equal(AutomationSkip.StaleDeviceState, Skip(Relay(observed: T0.AddMinutes(-16))));
        Assert.Equal(AutomationSkip.StaleDeviceState, Skip(Relay(observed: T0.AddMinutes(10))));
        Assert.Equal(AutomationSkip.AlreadyInState, Skip(Relay(power: "off")));
        Assert.Equal(AutomationSkip.ManualOverride, Skip(Relay(manual: T0.AddMinutes(-59))));
        Assert.Null(Skip(Relay(manual: T0.AddMinutes(-61))));
        Assert.Equal(AutomationSkip.MinOnTime, Skip(Relay(minOn: 30, since: T0.AddMinutes(-20))));
        Assert.Null(Skip(Relay(minOn: 30, since: T0.AddMinutes(-31))));
        Assert.Equal(AutomationSkip.MinOffTime, Skip(Relay(power: "off", minOff: 15, since: T0.AddMinutes(-5)), off with { Value = "on" }));

        var climate = Climate();
        Assert.Null(AutomationGuards.ActionSkip(Candidate(new(20, AutomationOperations.Target, "22.5")), climate, 60, T0));
        Assert.Equal(AutomationSkip.AlreadyInState, AutomationGuards.ActionSkip(Candidate(new(20, AutomationOperations.Target, "21")), climate, 60, T0));
        Assert.Equal(AutomationSkip.UnsupportedOperation, AutomationGuards.ActionSkip(Candidate(new(20, AutomationOperations.Target, "31")), climate, 60, T0));
        Assert.Equal(AutomationSkip.UnsupportedOperation, AutomationGuards.ActionSkip(Candidate(new(20, AutomationOperations.Mode, "dry")), climate, 60, T0));
        Assert.Null(AutomationGuards.ActionSkip(Candidate(new(20, AutomationOperations.Fan, "3")), climate, 60, T0));
    }

    [Fact]
    public void AlthermaAndTuyaAreNeverTargetsEvenWithAllowAutomation()
    {
        var altherma = Relay() with { Provider = "daikin", Kind = nameof(DeviceKind.HeatPump), Name = "Altherma" };
        var tuya = Relay() with { Provider = "tuya", Kind = nameof(DeviceKind.Sensor) };
        var growatt = Relay() with { Provider = "growatt", Kind = nameof(DeviceKind.Inverter) };
        foreach (var target in new[] { altherma, tuya, growatt })
        {
            Assert.True(target.AllowAutomation);
            Assert.Equal(AutomationSkip.UnsupportedTarget, AutomationGuards.ActionSkip(Candidate(new AutomationAction(10, AutomationOperations.Power, "off")), target, 60, T0));
        }
        Assert.NotNull(AutomationRules.NeverTargetReason("daikin", nameof(DeviceKind.HeatPump)));
        Assert.Null(AutomationRules.NeverTargetReason("daikin", nameof(DeviceKind.AirConditioner)));
    }

    [Fact]
    public void RuleLimitsApplyCooldownAndHourlyRuns()
    {
        Assert.Null(AutomationGuards.RuleSkip(new(30, 4, null, 0), T0));
        Assert.Equal(AutomationSkip.Cooldown, AutomationGuards.RuleSkip(new(30, 4, T0.AddMinutes(-29), 1), T0));
        Assert.Null(AutomationGuards.RuleSkip(new(30, 4, T0.AddMinutes(-31), 1), T0));
        Assert.Equal(AutomationSkip.MaxRunsPerHour, AutomationGuards.RuleSkip(new(0, 2, T0.AddMinutes(-5), 2), T0));
    }

    [Fact]
    public void TheHigherPriorityRuleWinsAConflictForOneDevice()
    {
        var on = Candidate(new AutomationAction(10, AutomationOperations.Power, "on"), rule: 1, priority: 10);
        var off = Candidate(new AutomationAction(10, AutomationOperations.Power, "off"), rule: 2, priority: 50);
        var sameAsWinner = Candidate(new AutomationAction(10, AutomationOperations.Power, "off"), rule: 3, priority: 0);
        var other = Candidate(new AutomationAction(11, AutomationOperations.Power, "on"), rule: 1, priority: 10);
        var result = AutomationGuards.ResolveConflicts([on, off, sameAsWinner, other]);
        Assert.Null(result[off]);
        Assert.Equal((AutomationSkip.Conflict, 2L), result[on]);
        Assert.Equal((AutomationSkip.Duplicate, 2L), result[sameAsWinner]);
        Assert.Null(result[other]);
        // Equal priorities: the older rule wins.
        var tie = AutomationGuards.ResolveConflicts([Candidate(new AutomationAction(10, AutomationOperations.Power, "on"), rule: 7),
            Candidate(new AutomationAction(10, AutomationOperations.Power, "off"), rule: 4)]);
        Assert.Contains(tie, pair => pair.Key.RuleId == 4 && pair.Value is null);
    }

    private static AutomationFire Fire(long rule, AutomationMode mode, params AutomationAction[] actions) =>
        new(rule, 1, $"Rule {rule}", 0, mode, AutomationTriggerKind.Schedule, new("Scheduled for 07:00", At: T0), true, actions, new(0, 10, null, 0));

    private static AutomationCycle Cycle(bool live, params AutomationFire[] fires) =>
        new(1, T0, live, false, 60, fires, new Dictionary<long, AutomationTarget> { [10] = Relay(), [11] = Relay(11, allow: false) });

    [Fact]
    public async Task SimulationNeverCallsTheCommandPipelineAndRecordsWouldRun()
    {
        var control = new FakeControl();
        var records = await AutomationExecutor.RunAsync(Cycle(live: true, Fire(1, AutomationMode.Simulate, new AutomationAction(10, AutomationOperations.Power, "off"),
            new AutomationAction(11, AutomationOperations.Power, "off"))), _ => control, default);
        Assert.Equal(0, control.Calls);
        Assert.Equal([AutomationResult.WouldRun, AutomationResult.Skipped], records.Select(record => record.Result));
        Assert.All(records, record => Assert.Equal(AutomationMode.Simulate, record.Mode));
        Assert.Equal(AutomationSkip.NotAllowed, records[1].Reason);
        Assert.Single(records.Select(record => record.FireId).Distinct());
    }

    [Fact]
    public async Task ALiveRuleSimulatesWhileThePropertySwitchIsOff()
    {
        var control = new FakeControl();
        var records = await AutomationExecutor.RunAsync(Cycle(live: false, Fire(1, AutomationMode.Live, new AutomationAction(10, AutomationOperations.Power, "off"))),
            _ => control, default);
        Assert.Equal(0, control.Calls);
        Assert.Equal(AutomationResult.WouldRun, Assert.Single(records).Result);
        Assert.Equal(AutomationMode.Simulate, records[0].Mode);
    }

    [Fact]
    public async Task AStoppedPropertyRecordsAndSendsNothing()
    {
        var control = new FakeControl();
        var cycle = Cycle(live: true, Fire(1, AutomationMode.Live, new AutomationAction(10, AutomationOperations.Power, "off"))) with { Stopped = true };
        Assert.Empty(await AutomationExecutor.RunAsync(cycle, _ => control, default));
        Assert.Equal(0, control.Calls);
    }

    [Fact]
    public async Task LiveExecutionGoesThroughTheControlWithTheRuleAndReportsItsOutcome()
    {
        var control = new FakeControl { Next = new(AutomationResult.Sent, "audit-1") };
        var records = await AutomationExecutor.RunAsync(Cycle(live: true, Fire(7, AutomationMode.Live, new AutomationAction(10, AutomationOperations.Power, "off"))),
            provider => provider == "ewelink" ? control : null, default);
        Assert.Equal(1, control.Calls);
        Assert.Equal((10L, "off", 7L), (control.Target!.DeviceId, control.Action!.Value, control.Rule));
        var sent = Assert.Single(records);
        Assert.Equal((AutomationResult.Sent, "audit-1", AutomationMode.Live), (sent.Result, sent.CommandId, sent.Mode));

        control.Next = new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, "relayUnavailable");
        var failed = Assert.Single(await AutomationExecutor.RunAsync(Cycle(live: true, Fire(7, AutomationMode.Live,
            new AutomationAction(10, AutomationOperations.Power, "off"))), _ => control, default));
        Assert.Equal((AutomationResult.Failed, AutomationSkip.DispatchFailed, "relayUnavailable"), (failed.Result, failed.Reason, failed.ReasonDetail));

        control.Throw = true;
        var thrown = Assert.Single(await AutomationExecutor.RunAsync(Cycle(live: true, Fire(7, AutomationMode.Live,
            new AutomationAction(10, AutomationOperations.Power, "off"))), _ => control, default));
        Assert.Equal(AutomationResult.Failed, thrown.Result);
    }

    [Fact]
    public async Task CooldownAndConflictsAreRecordedAsSkipped()
    {
        var control = new FakeControl();
        var cooling = Fire(1, AutomationMode.Simulate, new AutomationAction(10, AutomationOperations.Power, "off")) with { Limits = new(30, 10, T0.AddMinutes(-10), 1) };
        var cooled = Assert.Single(await AutomationExecutor.RunAsync(Cycle(true, cooling), _ => control, default));
        Assert.Equal((AutomationResult.Skipped, AutomationSkip.Cooldown), (cooled.Result, cooled.Reason));

        var low = Fire(1, AutomationMode.Simulate, new AutomationAction(10, AutomationOperations.Power, "off"));
        var high = Fire(2, AutomationMode.Simulate, new AutomationAction(10, AutomationOperations.Power, "on")) with { Priority = 5 };
        var records = await AutomationExecutor.RunAsync(Cycle(true, low, high), _ => control, default);
        Assert.Equal(AutomationSkip.AlreadyInState, records.Single(record => record.Fire.RuleId == 2).Reason);
        Assert.Equal(AutomationSkip.Conflict, records.Single(record => record.Fire.RuleId == 1).Reason);
        Assert.Equal(0, control.Calls);
    }

    [Fact]
    public void DaikinActionsMapToTheManualCommandOperations()
    {
        Assert.Equal(new DaikinCommand("power", "off"), DaikinAutomationControl.Command(new(1, AutomationOperations.Power, "off"), "heating"));
        Assert.Equal(new DaikinCommand("mode", "cooling"), DaikinAutomationControl.Command(new(1, AutomationOperations.Mode, "cooling"), "heating"));
        Assert.Equal(new DaikinCommand("temperature", "21.5", "heating"), DaikinAutomationControl.Command(new(1, AutomationOperations.Target, "21.5"), "heating"));
        Assert.Equal(new DaikinCommand("fan", "3", "heating"), DaikinAutomationControl.Command(new(1, AutomationOperations.Fan, "3"), "heating"));
        Assert.Equal(new DaikinCommand("fanMode", "quiet", "heating"), DaikinAutomationControl.Command(new(1, AutomationOperations.Fan, "quiet"), "heating"));
    }

    private sealed class FakeControl : IAutomationDeviceControl
    {
        public int Calls { get; private set; }
        public AutomationTarget? Target { get; private set; }
        public AutomationAction? Action { get; private set; }
        public long Rule { get; private set; }
        public AutomationDispatch Next { get; set; } = new(AutomationResult.Confirmed, "audit");
        public bool Throw { get; set; }
        public string Provider => "ewelink";
        public Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderTargetFacts>>([]);
        public Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct)
        {
            Calls++;
            (Target, Action, Rule) = (target, action, ruleId);
            if (Throw) throw new HttpRequestException("transport");
            return Task.FromResult(Next);
        }
        public Task<string> CommandStatusAsync(string commandId, CancellationToken ct) => Task.FromResult("pending");
    }
}
