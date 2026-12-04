using HomeAutomation.Domain;

namespace HomeAutomation.Application;

// Automation rules: trigger -> safeguards -> device action. Stage 1 simulates by default. A command is sent only when the rule asks for
// live mode, the property's live switch is on, nothing is stopped, the device allows automation and every safeguard passes.

/// <summary>
/// A rule as entered in the editor. ExpectedRevision guards concurrent edits. With an EndTrigger the rule runs in episodes: Trigger starts
/// one (snapshot, then the actions), Steps add actions on their own conditions, EndTrigger ends it and restores each action by its restore
/// mode, one device every RestoreStepSeconds. Without one the rule fires single actions as in stage 1.
/// </summary>
public sealed record AutomationRuleInput(string Name, string? Description, bool Enabled, AutomationMode Mode, AutomationTrigger Trigger,
    IReadOnlyList<AutomationAction> Actions, int CooldownMinutes = 0, int MaxRunsPerHour = 4, int Priority = 0, string? TemplateCode = null,
    int? ExpectedRevision = null, AutomationTrigger? EndTrigger = null, IReadOnlyList<AutomationStep>? Steps = null,
    int RestoreStepSeconds = AutomationLimits.DefaultRestoreStepSeconds, EpisodeNotifications? Notifications = null, string? RecoveryLabel = null,
    EpisodeOptions? Options = null);

public sealed record AutomationRuleStatus(RulePhase Phase, Truth Result, DateTimeOffset? LastEvaluatedAt, DateTimeOffset? LastFiredAt);

/// <param name="EffectiveMode">What the rule does now: simulate unless the rule, the property switch and the stop state all allow live.</param>
public sealed record AutomationRuleView(long Id, long PropertyId, string Name, string? Description, bool Enabled, AutomationMode Mode,
    AutomationMode EffectiveMode, AutomationTrigger Trigger, IReadOnlyList<AutomationAction> Actions, int CooldownMinutes, int MaxRunsPerHour,
    int Priority, string? TemplateCode, int Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, AutomationRuleStatus Status,
    IReadOnlyList<string> Warnings, AutomationTrigger? EndTrigger = null, IReadOnlyList<AutomationStep>? Steps = null,
    int RestoreStepSeconds = AutomationLimits.DefaultRestoreStepSeconds, EpisodeNotifications? Notifications = null, string? RecoveryLabel = null,
    EpisodeOptions? Options = null);

/// <param name="Latitude">Property coordinates for sun-based time windows; null when unknown.</param>
public sealed record AutomationSettingsView(bool Live, bool Stopped, DateTimeOffset? StoppedAt, int ManualHoldMinutes, double? Latitude = null,
    double? Longitude = null);

/// <summary>Owner-only property coordinates for sun-based windows; both null clears them.</summary>
public sealed record AutomationLocationRequest(double? Latitude, double? Longitude);

/// <summary>Episodes, hours with the rule's power-on changes applied, and the estimated energy (load power × time) in a period.</summary>
public sealed record AutomationStatsPeriod(DateTimeOffset From, DateTimeOffset To, int Episodes, double Hours, double? EstimatedKwh);

/// <param name="Today">The current local day.</param>
/// <param name="Week">The current local week, Monday to Sunday.</param>
public sealed record AutomationRuleStats(long RuleId, string RuleName, string? TemplateCode, AutomationMode Mode, AutomationStatsPeriod Today,
    AutomationStatsPeriod Week);

/// <param name="IncidentFamilies">Alert incident groups of the property that an incident trigger can name.</param>
/// <param name="Episodes">Open episodes (active or restoring), for the banner.</param>
public sealed record AutomationOverview(bool CanManage, bool IsOwner, AutomationSettingsView Settings, IReadOnlyList<AutomationRuleView> Rules,
    IReadOnlyList<AutomationFamily> IncidentFamilies, IReadOnlyList<AutomationEpisodeView>? Episodes = null);

/// <summary>One device change of an episode: the value before, what the episode set, and what happened at the end.</summary>
public sealed record AutomationEpisodeEntry(long DeviceId, string DeviceName, string Operation, int Stage, string? Before, string Applied,
    DateTimeOffset AppliedAt, RestoreMode Restore, string? RestoreValue, string Status, string? Reason, int Attempts, string? RestoredValue,
    DateTimeOffset? RestoredAt);

