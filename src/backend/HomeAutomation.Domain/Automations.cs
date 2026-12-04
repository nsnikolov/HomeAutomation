namespace HomeAutomation.Domain;

// Automation rules: a trigger, one or more device actions and safety limits. Everything here is pure: no clock, database or I/O.
// Conditions reuse the alert rule model (RuleGroup, RuleEvaluator, RuleStateMachine); nothing in a definition is ever executed.

public enum AutomationTriggerKind { Condition, Incident, Schedule }

public enum IncidentEdge { Opened, Resolved }

public enum AutomationMode { Simulate, Live }

public enum AutomationResult { WouldRun, Sent, Confirmed, Failed, Skipped, WouldRestore }

/// <summary>What an episode does with an action's change when it ends: restore the snapshot, keep the change, or set a given value.</summary>
public enum RestoreMode { RestorePrevious, None, SetSpecific }

/// <summary>A local time of day (HH:mm) on chosen days of the week, in the property's time zone.</summary>
public sealed record AutomationSchedule(string Time, IReadOnlyList<DayOfWeek> Days);

/// <summary>
/// What starts a rule. Condition: a condition group that must hold for <paramref name="HoldSeconds"/> (recovery thresholds give
/// hysteresis). Incident: an alert incident of a correlation family opens or resolves. Schedule: a local time on chosen days.
/// </summary>
public sealed record AutomationTrigger(AutomationTriggerKind Kind, RuleGroup? Condition = null, int HoldSeconds = 0, int RecoverySeconds = 0,
    string? IncidentFamily = null, IncidentEdge? IncidentEdge = null, AutomationSchedule? Schedule = null);

/// <summary>
/// Operation is power (on/off), mode, target or fan (auto, quiet or a fixed speed). Value is its text form. A relative target adds Value
/// (for example -2) to the target before the episode. Restore applies only to episode rules (with an end trigger): RestorePrevious returns
/// the snapshot, None keeps the change, SetSpecific sets RestoreValue for the same operation.
/// </summary>
public sealed record AutomationAction(long DeviceId, string Operation, string Value, RestoreMode Restore = RestoreMode.RestorePrevious,
    string? RestoreValue = null, bool Relative = false);

/// <summary>An extra stage of an episode with its own condition, for example battery below 50%. It fires at most once per episode.</summary>
public sealed record AutomationStep(string Name, bool Enabled, RuleGroup Condition, int HoldSeconds, IReadOnlyList<AutomationAction> Actions);

/// <summary>Which episode events notify property members.</summary>
public sealed record EpisodeNotifications(bool OnStart = true, bool OnEnd = true, bool OnProblem = true);

public sealed record AutomationRange(decimal Min, decimal Max, decimal Step)
{
    public bool Allows(decimal value) => Step > 0 && value >= Min && value <= Max && (value - Min) % Step == 0;
}

/// <summary>An operation a device advertises, with its allowed values or numeric range.</summary>
public sealed record AutomationCapability(string Operation, IReadOnlyList<string> Values, AutomationRange? Range = null);

/// <summary>The last observed state used to skip actions that would change nothing. PowerSince is when the power state last changed.</summary>
public sealed record AutomationDeviceState(string? Power = null, string? Mode = null, decimal? Target = null, string? Fan = null,
    DateTimeOffset? ObservedAt = null, DateTimeOffset? PowerSince = null);

/// <summary>A device as an automation sees it. Eligible is false for read-only equipment (Altherma, Tuya, Growatt) whatever the flags say.</summary>
public sealed record AutomationTarget(long DeviceId, string Name, string Provider, string Kind, string? PublicId, bool Eligible,
    string? IneligibleReason, bool AllowAutomation, int MinOnMinutes, int MinOffMinutes, bool Online, bool WritesEnabled,
    IReadOnlyList<AutomationCapability> Capabilities, AutomationDeviceState State, DateTimeOffset? LastManualCommandAt,
    int StateLifetimeMinutes = 60);

