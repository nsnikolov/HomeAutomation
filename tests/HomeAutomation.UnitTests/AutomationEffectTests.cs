using HomeAutomation.Application;
using HomeAutomation.Domain;

namespace HomeAutomation.UnitTests;

/// <summary>Effect checks, time windows, sunrise and sunset, options validation and the manual-change guard when actions are applied again.</summary>
public sealed class AutomationEffectTests
{
    private static readonly SignalRef InputA = new(SignalKind.Measurement, 1, "main", Metric: Metric.AcInputPower);
    private static readonly SignalRef InputB = new(SignalKind.Measurement, 2, "main", Metric: Metric.AcInputPower);
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");
    private static readonly DateTimeOffset Applied = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private static EffectBaseline Import(double baseline = 40) =>
        new(0, 7, "Внос от мрежата", [InputA, InputB], EffectDirection.Rise, baseline, 1000);

    private static EffectBaseline Discharge(double baseline = 200) =>
        new(0, 7, "Разреждане на батерията", [InputA], EffectDirection.Fall, baseline, 1000);

    [Fact]
    public void AnEffectCheckWaitsForItsTimeAndForReadingsTakenAfterTheAction()
    {
        var due = Applied.AddMinutes(3);
        Assert.Equal(EffectOutcome.Waiting, EffectChecks.Evaluate([Import()], _ => new(100, Applied.AddMinutes(2)), Applied, due, Applied.AddMinutes(2)).Outcome);
        // A reading from before the action shows nothing yet: wait, then fail after the grace period.
        Assert.Equal(EffectOutcome.Waiting, EffectChecks.Evaluate([Import()], _ => new(100, Applied.AddSeconds(-30)), Applied, due, due).Outcome);
        Assert.Equal(EffectOutcome.Waiting, EffectChecks.Evaluate([Import()], _ => new(null, null), Applied, due, due.AddMinutes(9)).Outcome);
        var (outcome, detail) = EffectChecks.Evaluate([Import()], _ => new(null, null), Applied, due, due.AddMinutes(10));
        Assert.Equal(EffectOutcome.Failed, outcome);
        Assert.Contains("няма нови данни", detail);
        Assert.Equal(EffectOutcome.Failed, EffectChecks.Evaluate([Import(double.NaN) with { Baseline = null }], _ => new(100, due), Applied, due, due).Outcome);
    }

    [Fact]
    public void GridImportRisingOrBatteryDischargeGrowingBeyondTheLimitFails()
    {
        var due = Applied.AddMinutes(3);
        // SUB: the grid covers the boiler.
        var (outcome, detail) = EffectChecks.Evaluate([Import(), Discharge()], watch => watch.Label.StartsWith("Внос", StringComparison.Ordinal)
            ? new(1100, due) : new(200, due), Applied, due, due);
        Assert.Equal((EffectOutcome.Failed, "Внос от мрежата: +1060 W (граница 1000 W)"), (outcome, detail));
        // SBU: the battery covers it (battery power is positive while charging, so it falls).
        (outcome, detail) = EffectChecks.Evaluate([Import(), Discharge()], watch => watch.Label.StartsWith("Внос", StringComparison.Ordinal)
            ? new(40, due) : new(-900, due), Applied, due, due);
        Assert.Equal((EffectOutcome.Failed, "Разреждане на батерията: +1100 W (граница 1000 W)"), (outcome, detail));
        // Real surplus: both stay within the limit.
        (outcome, detail) = EffectChecks.Evaluate([Import(), Discharge()], watch => watch.Label.StartsWith("Внос", StringComparison.Ordinal)
            ? new(60, due) : new(-300, due), Applied, due, due);
        Assert.Equal((EffectOutcome.Passed, "Внос от мрежата: +20 W (граница 1000 W); Разреждане на батерията: +500 W (граница 1000 W)"), (outcome, detail));
        Assert.Equal(1200, EffectChecks.Limit(new EffectWatch("x", [InputA], EffectDirection.Rise, MaxChangeFraction: 0.5), 2400));
        Assert.Equal(300, EffectChecks.Limit(new EffectWatch("x", [InputA], EffectDirection.Rise, MaxChange: 300), 2400));
    }