/// <param name="EndHoldSeconds">How long the end condition must hold before restoring starts, for the banner.</param>
/// <param name="EffectStatus">pending, passed, failed or skipped when an action has an effect check; null otherwise.</param>
/// <param name="LoadWatts">The power used for the effect check and the energy estimate.</param>
public sealed record AutomationEpisodeView(long Id, long RuleId, string RuleName, AutomationMode Mode, string Status, DateTimeOffset StartedAt,
    DateTimeOffset? EndDetectedAt, DateTimeOffset? ClosedAt, string? CloseReason, int Interruptions, string? RecoveryLabel, int EndHoldSeconds,
    IReadOnlyList<AutomationEpisodeEntry> Entries, string? EffectStatus = null, DateTimeOffset? EffectDueAt = null, string? EffectDetail = null,
    double? LoadWatts = null);

public sealed record AutomationFamily(string Key, string Label);

/// <summary>What started a run: a readable summary plus the condition evidence or the incident and schedule instant.</summary>
public sealed record AutomationTriggerDetail(string Summary, IReadOnlyList<ConditionEvidence>? Evidence = null, DateTimeOffset? At = null,
    long? IncidentId = null);

/// <param name="Phase">single (stage-1 rule), start, step, reapply or restore.</param>
public sealed record AutomationRunView(long Id, long RuleId, string RuleName, string FireId, DateTimeOffset OccurredAt, AutomationTriggerKind TriggerKind,
    AutomationTriggerDetail? Trigger, int ActionIndex, long DeviceId, string DeviceName, string Operation, string Value, AutomationMode Mode,
    AutomationResult Result, string? Reason, string? ReasonDetail, DateTimeOffset? ResolvedAt, long? EpisodeId = null, string Phase = "single");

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
    Task<IReadOnlyList<AutomationEpisodeView>?> EpisodesAsync(string user, long property, long? rule, int limit, CancellationToken ct);
    /// <summary>Drafts built from the property's devices and signals, such as the grid outage episode. Nothing is saved.</summary>
    Task<IReadOnlyList<AutomationRuleInput>?> TemplatesAsync(string user, long property, CancellationToken ct);
    /// <summary>Today's and this week's episodes, hours and estimated energy per episode rule.</summary>
    Task<IReadOnlyList<AutomationRuleStats>?> StatsAsync(string user, long property, CancellationToken ct);
    Task<ManagementResult> SetLocationAsync(string user, long property, AutomationLocationRequest request, CancellationToken ct);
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

/// <summary>
/// A rule whose trigger fired in this cycle. Phase is single (stage-1 rule), start, step (Stage = step number) or reapply (a start during
/// restoring). Rule limits apply to single and start only. Baselines hold an episode's snapshot values, so a relative target is computed from
/// the value before the episode and never compounds.
/// </summary>
public sealed record AutomationFire(long RuleId, int Revision, string RuleName, int Priority, AutomationMode Mode, AutomationTriggerKind TriggerKind,
    AutomationTriggerDetail Trigger, bool TriggerFresh, IReadOnlyList<AutomationAction> Actions, AutomationRuleLimits Limits, string Phase = "single",
    int Stage = 0, long? EpisodeId = null, IReadOnlyDictionary<(long Device, string Operation), string>? Baselines = null,
    IReadOnlyDictionary<(long Device, string Operation), DateTimeOffset>? AppliedAt = null);

public sealed record AutomationCycle(long PropertyId, DateTimeOffset Now, bool Live, bool Stopped, int ManualHoldMinutes,
    IReadOnlyList<AutomationFire> Fires, IReadOnlyDictionary<long, AutomationTarget> Targets);