public static class AutomationLimits
{
    public const int MaxActions = 12;
    public const int MaxSteps = 4;
    public const int MaxRestoreAttempts = 3;
    public const int DefaultRestoreStepSeconds = 45;
    public const int MaxRelativeTarget = 10;
    /// <summary>The wait before retrying a device that could not be restored.</summary>
    public static readonly TimeSpan RestoreRetry = TimeSpan.FromSeconds(60);
    public const int MaxCooldownMinutes = 24 * 60;
    public const int MaxRunsPerHour = 60;
    public const int MaxPriority = 100;
    public const int MaxHoldSeconds = 24 * 3600;
    public const int MaxManualHoldMinutes = 24 * 60;
    public const int MaxDeviceMinutes = 24 * 60;
    /// <summary>A scheduled time is taken only this soon after it passed; a longer outage skips it instead of firing late.</summary>
    public static readonly TimeSpan ScheduleGrace = TimeSpan.FromMinutes(10);
    /// <summary>A sent command that is not confirmed within this period counts as failed.</summary>
    public static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromMinutes(15);
}

public static class AutomationOperations
{
    public const string Power = "power";
    public const string Mode = "mode";
    public const string Target = "target";
    public const string Fan = "fan";
    public static readonly string[] All = [Power, Mode, Target, Fan];
}

/// <summary>Stable reason codes for skipped actions. The browser shows readable text for each.</summary>
public static class AutomationSkip
{
    public const string Stopped = "stopped";
    public const string DeviceMissing = "deviceMissing";
    public const string UnsupportedTarget = "unsupportedTarget";
    public const string NotAllowed = "automationNotAllowed";
    public const string UnsupportedOperation = "unsupportedOperation";
    public const string Offline = "deviceOffline";
    public const string WritesDisabled = "writesDisabled";
    public const string StaleData = "staleData";
    public const string StaleDeviceState = "staleDeviceState";
    public const string AlreadyInState = "alreadyInState";
    public const string ManualOverride = "manualOverride";
    public const string MinOnTime = "minOnTime";
    public const string MinOffTime = "minOffTime";
    public const string Cooldown = "cooldown";
    public const string MaxRunsPerHour = "maxRunsPerHour";
    public const string Conflict = "conflict";
    public const string Duplicate = "duplicate";
    public const string DispatchFailed = "dispatchFailed";
    public const string NotConfirmed = "notConfirmed";
    public const string ManualChange = "manualChange";
    public const string NoSnapshot = "noSnapshot";
    public const string RestoreNone = "restoreNone";
    public const string RestoreFailed = "restoreFailed";
    public const string NoBaseline = "noBaseline";
}

public static class AutomationRules
{
    /// <summary>Read-only equipment is never a target, even when someone sets allowAutomation on it.</summary>
    public static string? NeverTargetReason(string provider, string kind) => provider switch
    {
        "tuya" => "Smart Life / Tuya devices are read-only.",
        "growatt" => "Growatt inverters are read-only.",
        "daikin" when kind == nameof(DeviceKind.HeatPump) => "Daikin Altherma heat pumps are read-only.",
        "daikin" or "ewelink" => null,
        _ => "This device cannot be controlled.",
    };

