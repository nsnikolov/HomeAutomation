using HomeAutomation.Domain;

namespace HomeAutomation.Application;

// Automation rules: trigger -> safeguards -> device action. Stage 1 simulates by default. A command is sent only when the rule asks for
// live mode, the property's live switch is on, nothing is stopped, the device allows automation and every safeguard passes.

/// <summary>A rule as entered in the editor. ExpectedRevision guards concurrent edits.</summary>
public sealed record AutomationRuleInput(string Name, string? Description, bool Enabled, AutomationMode Mode, AutomationTrigger Trigger,
    IReadOnlyList<AutomationAction> Actions, int CooldownMinutes = 0, int MaxRunsPerHour = 4, int Priority = 0, string? TemplateCode = null,
    int? ExpectedRevision = null);

public sealed record AutomationRuleStatus(RulePhase Phase, Truth Result, DateTimeOffset? LastEvaluatedAt, DateTimeOffset? LastFiredAt);

/// <param name="EffectiveMode">What the rule does now: simulate unless the rule, the property switch and the stop state all allow live.</param>
public sealed record AutomationRuleView(long Id, long PropertyId, string Name, string? Description, bool Enabled, AutomationMode Mode,
    AutomationMode EffectiveMode, AutomationTrigger Trigger, IReadOnlyList<AutomationAction> Actions, int CooldownMinutes, int MaxRunsPerHour,
    int Priority, string? TemplateCode, int Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, AutomationRuleStatus Status,
    IReadOnlyList<string> Warnings);

public sealed record AutomationSettingsView(bool Live, bool Stopped, DateTimeOffset? StoppedAt, int ManualHoldMinutes);

/// <param name="IncidentFamilies">Alert incident groups of the property that an incident trigger can name.</param>
public sealed record AutomationOverview(bool CanManage, bool IsOwner, AutomationSettingsView Settings, IReadOnlyList<AutomationRuleView> Rules,
    IReadOnlyList<AutomationFamily> IncidentFamilies);

public sealed record AutomationFamily(string Key, string Label);

/// <summary>What started a run: a readable summary plus the condition evidence or the incident and schedule instant.</summary>
public sealed record AutomationTriggerDetail(string Summary, IReadOnlyList<ConditionEvidence>? Evidence = null, DateTimeOffset? At = null,
    long? IncidentId = null);

public sealed record AutomationRunView(long Id, long RuleId, string RuleName, string FireId, DateTimeOffset OccurredAt, AutomationTriggerKind TriggerKind,
    AutomationTriggerDetail? Trigger, int ActionIndex, long DeviceId, string DeviceName, string Operation, string Value, AutomationMode Mode,
    AutomationResult Result, string? Reason, string? ReasonDetail, DateTimeOffset? ResolvedAt);

public sealed record AutomationRunQuery(long? RuleId = null, long? DeviceId = null, AutomationResult? Result = null, int Limit = 100);

public sealed record AutomationEnabledRequest(bool Enabled, int ExpectedRevision);

/// <summary>Turning live execution on needs an explicit confirmation of the consequences.</summary>
public sealed record AutomationLiveRequest(bool Live, bool Confirmed = false);

public sealed record AutomationHoldRequest(int ManualHoldMinutes);

/// <summary>Owner-only device settings. Allowing automation needs an explicit confirmation.</summary>
public sealed record DeviceAutomationRequest(bool? AllowAutomation = null, int? MinOnMinutes = null, int? MinOffMinutes = null,
    bool Confirmed = false);

