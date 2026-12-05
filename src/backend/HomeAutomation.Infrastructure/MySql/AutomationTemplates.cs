using HomeAutomation.Application;
using HomeAutomation.Domain;

namespace HomeAutomation.Infrastructure.MySql;

/// <summary>
/// Example automations built from the signals and devices a property actually has. They are always created disabled and in simulation;
/// device settings such as allowAutomation are never touched, so nothing runs until an Owner allows each device and enables the rule.
/// </summary>
internal static class AutomationTemplates
{
    public const string OutageCode = "outage-shed-loads";
    public const string SolarCode = "solar-surplus-boiler";

    public static IReadOnlyList<AutomationRuleInput> Build(IReadOnlyList<SignalCatalogEntry> catalog, IReadOnlyList<AutomationTarget> targets,
        IReadOnlyList<string> families)
    {
        var boiler = Find(targets, "boiler", "бойлер");
        var cooker = Find(targets, "cooker", "печка");
        var result = new List<AutomationRuleInput>();

        var loads = new[] { boiler, cooker }.OfType<AutomationTarget>().Select(target => new AutomationAction(target.DeviceId, AutomationOperations.Power, "off"))
            .ToArray();
        var voltage = Measurements(catalog, Metric.GridVoltage);
        AutomationTrigger? outage = families.Contains(AlertTemplates.GridOutageFamily, StringComparer.Ordinal)
            ? new AutomationTrigger(AutomationTriggerKind.Incident, IncidentFamily: AlertTemplates.GridOutageFamily, IncidentEdge: IncidentEdge.Opened)
            : voltage.Length == 0 ? null
            : new AutomationTrigger(AutomationTriggerKind.Condition, Group(new RuleCondition("c1", voltage.Select(entry => entry.Signal).ToArray(),
                voltage.Length == 1 ? SignalAggregation.Single : SignalAggregation.All, ConditionOperator.LessThanOrEqual, GridSupply.LostAtOrBelowVolts,
                Unit: "V", RecoveryNumber: GridSupply.PresentAboveVolts, FreshnessSeconds: voltage.Max(entry => entry.SuggestedFreshnessSeconds))),
                HoldSeconds: 120, RecoverySeconds: 120);
        if (outage is not null && loads.Length > 0)
            result.Add(new AutomationRuleInput("Спиране на тока – изключи бойлер и печка",
                "Когато токът от мрежата спре, изключва бойлера и печката, за да пази батерията.", false, AutomationMode.Simulate, outage, loads,
                CooldownMinutes: 10, MaxRunsPerHour: 4, Priority: 50, TemplateCode: OutageCode));

        var pv = Measurements(catalog, Metric.PvPower).Where(entry => entry.DeviceId is not null).ToArray();
        var battery = Measurements(catalog, Metric.BatterySoc);
        if (boiler is not null && pv.Length > 0 && battery.Length > 0)
        {
            var solar = new RuleCondition("c1", pv.Select(entry => entry.Signal).ToArray(), pv.Length == 1 ? SignalAggregation.Single : SignalAggregation.Sum,
                ConditionOperator.GreaterThan, 1500, Unit: "W", RecoveryNumber: 1200, FreshnessSeconds: pv.Max(entry => entry.SuggestedFreshnessSeconds));
            var charged = new RuleCondition("c2", [battery[0].Signal], SignalAggregation.Single, ConditionOperator.GreaterThan, 90, Unit: "%",
                RecoveryNumber: 85, FreshnessSeconds: battery[0].SuggestedFreshnessSeconds);
            result.Add(new AutomationRuleInput("Излишък от солар – включи бойлера",
                "Когато соларът дава над 1500 W и батерията е над 90% поне 10 минути, включва бойлера.", false, AutomationMode.Simulate,
                new AutomationTrigger(AutomationTriggerKind.Condition, Group(solar, charged), HoldSeconds: 600, RecoverySeconds: 300),
                [new AutomationAction(boiler.DeviceId, AutomationOperations.Power, "on")], CooldownMinutes: 30, MaxRunsPerHour: 2, Priority: 10,
                TemplateCode: SolarCode));
        }
        return result;
    }