/// <param name="Action">The absolute action (a relative target is resolved).</param>
/// <param name="Before">The device's value for the operation when the decision was made: an episode's snapshot.</param>
public sealed record AutomationRunRecord(AutomationFire Fire, string FireId, int ActionIndex, AutomationAction Action, string DeviceName,
    AutomationMode Mode, AutomationResult Result, string? Reason, string? ReasonDetail, string? CommandId, string? Before = null)
{
    /// <summary>Whether the action changed (or in simulation would have changed) the device.</summary>
    public bool Applied => Result is AutomationResult.WouldRun or AutomationResult.Sent or AutomationResult.Confirmed;
}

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
        var fires = cycle.Fires.OrderByDescending(fire => fire.Priority).ThenBy(fire => fire.RuleId).ThenBy(fire => fire.Stage).ToArray();
        var fireIds = new Dictionary<AutomationFire, string>(ReferenceEqualityComparer.Instance);
        foreach (var fire in fires) fireIds[fire] = Guid.NewGuid().ToString("N");
        var candidates = new List<(AutomationFire Fire, AutomationCandidate Candidate)>();
        foreach (var fire in fires)
        {
            var mode = AutomationGuards.Effective(fire.Mode, cycle.Live, cycle.Stopped);
            if (fire.Phase is "single" or "start" && AutomationGuards.RuleSkip(fire.Limits, cycle.Now) is { } ruleSkip)
            {
                records.AddRange(fire.Actions.Select((action, index) => Record(fire, index, action, mode, AutomationResult.Skipped, ruleSkip,
                    ruleSkip == AutomationSkip.Cooldown ? $"Cooldown of {fire.Limits.CooldownMinutes} min" : $"At most {fire.Limits.MaxRunsPerHour} runs per hour")));
                continue;
            }
            foreach (var (action, index) in fire.Actions.Select((action, index) => (action, index)))
            {
                // A relative target becomes an absolute value first: from the episode's snapshot, or from the current target.
                var resolved = action;
                if (action.Relative)
                {
                    cycle.Targets.TryGetValue(action.DeviceId, out var device);
                    var baseline = fire.Baselines?.GetValueOrDefault((action.DeviceId, action.Operation));
                    var (absolute, skip) = device is null ? (null, AutomationSkip.DeviceMissing) : AutomationRules.Resolve(device, action, baseline);
                    if (absolute is null)
                    {
                        records.Add(Record(fire, index, action, mode, AutomationResult.Skipped, skip, null));
                        continue;
                    }
                    resolved = absolute;
                }
                var candidate = new AutomationCandidate(fire.RuleId, fire.RuleName, fire.Priority, index, resolved, fire.TriggerFresh);
                // The same action twice in one cycle (an episode's start and a step, for example) runs once.
                if (candidates.Any(existing => existing.Candidate == candidate))
                {
                    records.Add(Record(fire, index, resolved, mode, AutomationResult.Skipped, AutomationSkip.Duplicate, null));
                    continue;
                }
                candidates.Add((fire, candidate));
            }
        }

        var conflicts = AutomationGuards.ResolveConflicts(candidates.Select(item => item.Candidate).ToArray());
        var names = fires.GroupBy(fire => fire.RuleId).ToDictionary(group => group.Key, group => group.First().RuleName);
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
            // Applying an episode's actions again never overrides a manual change made after the episode changed the device.
            if (fire.AppliedAt?.GetValueOrDefault((candidate.Action.DeviceId, candidate.Action.Operation)) is { } applied && applied != default &&
                target?.LastManualCommandAt is { } manual && manual > applied)
            {
                records.Add(Record(fire, candidate.ActionIndex, candidate.Action, mode, AutomationResult.Skipped, AutomationSkip.ManualChange, null));
                continue;
            }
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
            cycle.Targets.TryGetValue(action.DeviceId, out var target)
                ? new(fire, fireIds[fire], index, action, target.Name, mode, result, reason, detail, command,
                    AutomationRules.StateValue(target.State, action.Operation))
                : new(fire, fireIds[fire], index, action, $"Device {action.DeviceId}", mode, result, reason, detail, command);
    }
}

public static class SnapshotStatus
{
    public const string Applied = "applied";
    public const string Restoring = "restoring";
    public const string Retry = "retry";
    public const string Restored = "restored";
    public const string WouldRestore = "would_restore";
    public const string Kept = "kept";
    public const string NotRestored = "not_restored";
    public const string Failed = "failed";
    public static readonly string[] Terminal = [Restored, WouldRestore, Kept, NotRestored, Failed];
}

/// <summary>One stored snapshot row as the restorer sees it. NextAttemptAt is the retry time, or the send time while a command is in flight.</summary>
public sealed record SnapshotEntry(long Id, long DeviceId, string DeviceName, string Operation, int Stage, int Sequence, string? Before,
    string Applied, DateTimeOffset AppliedAt, RestoreMode Restore, string? RestoreValue, string Status, int Attempts,
    DateTimeOffset? NextAttemptAt = null, string? CommandId = null, string? Reason = null);

public sealed record SnapshotUpdate(long Id, string Status, string? Reason, int Attempts, DateTimeOffset? NextAttemptAt, string? CommandId,
    string? RestoredValue, DateTimeOffset? RestoredAt);

public sealed record RestoreRun(long DeviceId, string DeviceName, string Operation, string Value, AutomationMode Mode, AutomationResult Result,
    string? Reason, string? Detail, string? CommandId);

/// <param name="Mode">Live only when the episode started live and live execution is still allowed; otherwise restores are simulated.</param>
/// <param name="NextAt">When the next device may be restored.</param>
public sealed record RestoreContext(long PropertyId, long RuleId, DateTimeOffset Now, AutomationMode Mode, int StepSeconds, DateTimeOffset? NextAt,
    IReadOnlyList<SnapshotEntry> Entries, IReadOnlyDictionary<long, AutomationTarget> Targets);