public interface IAutomations
{
    Task<AutomationOverview?> OverviewAsync(string user, long property, CancellationToken ct);
    Task<IReadOnlyList<AutomationTarget>?> TargetsAsync(string user, long property, CancellationToken ct);
    Task<IReadOnlyList<AutomationRunView>?> RunsAsync(string user, long property, AutomationRunQuery query, CancellationToken ct);
    Task<ManagementResult> CreateAsync(string user, long property, AutomationRuleInput input, CancellationToken ct);
    Task<ManagementResult> UpdateAsync(string user, long property, long rule, AutomationRuleInput input, CancellationToken ct);
    Task<ManagementResult> SetEnabledAsync(string user, long property, long rule, AutomationEnabledRequest request, CancellationToken ct);
    Task<ManagementResult> DeleteAsync(string user, long property, long rule, int expectedRevision, CancellationToken ct);
    Task<ManagementResult> CreateExamplesAsync(string user, long property, CancellationToken ct);
    Task<ManagementResult> StopAsync(string user, long property, CancellationToken ct);
    Task<ManagementResult> ResumeAsync(string user, long property, CancellationToken ct);
    Task<ManagementResult> SetLiveAsync(string user, long property, AutomationLiveRequest request, CancellationToken ct);
    Task<ManagementResult> SetManualHoldAsync(string user, long property, AutomationHoldRequest request, CancellationToken ct);
    Task<ManagementResult> SetDeviceAsync(string user, long property, long device, DeviceAutomationRequest request, CancellationToken ct);
}

/// <summary>Provider facts about one device the provider can control: online, writes enabled, capabilities and last observed state.</summary>
public sealed record ProviderTargetFacts(long DeviceId, string PublicId, bool Online, bool WritesEnabled, IReadOnlyList<AutomationCapability> Capabilities,
    AutomationDeviceState State, DateTimeOffset? LastManualCommandAt, int StateLifetimeMinutes);

/// <summary>Sent (awaiting readback), Confirmed or Failed, with the provider command audit id when one was written.</summary>
public sealed record AutomationDispatch(AutomationResult Result, string? CommandId, string? Reason = null, string? Detail = null);

/// <summary>
/// One provider's side of automatic control. Execute goes through the same command pipeline as manual commands (write enablement,
/// reachability, budgets and the command audit, marked with the rule) but without the manual confirmation dialog, which the device's
/// allowAutomation setting replaces. Implementations never run in simulation.
/// </summary>
public interface IAutomationDeviceControl
{
    string Provider { get; }
    Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct);
    Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct);
    /// <summary>pending, confirmed or failed, as the provider command audit reports it after readback.</summary>
    Task<string> CommandStatusAsync(string commandId, CancellationToken ct);
}

/// <summary>A rule whose trigger fired in this cycle.</summary>
public sealed record AutomationFire(long RuleId, int Revision, string RuleName, int Priority, AutomationMode Mode, AutomationTriggerKind TriggerKind,
    AutomationTriggerDetail Trigger, bool TriggerFresh, IReadOnlyList<AutomationAction> Actions, AutomationRuleLimits Limits);

public sealed record AutomationCycle(long PropertyId, DateTimeOffset Now, bool Live, bool Stopped, int ManualHoldMinutes,
    IReadOnlyList<AutomationFire> Fires, IReadOnlyDictionary<long, AutomationTarget> Targets);

public sealed record AutomationRunRecord(AutomationFire Fire, string FireId, int ActionIndex, AutomationAction Action, string DeviceName,
    AutomationMode Mode, AutomationResult Result, string? Reason, string? ReasonDetail, string? CommandId);