    /// <summary>Validates everything that does not need the database. Devices and capabilities are checked against the property.</summary>
    public static IReadOnlyList<string> Validate(AutomationTrigger? trigger, IReadOnlyList<AutomationAction>? actions)
    {
        var errors = new List<string>();
        if (trigger is null || !Enum.IsDefined(trigger.Kind)) errors.Add("Choose a trigger: a condition, an incident or a schedule.");
        else
            switch (trigger.Kind)
            {
                case AutomationTriggerKind.Condition:
                    if (trigger.Condition is null) errors.Add("Add at least one condition.");
                    else errors.AddRange(AlertSignals.Validate(trigger.Condition));
                    if (trigger.HoldSeconds is < 0 or > AutomationLimits.MaxHoldSeconds || trigger.RecoverySeconds is < 0 or > AutomationLimits.MaxHoldSeconds)
                        errors.Add("The hold and recovery periods must be between 0 and 24 hours.");
                    if (trigger.IncidentFamily is not null || trigger.Schedule is not null) errors.Add("A condition trigger has no incident or schedule.");
                    break;
                case AutomationTriggerKind.Incident:
                    var family = trigger.IncidentFamily?.Trim().ToLowerInvariant();
                    if (family is null || !ValidFamily(family)) errors.Add("Choose the alert incident group that starts the rule.");
                    if (trigger.IncidentEdge is not { } edge || !Enum.IsDefined(edge)) errors.Add("Choose whether the rule runs when the incident opens or resolves.");
                    if (trigger.Condition is not null || trigger.Schedule is not null) errors.Add("An incident trigger has no condition or schedule.");
                    break;
                case AutomationTriggerKind.Schedule:
                    if (trigger.Schedule is not { } schedule || ParseTime(schedule.Time) is null)
                        errors.Add("Enter the time as HH:mm, for example 07:30.");
                    else if (schedule.Days is null || schedule.Days.Count == 0 || schedule.Days.Any(day => !Enum.IsDefined(day)) ||
                             schedule.Days.Distinct().Count() != schedule.Days.Count)
                        errors.Add("Choose at least one day of the week.");
                    if (trigger.Condition is not null || trigger.IncidentFamily is not null) errors.Add("A schedule trigger has no condition or incident.");
                    break;
            }

        if (actions is null || actions.Count == 0) errors.Add("Add at least one action.");
        else
        {
            if (actions.Count > AutomationLimits.MaxActions) errors.Add($"A rule can have at most {AutomationLimits.MaxActions} actions.");
            foreach (var action in actions)
            {
                if (action is null || action.DeviceId <= 0) { errors.Add("Each action needs a device."); continue; }
                if (!AutomationOperations.All.Contains(action.Operation)) errors.Add("Each action needs a supported operation.");
                else if (string.IsNullOrWhiteSpace(action.Value) || action.Value.Length > 32) errors.Add("Each action needs a value.");
                else if (action.Operation == AutomationOperations.Power && action.Value is not ("on" or "off"))
                    errors.Add("A power action switches on or off.");
                else if (action.Operation == AutomationOperations.Target && ParseNumber(action.Value) is null)
                    errors.Add("A target needs a number.");
                if (action.Relative && (action.Operation != AutomationOperations.Target || ParseNumber(action.Value) is not { } delta ||
                        delta == 0 || Math.Abs(delta) > AutomationLimits.MaxRelativeTarget))
                    errors.Add("A relative change applies to the target only, between -10 and 10 degrees.");
                if (!Enum.IsDefined(action.Restore)) errors.Add("Choose what happens to the action when the episode ends.");
                else if (action.Restore == RestoreMode.SetSpecific)
                {
                    if (string.IsNullOrWhiteSpace(action.RestoreValue) || action.RestoreValue.Length > 32 ||
                        action.Operation == AutomationOperations.Power && action.RestoreValue is not ("on" or "off") ||
                        action.Operation == AutomationOperations.Target && ParseNumber(action.RestoreValue) is null)
                        errors.Add("A specific restore needs a valid value for the same operation.");
                }
                else if (action.RestoreValue is not null) errors.Add("Only a specific restore takes a value.");
            }
            if (actions.Where(action => action is not null).GroupBy(action => (action.DeviceId, action.Operation)).Any(group => group.Count() > 1))
                errors.Add("A rule sets each operation of a device at most once.");
        }
        return errors;
    }