    public const string GridOutageEpisodeCode = "grid-outage-episode";

    /// <summary>
    /// “Отпадане на мрежата”: an episode that starts when every Growatt inverter has lost AC input for 2 minutes (fresh readings only) and ends
    /// when AC input is present on every inverter for 5 minutes. Draft actions: Boiler off (restored), Cooker off (kept off), air conditioners to
    /// the quiet fan and 2 °C lower (restored). Two battery steps are prepared but disabled. Always a disabled simulation draft; nothing is saved
    /// until a user reviews it, and device settings are never touched.
    /// </summary>
    public static AutomationRuleInput? GridOutageEpisode(IReadOnlyList<SignalCatalogEntry> catalog, IReadOnlyList<AutomationTarget> targets)
    {
        var voltage = Measurements(catalog, Metric.GridVoltage).Where(entry => entry.DeviceId is not null).ToArray();
        if (voltage.Length == 0) return null;
        var aggregation = voltage.Length == 1 ? SignalAggregation.Single : SignalAggregation.All;
        var freshness = voltage.Max(entry => entry.SuggestedFreshnessSeconds);
        var signals = voltage.Select(entry => entry.Signal).ToArray();
        var start = new AutomationTrigger(AutomationTriggerKind.Condition, Group(new RuleCondition("c1", signals, aggregation,
            ConditionOperator.LessThanOrEqual, GridSupply.LostAtOrBelowVolts, Unit: "V", RecoveryNumber: GridSupply.PresentAboveVolts,
            FreshnessSeconds: freshness)), HoldSeconds: 120, RecoverySeconds: 60);
        var end = new AutomationTrigger(AutomationTriggerKind.Condition, Group(new RuleCondition("c1", signals, aggregation,
            ConditionOperator.GreaterThan, GridSupply.PresentAboveVolts, Unit: "V", FreshnessSeconds: freshness)), HoldSeconds: 300, RecoverySeconds: 0);

        var actions = new List<AutomationAction>();
        if (Find(targets, "boiler", "бойлер") is { } boiler)
            actions.Add(new AutomationAction(boiler.DeviceId, AutomationOperations.Power, "off", RestoreMode.RestorePrevious));
        if (Find(targets, "cooker", "печка") is { } cooker)
            actions.Add(new AutomationAction(cooker.DeviceId, AutomationOperations.Power, "off", RestoreMode.None));
        var climate = targets.Where(target => target.Eligible && target.Provider == "daikin" && target.Kind == nameof(DeviceKind.AirConditioner)).ToArray();
        foreach (var unit in climate)
        {
            if (unit.Capabilities.Any(capability => capability.Operation == AutomationOperations.Fan && capability.Values.Contains("quiet")))
                actions.Add(new AutomationAction(unit.DeviceId, AutomationOperations.Fan, "quiet", RestoreMode.RestorePrevious));
            if (unit.Capabilities.Any(capability => capability.Operation == AutomationOperations.Target && capability.Range is not null))
                actions.Add(new AutomationAction(unit.DeviceId, AutomationOperations.Target, "-2", RestoreMode.RestorePrevious, Relative: true));
        }
        if (actions.Count == 0) return null;
        actions = actions.Take(AutomationLimits.MaxActions).ToList();

        var steps = new List<AutomationStep>();
        if (Measurements(catalog, Metric.BatterySoc).FirstOrDefault() is { } battery)
        {
            RuleGroup Below(double percent) => Group(new RuleCondition("c1", [battery.Signal], SignalAggregation.Single, ConditionOperator.LessThan, percent,
                Unit: "%", RecoveryNumber: percent + 5, FreshnessSeconds: battery.SuggestedFreshnessSeconds));
            steps.Add(new AutomationStep("Батерия под 50%", false, Below(50), 120,
                climate.Where(unit => unit.Capabilities.Any(capability => capability.Operation == AutomationOperations.Power))
                    .Select(unit => new AutomationAction(unit.DeviceId, AutomationOperations.Power, "off", RestoreMode.RestorePrevious)).Take(AutomationLimits.MaxActions)
                    .ToArray()));
            steps.Add(new AutomationStep("Батерия под 30%", false, Below(30), 120, []));
        }
        return new AutomationRuleInput("Отпадане на мрежата",
            "Изключва или намалява товарите при отпадане на мрежата и ги връща 5 минути след като мрежата е стабилна.", false, AutomationMode.Simulate,
            start, actions, CooldownMinutes: 0, MaxRunsPerHour: 4, Priority: 50, TemplateCode: GridOutageEpisodeCode, EndTrigger: end, Steps: steps,
            RestoreStepSeconds: AutomationLimits.DefaultRestoreStepSeconds, Notifications: new EpisodeNotifications(), RecoveryLabel: "стабилна мрежа");
    }