/// <summary>
/// Turns the rules that fired in one cycle into run records. Order: rule limits (cooldown, hourly runs), conflicts between rules for one
/// device, then the per-action safeguards. In simulation no device control is ever called; the record says what would have run.
/// </summary>
public static class AutomationExecutor
{
    public static async Task<IReadOnlyList<AutomationRunRecord>> RunAsync(AutomationCycle cycle,
        Func<string, IAutomationDeviceControl?> controls, CancellationToken ct)
    {
        if (cycle.Stopped) return [];
        var records = new List<AutomationRunRecord>();
        var fires = cycle.Fires.OrderByDescending(fire => fire.Priority).ThenBy(fire => fire.RuleId).ToArray();
        var fireIds = fires.ToDictionary(fire => fire.RuleId, _ => Guid.NewGuid().ToString("N"));
        var candidates = new List<(AutomationFire Fire, AutomationCandidate Candidate)>();
        foreach (var fire in fires)
        {
            var mode = AutomationGuards.Effective(fire.Mode, cycle.Live, cycle.Stopped);
            if (AutomationGuards.RuleSkip(fire.Limits, cycle.Now) is { } ruleSkip)
            {
                records.AddRange(fire.Actions.Select((action, index) => Record(fire, index, action, mode, AutomationResult.Skipped, ruleSkip,
                    ruleSkip == AutomationSkip.Cooldown ? $"Cooldown of {fire.Limits.CooldownMinutes} min" : $"At most {fire.Limits.MaxRunsPerHour} runs per hour")));
                continue;
            }
            candidates.AddRange(fire.Actions.Select((action, index) =>
                (fire, new AutomationCandidate(fire.RuleId, fire.RuleName, fire.Priority, index, action, fire.TriggerFresh))));
        }

        var conflicts = AutomationGuards.ResolveConflicts(candidates.Select(item => item.Candidate).ToArray());
        var names = fires.ToDictionary(fire => fire.RuleId, fire => fire.RuleName);
        foreach (var (fire, candidate) in candidates)
        {
            var mode = AutomationGuards.Effective(fire.Mode, cycle.Live, cycle.Stopped);
            if (conflicts[candidate] is { } conflict)
            {
                records.Add(Record(fire, candidate.ActionIndex, candidate.Action, mode, AutomationResult.Skipped, conflict.Reason,
                    $"“{names[conflict.Winner]}” has priority for this device"));
                continue;
            }
            cycle.Targets.TryGetValue(candidate.Action.DeviceId, out var target);
            if (AutomationGuards.ActionSkip(candidate, target, cycle.ManualHoldMinutes, cycle.Now) is { } skip)
            {
                records.Add(Record(fire, candidate.ActionIndex, candidate.Action, mode, AutomationResult.Skipped, skip,
                    skip == AutomationSkip.UnsupportedOperation && target is not null ? AutomationRules.CapabilityError(target, candidate.Action)
                        : skip == AutomationSkip.UnsupportedTarget ? target?.IneligibleReason ?? AutomationRules.NeverTargetReason(target!.Provider, target.Kind)
                        : null));
                continue;
            }
            if (mode == AutomationMode.Simulate)
            {
                records.Add(Record(fire, candidate.ActionIndex, candidate.Action, mode, AutomationResult.WouldRun, null, null));
                continue;
            }
            var control = controls(target!.Provider);
            AutomationDispatch dispatch;
            if (control is null) dispatch = new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, "No control is available for this provider.");
            else
                try { dispatch = await control.ExecuteAsync(cycle.PropertyId, target, candidate.Action, fire.RuleId, ct); }
                catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    dispatch = new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, error.GetType().Name);
                }
            records.Add(Record(fire, candidate.ActionIndex, candidate.Action, mode, dispatch.Result,
                dispatch.Result == AutomationResult.Failed ? dispatch.Reason ?? AutomationSkip.DispatchFailed : null, dispatch.Detail, dispatch.CommandId));
        }
        return records;

        AutomationRunRecord Record(AutomationFire fire, int index, AutomationAction action, AutomationMode mode, AutomationResult result,
            string? reason, string? detail, string? command = null) =>
            new(fire, fireIds[fire.RuleId], index, action, cycle.Targets.TryGetValue(action.DeviceId, out var target) ? target.Name : $"Device {action.DeviceId}",
                mode, result, reason, detail, command);
    }
}

/// <summary>Wakes the automation engine for a property after telemetry or incidents changed. Never blocks the caller.</summary>
public interface IAutomationTrigger
{
    void PropertyChanged(long propertyId);
}

public sealed class AutomationOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>Full sweep cadence for schedules, hold periods and confirmation follow-up.</summary>
    public int SweepSeconds { get; set; } = 30;
}