    /// <summary>
    /// The episode part of a rule: an end trigger (required for steps and restores), optional steps and the pause between restored devices.
    /// </summary>
    public static IReadOnlyList<string> ValidateEpisode(AutomationTrigger? end, IReadOnlyList<AutomationStep>? steps, int restoreStepSeconds,
        int baseActions)
    {
        var errors = new List<string>();
        if (end is null)
        {
            if (steps is { Count: > 0 }) errors.Add("Steps need an end trigger, which ends the episode and restores the devices.");
            return errors;
        }
        foreach (var error in Validate(end, [new AutomationAction(1, AutomationOperations.Power, "off")]))
            errors.Add("End trigger: " + error);
        if (restoreStepSeconds is < 5 or > 600) errors.Add("The pause between restored devices is between 5 seconds and 10 minutes.");
        if (steps is null) return errors;
        if (steps.Count > AutomationLimits.MaxSteps) errors.Add($"An episode can have at most {AutomationLimits.MaxSteps} steps.");
        var total = baseActions;
        foreach (var (step, index) in steps.Select((step, index) => (step, index + 1)))
        {
            if (step is null) { errors.Add("Each step needs a condition."); continue; }
            var label = string.IsNullOrWhiteSpace(step.Name) ? $"Step {index}" : step.Name.Trim();
            if (step.Name?.Length > 60) errors.Add($"{label}: the name can have at most 60 characters.");
            if (step.Condition is null) errors.Add($"{label} needs a condition.");
            else errors.AddRange(AlertSignals.Validate(step.Condition).Select(error => $"{label}: {error}"));
            if (step.HoldSeconds is < 0 or > AutomationLimits.MaxHoldSeconds) errors.Add($"{label}: the hold period is between 0 and 24 hours.");
            var actions = step.Actions ?? [];
            if (step.Enabled && actions.Count == 0) errors.Add($"{label} needs at least one action before it can be enabled.");
            if (actions.Count > 0)
                errors.AddRange(Validate(new AutomationTrigger(AutomationTriggerKind.Schedule, Schedule: new("00:00", [DayOfWeek.Monday])), actions)
                    .Select(error => $"{label}: {error}"));
            total += actions.Count;
        }
        if (total > 3 * AutomationLimits.MaxActions) errors.Add($"An episode can have at most {3 * AutomationLimits.MaxActions} actions in all.");
        return errors;
    }

    /// <summary>The device's current value for an operation, in the text form actions use.</summary>
    public static string? StateValue(AutomationDeviceState state, string operation) => operation switch
    {
        AutomationOperations.Power => state.Power,
        AutomationOperations.Mode => state.Mode,
        AutomationOperations.Target => state.Target?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
        AutomationOperations.Fan => state.Fan,
        _ => null,
    };