    public const string SolarSurplusEpisodeCode = "solar-surplus-episode";

    /// <summary>Every template code of the solar surplus family: the episode template and the stage-1 example.</summary>
    public static readonly string[] SolarSurplusCodes = [SolarSurplusEpisodeCode, SolarCode];
    public const double SurplusImportWatts = 150;
    public const double SurplusDischargeWatts = 150;
    public const double SurplusEndWatts = 300;
    public const double DefaultBoilerWatts = 2000;

    /// <summary>
    /// “Излишък от солар → бойлер”: the boiler takes surplus PV that a full battery would otherwise curtail. Start (all, 10 minutes, fresh data):
    /// battery at least 95%, the boiler off, AC input below 150 W on all inverters together and the battery discharging at most 150 W, inside the
    /// window (sunrise + 1 h .. sunset − 1 h with coordinates, otherwise 10:00–16:00) and with no “Отпадане на мрежата” episode. Action: Boiler on,
    /// restored to off, with an effect check after 3 minutes that fails when AC input rose, or battery discharge grew, by more than half the boiler's
    /// power (SUB covers a missing surplus from the grid, SBU from the battery). End (any, 5 minutes): battery below 90%, discharge above 300 W or
    /// AC input above 300 W; also when the window closes or a grid outage episode starts (which takes the boiler over). At least 20 minutes on,
    /// 30 minutes between episodes, 60 minutes after a failed check. A disabled simulation draft; device settings are never touched.
    /// </summary>
    public static AutomationRuleInput? SolarSurplusEpisode(IReadOnlyList<SignalCatalogEntry> catalog, IReadOnlyList<AutomationTarget> targets)
    {
        if (Find(targets, "boiler", "бойлер") is not { } boiler) return null;
        var battery = Measurements(catalog, Metric.BatterySoc).FirstOrDefault();
        var input = Measurements(catalog, Metric.AcInputPower).Where(entry => entry.DeviceId is not null).ToArray();
        var flow = Measurements(catalog, Metric.BatteryPower).Where(entry => entry.DeviceId is not null).ToArray();
        if (battery is null || input.Length == 0 || flow.Length == 0) return null;
        var freshness = input.Concat(flow).Append(battery).Max(entry => entry.SuggestedFreshnessSeconds);
        var inputSignals = input.Select(entry => entry.Signal).ToArray();
        var flowSignals = flow.Select(entry => entry.Signal).ToArray();
        RuleCondition Sum(string id, SignalRef[] signals, ConditionOperator op, double watts) =>
            new(id, signals, signals.Length == 1 ? SignalAggregation.Single : SignalAggregation.Sum, op, watts, Unit: "W", FreshnessSeconds: freshness);

        var start = new List<RuleCondition>
        {
            new("c1", [battery.Signal], SignalAggregation.Single, ConditionOperator.GreaterThanOrEqual, 95, Unit: "%", FreshnessSeconds: freshness),
            Sum("c2", inputSignals, ConditionOperator.LessThan, SurplusImportWatts),
            // Battery power is positive while charging, so discharge of at most 150 W is a value of at least −150 W.
            Sum("c3", flowSignals, ConditionOperator.GreaterThanOrEqual, -SurplusDischargeWatts),
        };
        if (catalog.FirstOrDefault(entry => entry.Signal is { Kind: SignalKind.Measurement, Metric: Metric.SwitchOn } signal && signal.DeviceId == boiler.DeviceId)
            is { } relay)
            start.Add(new RuleCondition("c4", [relay.Signal], SignalAggregation.Single, ConditionOperator.IsFalse,
                FreshnessSeconds: Math.Max(freshness, relay.SuggestedFreshnessSeconds)));
        var end = new RuleGroup(LogicalOperator.Or,
        [
            new RuleNode(new RuleCondition("e1", [battery.Signal], SignalAggregation.Single, ConditionOperator.LessThan, 90, Unit: "%", FreshnessSeconds: freshness)),
            new RuleNode(Sum("e2", flowSignals, ConditionOperator.LessThan, -SurplusEndWatts)),
            new RuleNode(Sum("e3", inputSignals, ConditionOperator.GreaterThan, SurplusEndWatts)),
        ]);
        var check = new AutomationEffectCheck(AutomationLimits.DefaultEffectDelaySeconds,
        [
            new EffectWatch("Внос от мрежата (AC вход)", inputSignals, EffectDirection.Rise, MaxChangeFraction: 0.5),
            new EffectWatch("Разреждане на батерията", flowSignals, EffectDirection.Fall, MaxChangeFraction: 0.5),
        ], DefaultBoilerWatts);
        return new AutomationRuleInput("Излишък от солар → бойлер",
            "Включва бойлера, когато батерията е пълна и соларът се ограничава. Проверява след 3 минути дали не тегли от мрежата или батерията.",
            false, AutomationMode.Simulate,
            new AutomationTrigger(AutomationTriggerKind.Condition, Group(start.ToArray()), HoldSeconds: 600, RecoverySeconds: 60),
            [new AutomationAction(boiler.DeviceId, AutomationOperations.Power, "on", RestoreMode.RestorePrevious, Check: check)],
            CooldownMinutes: 30, MaxRunsPerHour: 2, Priority: 10, TemplateCode: SolarSurplusEpisodeCode,
            EndTrigger: new AutomationTrigger(AutomationTriggerKind.Condition, end, HoldSeconds: 300, RecoverySeconds: 0),
            Steps: [], RestoreStepSeconds: AutomationLimits.DefaultRestoreStepSeconds,
            Notifications: new EpisodeNotifications(OnStart: false, OnEnd: false, OnProblem: true), RecoveryLabel: "край на излишъка",
            Options: new EpisodeOptions(new AutomationWindow("10:00", "16:00", Sun: true, AfterSunriseMinutes: 60, BeforeSunsetMinutes: 60),
                [$"template:{GridOutageEpisodeCode}"], MinActiveMinutes: 20, EffectBackoffMinutes: 60));
    }

    private static AutomationTarget? Find(IReadOnlyList<AutomationTarget> targets, params string[] names) =>
        targets.Where(target => target.Eligible && target.Capabilities.Any(capability => capability.Operation == AutomationOperations.Power))
            .FirstOrDefault(target => names.Any(name => target.Name.Contains(name, StringComparison.OrdinalIgnoreCase)));

    private static SignalCatalogEntry[] Measurements(IReadOnlyList<SignalCatalogEntry> catalog, Metric metric) =>
        catalog.Where(entry => entry.Signal.Kind == SignalKind.Measurement && entry.Signal.Metric == metric).ToArray();

    private static RuleGroup Group(params RuleCondition[] conditions) => new(LogicalOperator.And, conditions.Select(condition => new RuleNode(condition)).ToArray());
}