    [Fact]
    public void SunTimesForSofiaAndTheWindowFallBackToFixedTimes()
    {
        var summer = SunTimes.For(new DateOnly(2026, 6, 21), 42.6975, 23.3242)!.Value;
        var winter = SunTimes.For(new DateOnly(2026, 12, 7), 42.6975, 23.3242)!.Value;
        // Published times for Sofia: about 05:49 and 21:13 local on the solstice, about 07:46 and 16:53 on 7 December.
        AssertNear(new DateTimeOffset(2026, 6, 21, 5, 49, 0, TimeSpan.FromHours(3)), summer.Sunrise);
        AssertNear(new DateTimeOffset(2026, 6, 21, 21, 13, 0, TimeSpan.FromHours(3)), summer.Sunset);
        AssertNear(new DateTimeOffset(2026, 12, 7, 7, 46, 0, TimeSpan.FromHours(2)), winter.Sunrise);
        AssertNear(new DateTimeOffset(2026, 12, 7, 16, 53, 0, TimeSpan.FromHours(2)), winter.Sunset);
        Assert.Null(SunTimes.For(new DateOnly(2026, 12, 21), 80, 20));

        var window = new AutomationWindow("10:00", "16:00", Sun: true, 60, 60);
        var morning = new DateTimeOffset(2026, 12, 7, 7, 0, 0, TimeSpan.Zero);
        var (start, end, sun) = AutomationWindows.For(window, morning, Sofia, 42.6975, 23.3242);
        Assert.True(sun);
        AssertNear(winter.Sunrise.AddHours(1), start, 0);
        AssertNear(winter.Sunset.AddHours(-1), end, 0);
        // Without coordinates, or in polar night, the fixed local times apply.
        (start, end, sun) = AutomationWindows.For(window, morning, Sofia, null, null);
        Assert.Equal((new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(2)), new DateTimeOffset(2026, 12, 7, 16, 0, 0, TimeSpan.FromHours(2)), false),
            (start, end, sun));
        Assert.False(AutomationWindows.For(window, new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero), Sofia, 80, 20).Sun);
        Assert.True(AutomationWindows.Inside(window, new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), Sofia, null, null));
        Assert.False(AutomationWindows.Inside(window, new DateTimeOffset(2026, 12, 7, 14, 0, 0, TimeSpan.Zero), Sofia, null, null));
        Assert.True(AutomationWindows.Inside(null, morning, Sofia, null, null));
        // The day the clocks go forward: 10:00 is still 10:00 local, now in summer time.
        (start, _, _) = AutomationWindows.For(window with { Sun = false }, new DateTimeOffset(2026, 3, 29, 9, 0, 0, TimeSpan.Zero), Sofia, null, null);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 7, 0, 0, TimeSpan.Zero), start);
    }

    [Fact]
    public void EffectChecksOptionsAndYieldsAreValidated()
    {
        var watch = new EffectWatch("Внос", [InputA], EffectDirection.Rise, MaxChangeFraction: 0.5);
        Assert.Empty(AutomationRules.ValidateCheck(new AutomationEffectCheck(180, [watch])));
        Assert.NotEmpty(AutomationRules.ValidateCheck(new AutomationEffectCheck(30, [watch])));
        Assert.NotEmpty(AutomationRules.ValidateCheck(new AutomationEffectCheck(180, [])));
        Assert.NotEmpty(AutomationRules.ValidateCheck(new AutomationEffectCheck(180, [watch with { MaxChange = 100 }])));
        Assert.NotEmpty(AutomationRules.ValidateCheck(new AutomationEffectCheck(180,
            [watch with { Signals = [new SignalRef(SignalKind.Measurement, 1, "main", Metric: Metric.SwitchOn)] }])));
        Assert.NotEmpty(AutomationRules.ValidateCheck(new AutomationEffectCheck(180, [watch], FallbackPowerWatts: 0)));

        Assert.Empty(AutomationRules.ValidateOptions(new EpisodeOptions(new AutomationWindow(), ["rule:4", "template:grid-outage-episode"], 20, 60)));
        Assert.NotEmpty(AutomationRules.ValidateOptions(new EpisodeOptions(new AutomationWindow("16:00", "10:00"))));
        Assert.NotEmpty(AutomationRules.ValidateOptions(new EpisodeOptions(YieldTo: ["grid"])));
        Assert.NotEmpty(AutomationRules.ValidateOptions(new EpisodeOptions(MinActiveMinutes: -1)));
        Assert.True(AutomationRules.YieldsTo(new EpisodeOptions(YieldTo: ["template:grid-outage-episode"]), 9, "grid-outage-episode"));
        Assert.True(AutomationRules.YieldsTo(new EpisodeOptions(YieldTo: ["rule:9"]), 9, null));
        Assert.False(AutomationRules.YieldsTo(new EpisodeOptions(YieldTo: ["rule:9"]), 8, "grid-outage-episode"));
        Assert.False(AutomationRules.YieldsTo(null, 9, "grid-outage-episode"));
        // A check inside an action is validated with the action.
        Assert.NotEmpty(AutomationRules.Validate(new AutomationTrigger(AutomationTriggerKind.Schedule, Schedule: new("07:00", [DayOfWeek.Monday])),
            [new AutomationAction(7, "power", "on", Check: new AutomationEffectCheck(10, [watch]))]));
    }

    [Fact]
    public async Task ApplyingAnEpisodeAgainNeverOverridesAManualChange()
    {
        var now = Applied.AddMinutes(30);
        var target = new AutomationTarget(7, "Boiler", "ewelink", nameof(DeviceKind.SmartSwitch), "x", true, null, true, 0, 0, true, true,
            [new AutomationCapability("power", ["on", "off"])], new AutomationDeviceState("on", ObservedAt: now.AddMinutes(-1)), Applied.AddMinutes(10));
        var fire = new AutomationFire(1, 1, "Отпадане", 50, AutomationMode.Simulate, AutomationTriggerKind.Condition, new("held"), true,
            [new AutomationAction(7, "power", "off")], new AutomationRuleLimits(0, 10, null, 0), "reapply", 0, 5,
            new Dictionary<(long, string), string> { [(7, "power")] = "on" }, new Dictionary<(long, string), DateTimeOffset> { [(7, "power")] = Applied });
        var cycle = new AutomationCycle(1, now, false, false, 0, [fire], new Dictionary<long, AutomationTarget> { [7] = target });
        var record = Assert.Single(await AutomationExecutor.RunAsync(cycle, _ => null, default));
        Assert.Equal((AutomationResult.Skipped, AutomationSkip.ManualChange), (record.Result, record.Reason));
        // Without a later manual command the action applies again.
        cycle = cycle with { Targets = new Dictionary<long, AutomationTarget> { [7] = target with { LastManualCommandAt = Applied.AddMinutes(-5) } } };
        Assert.Equal(AutomationResult.WouldRun, Assert.Single(await AutomationExecutor.RunAsync(cycle, _ => null, default)).Result);
    }

    private static void AssertNear(DateTimeOffset expected, DateTimeOffset actual, int minutes = 4) =>
        Assert.True(Math.Abs((expected - actual).TotalMinutes) <= minutes + 0.01, $"Expected about {expected:O}, got {actual:O}.");
}