    /// <summary>
    /// The absolute action to send. A relative target adds its delta to <paramref name="baseline"/> (the episode's snapshot) or, without one,
    /// to the current target, rounded to the device's step and kept inside its range. Null with a skip reason when it cannot be resolved.
    /// </summary>
    public static (AutomationAction? Action, string? Skip) Resolve(AutomationTarget target, AutomationAction action, string? baseline = null)
    {
        if (!action.Relative) return (action, null);
        var basis = ParseNumber(baseline) ?? target.State.Target;
        if (basis is not { } current || ParseNumber(action.Value) is not { } delta) return (null, AutomationSkip.NoBaseline);
        var range = target.Capabilities.FirstOrDefault(item => item.Operation == AutomationOperations.Target)?.Range;
        if (range is null) return (null, AutomationSkip.UnsupportedOperation);
        var value = current + delta;
        value = range.Min + Math.Round((value - range.Min) / range.Step, MidpointRounding.AwayFromZero) * range.Step;
        value = Math.Clamp(value, range.Min, range.Max);
        return (action with { Value = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), Relative = false }, null);
    }

    /// <summary>A correlation family such as grid.outage, or rule:N for an alert rule without a family. automation.* is reserved.</summary>
    public static bool ValidFamily(string family) =>
        !family.StartsWith("automation.", StringComparison.Ordinal) &&
        (IncidentPlanner.ValidCorrelationKey(family) ||
         family.StartsWith("rule:", StringComparison.Ordinal) && long.TryParse(family[5..], System.Globalization.NumberStyles.None,
             System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0);

    /// <summary>Whether the device advertises the operation and value. Null when it does; otherwise the reason.</summary>
    public static string? CapabilityError(AutomationTarget target, AutomationAction action)
    {
        var capability = target.Capabilities.FirstOrDefault(item => item.Operation == action.Operation);
        if (capability is null) return $"{target.Name} does not support {action.Operation}.";
        // A relative target is checked against the range when it is resolved; here only that the device has a target range.
        if (action.Relative) return capability.Range is null ? $"{target.Name} has no adjustable target." : null;
        if (capability.Values.Contains(action.Value, StringComparer.Ordinal)) return null;
        if (capability.Range is { } range && ParseNumber(action.Value) is { } number && range.Allows(number)) return null;
        return capability.Range is { } allowed
            ? $"{target.Name} accepts {action.Operation} values from {allowed.Min} to {allowed.Max} in steps of {allowed.Step}."
            : $"{target.Name} does not accept {action.Operation} {action.Value}.";
    }

    public static TimeSpan? ParseTime(string? text) =>
        text is { Length: 5 } && text[2] == ':' && int.TryParse(text[..2], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var hours) && int.TryParse(text[3..], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var minutes) && hours is >= 0 and < 24 && minutes is >= 0 and < 60
            ? new TimeSpan(hours, minutes, 0) : null;

    public static decimal? ParseNumber(string? text) =>
        decimal.TryParse(text, System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Whether the device is already in the state the action asks for, so the action would change nothing.</summary>
    public static bool AlreadyInState(AutomationDeviceState state, AutomationAction action) => action.Operation switch
    {
        AutomationOperations.Power => state.Power == action.Value,
        AutomationOperations.Mode => state.Mode == action.Value,
        AutomationOperations.Target => state.Target is { } target && ParseNumber(action.Value) == target,
        AutomationOperations.Fan => state.Fan == action.Value,
        _ => false,
    };
}

public static class AutomationSchedules
{
    /// <summary>
    /// The most recent scheduled instant at or before <paramref name="now"/>, within the last eight days. A local time that does not
    /// exist (the spring-forward gap) runs at the first valid minute after the gap; a local time that occurs twice (fall back) runs once,
    /// at its first occurrence.
    /// </summary>
    public static DateTimeOffset? LatestOccurrence(AutomationSchedule schedule, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (AutomationRules.ParseTime(schedule.Time) is not { } time || schedule.Days is not { Count: > 0 }) return null;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        for (var back = 0; back <= 8; back++)
        {
            var date = today.AddDays(-back);
            if (!schedule.Days.Contains(date.DayOfWeek)) continue;
            var instant = Resolve(DateTime.SpecifyKind(date + time, DateTimeKind.Unspecified), zone);
            if (instant <= now) return instant;
        }
        return null;
    }

    public static DateTimeOffset Resolve(DateTime local, TimeZoneInfo zone)
    {
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 60) local = local.AddMinutes(1);
        if (zone.IsAmbiguousTime(local))
        {
            // The larger offset is the earlier instant (daylight time before the clocks go back).
            var offset = zone.GetAmbiguousTimeOffsets(local).Max();
            return new DateTimeOffset(local, offset);
        }
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    /// <summary>
    /// Whether a schedule fires now: the latest occurrence is newer than the last one taken and no older than the grace period.
    /// Without a stored slot (a new or re-enabled rule) nothing fires; the caller stores the occurrence as the baseline.
    /// </summary>
    public static bool ShouldFire(DateTimeOffset? occurrence, DateTimeOffset? lastSlot, DateTimeOffset now) =>
        occurrence is { } slot && lastSlot is { } last && slot > last && now - slot <= AutomationLimits.ScheduleGrace;
}

/// <summary>One action a fired rule wants to take in this cycle.</summary>
public sealed record AutomationCandidate(long RuleId, string RuleName, int Priority, int ActionIndex, AutomationAction Action,
    bool TriggerFresh);

/// <summary>Rule-level limits and how often the rule ran recently (simulated runs count, so a simulation predicts live behaviour).</summary>
public sealed record AutomationRuleLimits(int CooldownMinutes, int MaxRunsPerHour, DateTimeOffset? LastRunAt, int RunsLastHour);

public static class AutomationGuards
{
    /// <summary>Cooldown and hourly limit for a whole firing. Null when the rule may run.</summary>
    public static string? RuleSkip(AutomationRuleLimits limits, DateTimeOffset now)
    {
        if (limits.LastRunAt is { } last && limits.CooldownMinutes > 0 && now - last < TimeSpan.FromMinutes(limits.CooldownMinutes))
            return AutomationSkip.Cooldown;
        if (limits.MaxRunsPerHour > 0 && limits.RunsLastHour >= limits.MaxRunsPerHour) return AutomationSkip.MaxRunsPerHour;
        return null;
    }

    /// <summary>
    /// The checks every action passes before it may run, in simulation exactly as live, so a simulation predicts what live execution
    /// would do. Null when the action may run; otherwise a reason code from <see cref="AutomationSkip"/>.
    /// </summary>
    public static string? ActionSkip(AutomationCandidate candidate, AutomationTarget? target, int manualHoldMinutes, DateTimeOffset now)
    {
        if (target is null) return AutomationSkip.DeviceMissing;
        if (!target.Eligible || AutomationRules.NeverTargetReason(target.Provider, target.Kind) is not null) return AutomationSkip.UnsupportedTarget;
        if (!target.AllowAutomation) return AutomationSkip.NotAllowed;
        if (AutomationRules.CapabilityError(target, candidate.Action) is not null) return AutomationSkip.UnsupportedOperation;
        if (!target.Online) return AutomationSkip.Offline;
        if (!target.WritesEnabled) return AutomationSkip.WritesDisabled;
        if (!candidate.TriggerFresh) return AutomationSkip.StaleData;
        if (target.State.ObservedAt is not { } observed || observed > now + AlertLimits.FutureTolerance || now - observed > TimeSpan.FromMinutes(target.StateLifetimeMinutes))
            return AutomationSkip.StaleDeviceState;
        if (AutomationRules.AlreadyInState(target.State, candidate.Action)) return AutomationSkip.AlreadyInState;
        if (manualHoldMinutes > 0 && target.LastManualCommandAt is { } manual && now - manual < TimeSpan.FromMinutes(manualHoldMinutes))
            return AutomationSkip.ManualOverride;
        if (candidate.Action.Operation == AutomationOperations.Power && target.State.PowerSince is { } since)
        {
            if (candidate.Action.Value == "off" && target.State.Power == "on" && target.MinOnMinutes > 0 &&
                now - since < TimeSpan.FromMinutes(target.MinOnMinutes))
                return AutomationSkip.MinOnTime;
            if (candidate.Action.Value == "on" && target.State.Power == "off" && target.MinOffMinutes > 0 &&
                now - since < TimeSpan.FromMinutes(target.MinOffMinutes))
                return AutomationSkip.MinOffTime;
        }
        return null;
    }

    /// <summary>
    /// Several rules firing in one cycle for the same device: the highest priority wins (ties go to the older rule). Every action of a
    /// losing rule on that device is skipped, as a conflict when it wants something different and as a duplicate when it wants the same.
    /// Returns the skip reason per candidate; winners map to null.
    /// </summary>
    public static IReadOnlyDictionary<AutomationCandidate, (string Reason, long Winner)?> ResolveConflicts(IReadOnlyList<AutomationCandidate> candidates)
    {
        var result = candidates.ToDictionary(candidate => candidate, _ => ((string, long)?)null);
        foreach (var device in candidates.GroupBy(candidate => candidate.Action.DeviceId))
        {
            var winner = device.OrderByDescending(candidate => candidate.Priority).ThenBy(candidate => candidate.RuleId).First().RuleId;
            var wanted = device.Where(candidate => candidate.RuleId == winner).Select(candidate => (candidate.Action.Operation, candidate.Action.Value))
                .ToHashSet();
            foreach (var loser in device.Where(candidate => candidate.RuleId != winner))
            {
                var differs = device.Where(candidate => candidate.RuleId == loser.RuleId)
                    .Any(candidate => !wanted.Contains((candidate.Action.Operation, candidate.Action.Value)));
                result[loser] = (differs ? AutomationSkip.Conflict : AutomationSkip.Duplicate, winner);
            }
        }
        return result;
    }

    /// <summary>The mode actually used: live only when the rule asks for it, the property allows it and nothing is stopped.</summary>
    public static AutomationMode Effective(AutomationMode requested, bool propertyLive, bool stopped) =>
        requested == AutomationMode.Live && propertyLive && !stopped ? AutomationMode.Live : AutomationMode.Simulate;
}