/// <param name="Problems">Devices that were not restored after the last attempt, for a notification.</param>
public sealed record RestoreStepResult(IReadOnlyList<SnapshotUpdate> Updates, IReadOnlyList<RestoreRun> Runs, IReadOnlyList<string> Problems,
    DateTimeOffset? NextAt, bool Done);

/// <summary>
/// Restores an episode one device at a time, newest change first (the reverse of the order actions were applied). Only changes the episode
/// made are restored, by each action's restore mode: RestorePrevious returns the snapshot, SetSpecific sets the given value, None keeps the
/// change. A device changed manually after the episode changed it is left as it is. An offline device or a failed command is retried up to
/// three times, then reported. In simulation nothing is sent; the restore is recorded as would_restore.
/// </summary>
public static class AutomationRestorer
{
    public static async Task<RestoreStepResult> StepAsync(RestoreContext context, Func<string, IAutomationDeviceControl?> controls, CancellationToken ct)
    {
        var now = context.Now;
        var current = context.Entries.ToDictionary(entry => entry.Id);
        var updates = new Dictionary<long, SnapshotUpdate>();
        var runs = new List<RestoreRun>();
        var problems = new List<string>();

        void Set(SnapshotEntry entry, string status, string? reason, int? attempts = null, DateTimeOffset? next = null, string? command = null,
            string? restored = null)
        {
            var update = new SnapshotUpdate(entry.Id, status, reason, attempts ?? entry.Attempts, next, command, restored,
                status is SnapshotStatus.Restored or SnapshotStatus.WouldRestore ? now : null);
            updates[entry.Id] = update;
            current[entry.Id] = entry with { Status = status, Attempts = update.Attempts, NextAttemptAt = next, CommandId = command, Reason = reason };
        }

        void Failure(SnapshotEntry entry, string reason)
        {
            var attempts = entry.Attempts + 1;
            if (attempts >= AutomationLimits.MaxRestoreAttempts)
            {
                Set(entry, SnapshotStatus.Failed, reason, attempts);
                problems.Add(entry.DeviceName);
            }
            else Set(entry, SnapshotStatus.Retry, reason, attempts,
                now + (TimeSpan.FromSeconds(context.StepSeconds) > AutomationLimits.RestoreRetry ? TimeSpan.FromSeconds(context.StepSeconds) : AutomationLimits.RestoreRetry));
        }

        // Kept changes need no command.
        foreach (var entry in context.Entries.Where(entry => entry.Status == SnapshotStatus.Applied && entry.Restore == RestoreMode.None))
            Set(entry, SnapshotStatus.Kept, AutomationSkip.RestoreNone);

        // Commands awaiting readback: the next device waits until they are confirmed or failed.
        var inFlight = false;
        foreach (var entry in context.Entries.Where(entry => entry.Status == SnapshotStatus.Restoring))
        {
            context.Targets.TryGetValue(entry.DeviceId, out var target);
            var control = target is null ? null : controls(target.Provider);
            var status = entry.CommandId is null || control is null ? "failed" : await control.CommandStatusAsync(entry.CommandId, ct);
            if (status == "confirmed")
            {
                Set(entry, SnapshotStatus.Restored, null, restored: Desired(entry));
                runs.Add(new(entry.DeviceId, entry.DeviceName, entry.Operation, Desired(entry) ?? "", AutomationMode.Live, AutomationResult.Confirmed, null,
                    "Readback confirmed the restore", entry.CommandId));
            }
            else if (status == "failed") Failure(entry, AutomationSkip.DispatchFailed);
            else if (entry.NextAttemptAt is { } sent && now - sent > AutomationLimits.ConfirmationTimeout) Failure(entry, AutomationSkip.NotConfirmed);
            else inFlight = true;
        }

        var due = context.NextAt is not { } next || next <= now;
        var pending = current.Values.Where(entry => entry.Status == SnapshotStatus.Applied ||
            entry.Status == SnapshotStatus.Retry && (entry.NextAttemptAt is null || entry.NextAttemptAt <= now)).ToArray();
        if (!inFlight && due && pending.Length > 0)
        {
            var device = pending.OrderByDescending(entry => entry.Sequence).First().DeviceId;
            foreach (var entry in pending.Where(entry => entry.DeviceId == device).OrderByDescending(entry => entry.Sequence))
                await RestoreAsync(entry);
            return Result(now + TimeSpan.FromSeconds(context.StepSeconds));
        }
        return Result(context.NextAt);

        RestoreStepResult Result(DateTimeOffset? nextAt)
        {
            var open = current.Values.Where(entry => !SnapshotStatus.Terminal.Contains(entry.Status)).ToArray();
            var retryAt = open.Where(entry => entry.Status == SnapshotStatus.Retry).Select(entry => entry.NextAttemptAt).Min();
            var at = nextAt is { } step && retryAt is { } retry && open.All(entry => entry.Status == SnapshotStatus.Retry) && retry > step ? retry : nextAt;
            return new(updates.Values.ToArray(), runs, problems, at, open.Length == 0);
        }

        async Task RestoreAsync(SnapshotEntry entry)
        {
            context.Targets.TryGetValue(entry.DeviceId, out var target);
            string? NotRestored(string reason)
            {
                Set(entry, SnapshotStatus.NotRestored, reason);
                runs.Add(new(entry.DeviceId, entry.DeviceName, entry.Operation, Desired(entry) ?? "", context.Mode, AutomationResult.Skipped, reason, null, null));
                return null;
            }
            if (target is null) { NotRestored(AutomationSkip.DeviceMissing); return; }
            if (!target.Eligible || AutomationRules.NeverTargetReason(target.Provider, target.Kind) is not null) { NotRestored(AutomationSkip.UnsupportedTarget); return; }
            if (!target.AllowAutomation) { NotRestored(AutomationSkip.NotAllowed); return; }
            // Someone changed the device after the episode did: their choice wins.
            if (target.LastManualCommandAt is { } manual && manual > entry.AppliedAt) { NotRestored(AutomationSkip.ManualChange); return; }
            if (Desired(entry) is not { } desired) { NotRestored(AutomationSkip.NoSnapshot); return; }
            var action = new AutomationAction(entry.DeviceId, entry.Operation, desired);
            if (AutomationRules.CapabilityError(target, action) is not null) { NotRestored(AutomationSkip.UnsupportedOperation); return; }
            if (context.Mode == AutomationMode.Simulate)
            {
                Set(entry, SnapshotStatus.WouldRestore, null, restored: desired);
                runs.Add(new(entry.DeviceId, entry.DeviceName, entry.Operation, desired, AutomationMode.Simulate, AutomationResult.WouldRestore, null, null, null));
                return;
            }
            var unavailable = !target.Online ? AutomationSkip.Offline : !target.WritesEnabled ? AutomationSkip.WritesDisabled
                : target.State.ObservedAt is not { } observed || now - observed > TimeSpan.FromMinutes(target.StateLifetimeMinutes) ? AutomationSkip.StaleDeviceState
                : null;
            if (unavailable is not null)
            {
                Failure(entry, unavailable);
                runs.Add(new(entry.DeviceId, entry.DeviceName, entry.Operation, desired, AutomationMode.Live, AutomationResult.Skipped, unavailable,
                    $"Attempt {current[entry.Id].Attempts} of {AutomationLimits.MaxRestoreAttempts}", null));
                return;
            }
            if (AutomationRules.AlreadyInState(target.State, action))
            {
                Set(entry, SnapshotStatus.Restored, AutomationSkip.AlreadyInState, restored: desired);
                runs.Add(new(entry.DeviceId, entry.DeviceName, entry.Operation, desired, AutomationMode.Live, AutomationResult.Skipped, AutomationSkip.AlreadyInState,
                    null, null));
                return;
            }
            var control = controls(target.Provider);
            AutomationDispatch dispatch;
            if (control is null) dispatch = new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, "No control is available for this provider.");
            else
                try { dispatch = await control.ExecuteAsync(context.PropertyId, target, action, context.RuleId, ct); }
                catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    dispatch = new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, error.GetType().Name);
                }
            switch (dispatch.Result)
            {
                case AutomationResult.Confirmed:
                    Set(entry, SnapshotStatus.Restored, null, command: dispatch.CommandId, restored: desired);
                    break;
                case AutomationResult.Sent:
                    Set(entry, SnapshotStatus.Restoring, null, next: now, command: dispatch.CommandId);
                    break;
                default:
                    Failure(entry, dispatch.Reason ?? AutomationSkip.DispatchFailed);
                    break;
            }
            runs.Add(new(entry.DeviceId, entry.DeviceName, entry.Operation, desired, AutomationMode.Live, dispatch.Result,
                dispatch.Result == AutomationResult.Failed ? dispatch.Reason ?? AutomationSkip.DispatchFailed : null, dispatch.Detail, dispatch.CommandId));
        }
    }

    /// <summary>The value a restore sets: the snapshot, or the action's specific value.</summary>
    public static string? Desired(SnapshotEntry entry) => entry.Restore == RestoreMode.SetSpecific ? entry.RestoreValue : entry.Before;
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
