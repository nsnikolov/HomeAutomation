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

    private static AutomationTarget? Find(IReadOnlyList<AutomationTarget> targets, params string[] names) =>
        targets.Where(target => target.Eligible && target.Capabilities.Any(capability => capability.Operation == AutomationOperations.Power))
            .FirstOrDefault(target => names.Any(name => target.Name.Contains(name, StringComparison.OrdinalIgnoreCase)));

    private static SignalCatalogEntry[] Measurements(IReadOnlyList<SignalCatalogEntry> catalog, Metric metric) =>
        catalog.Where(entry => entry.Signal.Kind == SignalKind.Measurement && entry.Signal.Metric == metric).ToArray();

    private static RuleGroup Group(params RuleCondition[] conditions) => new(LogicalOperator.And, conditions.Select(condition => new RuleNode(condition)).ToArray());
}
