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

    private static AutomationTarget? Find(IReadOnlyList<AutomationTarget> targets, params string[] names) =>
        targets.Where(target => target.Eligible && target.Capabilities.Any(capability => capability.Operation == AutomationOperations.Power))
            .FirstOrDefault(target => names.Any(name => target.Name.Contains(name, StringComparison.OrdinalIgnoreCase)));

    private static SignalCatalogEntry[] Measurements(IReadOnlyList<SignalCatalogEntry> catalog, Metric metric) =>
        catalog.Where(entry => entry.Signal.Kind == SignalKind.Measurement && entry.Signal.Metric == metric).ToArray();

    private static RuleGroup Group(params RuleCondition[] conditions) => new(LogicalOperator.And, conditions.Select(condition => new RuleNode(condition)).ToArray());
}
