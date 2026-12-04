using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

public sealed record AutomationCycleResult(long PropertyId, int Runs, bool IncidentsChanged, IReadOnlyList<long> Notifications)
{
    public static AutomationCycleResult Empty(long property) => new(property, 0, false, []);
}

/// <summary>
/// Evaluates one property's enabled automation rules. Phase 1, under a per-property lock row, advances every trigger (start, end and steps)
/// and opens, ends or resumes episodes, so a firing is consumed exactly once even with concurrent evaluations or a restart. Phase 2 checks the
/// safeguards and either records what would have run (simulation) or sends through the provider control (live); an episode stores the state
/// before each change it makes. Phase 3 restores ending episodes one device at a time. All episode state lives in MySQL, so a restart resumes
/// an episode where it was. A stopped property is not evaluated at all.
/// </summary>
public sealed class AutomationEngine(Database database, TimeProvider clock, TelemetryHoldPolicy? holdPolicy = null)
{
    private readonly TelemetryHoldPolicy holds = holdPolicy ?? TelemetryHoldPolicy.Defaults();

    /// <summary>Properties with enabled automation rules, open episodes, or live commands still awaiting readback.</summary>
    public async Task<IReadOnlyList<long>> PropertiesDueAsync(CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        return (await db.QueryAsync<long>(Query("""
            SELECT p.id FROM properties p WHERE p.deleted_at_utc IS NULL AND (
                EXISTS (SELECT 1 FROM automation_rules r WHERE r.property_id = p.id AND r.enabled AND r.deleted_at_utc IS NULL) OR
                EXISTS (SELECT 1 FROM automation_episodes e WHERE e.property_id = p.id AND e.status <> 'closed') OR
                EXISTS (SELECT 1 FROM automation_runs u WHERE u.property_id = p.id AND u.result = 'sent' AND u.resolved_at_utc IS NULL))
            ORDER BY p.id
            """, ct))).ToArray();
    }

    public async Task<AutomationCycleResult> EvaluateAsync(long property, IReadOnlyList<IAutomationDeviceControl> controls, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var db = await database.OpenAsync(ct);
        var zoneId = await db.ExecuteScalarAsync<string?>(Query("SELECT time_zone FROM properties WHERE id = @property AND deleted_at_utc IS NULL", ct,
            new { property }));
        if (zoneId is null) return AutomationCycleResult.Empty(property);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found) ? found : TimeZoneInfo.Utc;
        IAutomationDeviceControl? Control(string provider) => controls.FirstOrDefault(control => control.Provider == provider);

        var advance = await AdvanceAsync(db, property, zone, now, ct);
        var notifications = new List<long>();
        var changed = false;
        var runs = 0;
        IReadOnlyDictionary<long, AutomationTarget>? targets = null;
        if (advance.Fires.Count > 0 || advance.Restores.Count > 0 || advance.Skips.Count > 0)
            targets = (await AutomationTargetReader.LoadAsync(db, null, property, controls, ct)).ToDictionary(target => target.DeviceId);
        if (advance.Skips.Count > 0)
        {
            // A start that the rule's gates held back (window, yield, back-off, cooldown) is recorded once, when the start condition fired.
            await using var tx = await db.BeginTransactionAsync(CancellationToken.None);
            foreach (var (fire, reason, detail) in advance.Skips)
            {
                var fireId = Guid.NewGuid().ToString("N");
                foreach (var (action, index) in fire.Actions.Select((action, index) => (action, index)))
                    await InsertRunAsync(db, tx, property, new AutomationRunRecord(fire, fireId, index, action,
                        targets!.TryGetValue(action.DeviceId, out var target) ? target.Name : $"Device {action.DeviceId}",
                        AutomationGuards.Effective(fire.Mode, advance.Settings.Live, advance.Settings.Stopped), AutomationResult.Skipped, reason, detail, null),
                        now, CancellationToken.None);
            }
            await tx.CommitAsync(CancellationToken.None);
            runs += advance.Skips.Sum(skip => skip.Fire.Actions.Count);
        }
        if (advance.Fires.Count > 0)
        {
            var limits = await LimitsAsync(db, advance.Fires.Select(fire => fire.RuleId).Distinct().ToArray(), now, ct);
            var cycle = new AutomationCycle(property, now, advance.Settings.Live, advance.Settings.Stopped, (int)advance.Settings.ManualHoldMinutes,
                advance.Fires.Select(fire => fire with { Limits = limits.TryGetValue(fire.RuleId, out var stored)
                    ? fire.Limits with { LastRunAt = stored.LastRun, RunsLastHour = stored.RunsLastHour } : fire.Limits }).ToArray(), targets!);
            var records = await AutomationExecutor.RunAsync(cycle, Control, ct);
            await using var tx = await db.BeginTransactionAsync(CancellationToken.None);
            foreach (var record in records) await InsertRunAsync(db, tx, property, record, now, CancellationToken.None);
            // Episodes remember the state before each change they make; the first value is kept on a repeated start.
            foreach (var record in records.Where(record => record.Fire.EpisodeId is not null && record.Applied))
                await SnapshotAsync(db, tx, property, record, now, CancellationToken.None);
            foreach (var start in records.Where(record => record.Fire.Phase == "start").GroupBy(record => record.Fire.EpisodeId!.Value))
            {
                var fire = start.First().Fire;
                var settings = await EpisodeSettingsAsync(db, tx, fire.RuleId, CancellationToken.None);
                var applied = start.Where(record => record.Applied).ToArray();
                if (applied.Length == 0)
                {
                    // Every start action was skipped (for example a manual command still has priority): the episode closes at once without an
                    // incident, and the rule tries again after its cooldown, at least 10 minutes later.
                    await db.ExecuteAsync(Query("""
                        UPDATE automation_episodes SET status = 'closed', closed_at_utc = @now, close_reason = 'notStarted',
                            effect_status = IF(effect_status IS NULL, NULL, 'skipped') WHERE id = @episode
                        """, CancellationToken.None, new { now = now.UtcDateTime, episode = start.Key }, tx));
                    continue;
                }
                notifications.AddRange(await AutomationIncidents.EpisodeStartedAsync(db, tx, property, fire.RuleId, fire.RuleName,
                    applied.FirstOrDefault()?.Mode ?? AutomationMode.Simulate, ChangeSummary(applied), settings.Notifications.OnStart, now, CancellationToken.None));
                changed = true;
            }
            foreach (var failed in records.Where(record => record.Mode == AutomationMode.Live && record.Result == AutomationResult.Failed))
            {
                notifications.AddRange(await AutomationIncidents.FailedAsync(db, tx, property, failed.Fire.RuleId, failed.Fire.RuleName, failed.DeviceName,
                    failed.Reason, now, CancellationToken.None));
                changed = true;
            }
            foreach (var rule in records.Where(record => record.Mode == AutomationMode.Live && record.Result == AutomationResult.Confirmed)
                         .Select(record => (record.Fire.RuleId, record.Fire.RuleName)).Distinct())
            {
                var resolved = await AutomationIncidents.RecoveredAsync(db, tx, property, rule.RuleId, rule.RuleName, now, CancellationToken.None);
                notifications.AddRange(resolved);
                changed |= resolved.Count > 0;
            }
            await tx.CommitAsync(CancellationToken.None);
            runs = records.Count;
        }
        foreach (var episode in advance.Restores)
        {
            var restored = await RestoreAsync(db, property, episode, targets!, Control, now, ct);
            runs += restored.Runs;
            changed |= restored.Changed;
            notifications.AddRange(restored.Notifications);
        }

        var followUp = await FollowUpAsync(db, property, controls, now, ct);
        notifications.AddRange(followUp.Notifications);
        notifications.AddRange(advance.Notifications);
        return new AutomationCycleResult(property, runs, changed || followUp.Changed || advance.Changed, notifications);
    }

    private sealed record Advance(List<AutomationFire> Fires, AutomationStore.SettingsRow Settings, List<long> Restores, bool Changed,
        List<(AutomationFire Fire, string Reason, string? Detail)> Skips, List<long> Notifications);

    private sealed record TriggerStep(StateUpdate Next, AutomationTriggerDetail? Fired, bool Fresh)
    {
        public bool Latched => Next.Phase is "active" or "recovering";
        public bool Holds => Latched && Next.Truth == "true";
    }

    /// <summary>The condition an effect watch reads: the sum of its signals, fresh within 15 minutes.</summary>
    internal static RuleCondition WatchCondition(EffectWatch watch) =>
        new("effect", watch.Signals, SignalAggregation.Sum, ConditionOperator.GreaterThan, 0, FreshnessSeconds: 900);

    /// <summary>Phase 1: advances every trigger under the property lock, opens, ends and resumes episodes, and returns what fired.</summary>
    private async Task<Advance> AdvanceAsync(MySqlConnection db, long property, TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecuteAsync(Query("INSERT IGNORE INTO automation_evaluation_locks (property_id) SELECT id FROM properties WHERE id = @property", ct,
            new { property }));
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteScalarAsync<long?>(Query("SELECT property_id FROM automation_evaluation_locks WHERE property_id = @property FOR UPDATE", ct,
            new { property }, tx));
        var settings = await AutomationStore.SettingsAsync(db, tx, property, ct);
        var fires = new List<AutomationFire>();
        var restores = new List<long>();
        var skips = new List<(AutomationFire Fire, string Reason, string? Detail)>();
        var advanceNotifications = new List<long>();
        var changed = false;
        if (settings.Stopped)
        {
            await tx.CommitAsync(ct);
            return new(fires, settings, restores, false, skips, advanceNotifications);
        }
        var rules = (await db.QueryAsync<AutomationStore.RuleRow>(Query(AutomationStore.SelectRules +
            " WHERE r.property_id = @property AND r.enabled AND r.deleted_at_utc IS NULL ORDER BY r.priority DESC, r.id", ct, new { property }, tx)))
            .Select(row => (Row: row, Input: row.Input())).ToArray();
        var states = (await db.QueryAsync<StateRow>(Query("""
            SELECT rule_id AS RuleId, trigger_key AS TriggerKey, revision AS Revision, phase AS Phase, true_since_utc AS TrueSince,
                   false_since_utc AS FalseSince, active_since_utc AS ActiveSince, inputs_observed_at_utc AS InputsObservedAt,
                   schedule_slot_utc AS ScheduleSlot, incident_event_id AS IncidentEventId, last_fired_at_utc AS LastFiredAt
            FROM automation_rule_state WHERE property_id = @property FOR UPDATE
            """, ct, new { property }, tx))).ToDictionary(row => (row.RuleId, row.TriggerKey));
        var episodes = (await db.QueryAsync<EpisodeRow>(Query("""
            SELECT id AS Id, rule_id AS RuleId, mode AS Mode, status AS Status, started_at_utc AS StartedAt, fired_steps AS FiredSteps,
                   close_reason AS CloseReason, effect_status AS EffectStatus, effect_due_at_utc AS EffectDueAt, effect_baseline AS EffectBaseline
            FROM automation_episodes WHERE property_id = @property AND status <> 'closed' FOR UPDATE
            """, ct, new { property }, tx))).ToDictionary(row => row.RuleId);
        // The latest closed episode of each rule, for its cooldown and the back-off after a failed effect check.
        var closed = (await db.QueryAsync<ClosedRow>(Query("""
            SELECT e.rule_id AS RuleId, e.closed_at_utc AS ClosedAt, e.end_detected_at_utc AS EndDetectedAt, e.close_reason AS CloseReason
            FROM automation_episodes e JOIN (SELECT rule_id, MAX(id) AS id FROM automation_episodes WHERE property_id = @property AND status = 'closed'
                GROUP BY rule_id) last ON last.id = e.id
            """, ct, new { property }, tx))).ToDictionary(row => row.RuleId);
        var codes = rules.ToDictionary(rule => rule.Row.Id, rule => rule.Row.TemplateCode);
        var open = episodes.Keys.ToHashSet();
        var conditions = rules.SelectMany(rule => Triggers(rule.Input).Select(item => item.Trigger.Condition))
            .OfType<RuleGroup>().SelectMany(AlertSignals.Conditions)
            .Concat(rules.SelectMany(rule => rule.Input.Actions).Select(action => action.Check).OfType<AutomationEffectCheck>()
                .SelectMany(check => check.Watches).Select(WatchCondition)).ToArray();
        var read = conditions.Length == 0 ? null : await AlertSignalReader.LoadAsync(db, tx, property, holds, conditions, now, ct);

        foreach (var (row, input) in rules)
        {
            var start = await TriggerAsync(row, "start", input.Trigger);
            if (input.EndTrigger is null)
            {
                if (start.Fired is not null) fires.Add(Fire(row, input, input.Trigger, start, "single", 0, input.Actions, null, null, input.Mode));
                continue;
            }
            var end = await TriggerAsync(row, "end", input.EndTrigger);
            var steps = new List<(int Number, AutomationStep Step, TriggerStep State)>();
            foreach (var (step, index) in (input.Steps ?? []).Select((step, index) => (step, index + 1)))
                if (step.Enabled && step.Actions.Count > 0)
                    steps.Add((index, step, await TriggerAsync(row, $"step:{index}", StepTrigger(step))));
            episodes.TryGetValue(row.Id, out var episode);
            var yieldsTo = open.FirstOrDefault(other => other != row.Id && AutomationRules.YieldsTo(input.Options, other, codes.GetValueOrDefault(other)));
            if (episode is null)
            {
                // While the start condition keeps holding on fresh data, an episode can open again once its gates allow it (after the
                // cooldown or the back-off, inside the window, with no episode it yields to).
                var reopen = start.Fired is null && start.Holds && start.Fresh;
                if (start.Fired is null && !reopen) continue;
                var gate = Gate(row, input, yieldsTo);
                if (gate is { } held)
                {
                    if (start.Fired is not null)
                        skips.Add((Fire(row, input, input.Trigger, start, "start", 0, input.Actions, null, null, input.Mode), held.Reason, held.Detail));
                    continue;
                }
                var opened = start.Fired ?? new AutomationTriggerDetail("Conditions hold", null, start.Next.InputsObservedAt);
                start = start with { Fired = opened };
                var mode = AutomationGuards.Effective(input.Mode, settings.Live, false);
                var effect = await EffectPlanAsync(input, now);
                await db.ExecuteAsync(Query("""
                    INSERT INTO automation_episodes (property_id, rule_id, rule_name, mode, status, started_at_utc, start_detail, effect_status,
                        effect_due_at_utc, effect_baseline, load_watts)
                    VALUES (@property, @rule, @name, @mode, 'active', @now, @detail, @effectStatus, @effectDue, @effectBaseline, @load)
                    """, ct, new { property, rule = row.Id, name = Truncate(row.Name, 120), mode = AutomationStore.ModeName(mode), now = now.UtcDateTime,
                        detail = AlertJson.Write(opened), effectStatus = effect.Baselines.Count > 0 ? "pending" : null,
                        effectDue = effect.Baselines.Count > 0 ? effect.DueAt.UtcDateTime : (DateTime?)null,
                        effectBaseline = effect.Baselines.Count > 0 ? AlertJson.Write(effect.Baselines) : null, load = effect.LoadWatts }, tx));
                var id = await db.ExecuteScalarAsync<long>(Query("SELECT LAST_INSERT_ID()", ct, transaction: tx));
                open.Add(row.Id);
                var episodeMode = mode == AutomationMode.Simulate ? AutomationMode.Simulate : input.Mode;
                fires.Add(Fire(row, input, input.Trigger, start, "start", 0, input.Actions, id, null, episodeMode));
                // A step whose condition already holds when the episode starts fires with it.
                var fired = steps.Where(step => step.State.Latched).ToArray();
                foreach (var step in fired)
                    fires.Add(Fire(row, input, StepTrigger(step.Step), step.State with { Fired = new($"Step “{step.Step.Name}”") }, "step", step.Number,
                        step.Step.Actions, id, null, episodeMode));
                if (fired.Length > 0) await SetStepsAsync(id, fired.Select(step => step.Number));
                changed = true;
                continue;
            }

            var snapshots = await SnapshotsAsync(episode.Id);
            var baselines = snapshots.Where(item => item.Before is not null).ToDictionary(item => (item.Device, item.Operation), item => item.Before!);
            var appliedAt = snapshots.ToDictionary(item => (item.Device, item.Operation), item => Utc(item.AppliedAt));
            var ruleMode = episode.Mode == "simulate" ? AutomationMode.Simulate : input.Mode;
            var firedSteps = episode.FiredSteps.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
            if (episode.Status == "active")
            {
                // A rule it yields to opened an episode: end now; that rule takes over the devices this one changed.
                if (yieldsTo != 0)
                {
                    await EndAsync(episode.Id, "yielded");
                    continue;
                }
                if (episode.EffectStatus == "pending" && episode.EffectDueAt is { } due && now >= Utc(due))
                {
                    var outcome = EffectOutcomeFor(episode, snapshots, now);
                    if (outcome is { } checkedEffect)
                    {
                        await db.ExecuteAsync(Query("UPDATE automation_episodes SET effect_status = @status, effect_detail = @detail WHERE id = @Id", ct,
                            new { status = checkedEffect.Status, detail = Truncate(checkedEffect.Detail, 300), episode.Id }, tx));
                        changed = true;
                        if (checkedEffect.Status == "failed")
                        {
                            await EffectFailedAsync(row, input, episode, snapshots, checkedEffect.Detail);
                            await EndAsync(episode.Id, "effectFailed");
                            continue;
                        }
                    }
                }
                var minimum = TimeSpan.FromMinutes(input.Options?.MinActiveMinutes ?? 0);
                var settled = now - Utc(episode.StartedAt) >= minimum;
                var ended = input.EndTrigger.Kind == AutomationTriggerKind.Condition
                    ? end.Latched && end.Next.ActiveSince is { } since && since >= Utc(episode.StartedAt)
                    : end.Fired is not null;
                var outside = !AutomationWindows.Inside(input.Options?.Window, now, zone, settings.Latitude, settings.Longitude);
                if ((ended || outside) && settled)
                {
                    await EndAsync(episode.Id, ended ? null : "window");
                    continue;
                }
                // The start condition cleared and came back before the end condition held: apply the actions again, same snapshot.
                if (start.Fired is not null)
                    fires.Add(Fire(row, input, input.Trigger, start, "reapply", 0, input.Actions, episode.Id, baselines, ruleMode, appliedAt));
                var dueSteps = steps.Where(step => step.State.Latched && !firedSteps.Contains(step.Number)).ToArray();
                foreach (var step in dueSteps)
                    fires.Add(Fire(row, input, StepTrigger(step.Step), step.State with { Fired = new($"Step “{step.Step.Name}”") }, "step", step.Number,
                        step.Step.Actions, episode.Id, baselines, ruleMode, appliedAt));
                if (dueSteps.Length > 0) await SetStepsAsync(episode.Id, firedSteps.Concat(dueSteps.Select(step => step.Number)));
                continue;
            }

            // Restoring. The start trigger again (the grid dropped once more): stop restoring, keep the first snapshot, shed the loads again.
            // An episode that ended because its effect check failed, it yielded or its window closed is not resumed.
            if (start.Fired is not null && yieldsTo == 0 && episode.CloseReason is null)
            {
                await db.ExecuteAsync(Query("""
                    UPDATE automation_episodes SET status = 'active', end_detected_at_utc = NULL, restore_next_at_utc = NULL,
                        interruptions = interruptions + 1 WHERE id = @Id
                    """, ct, new { episode.Id }, tx));
                await db.ExecuteAsync(Query("""
                    UPDATE automation_snapshots SET status = 'applied', attempts = 0, next_attempt_at_utc = NULL, command_id = NULL, reason = NULL
                    WHERE episode_id = @Id AND status IN ('restoring', 'retry')
                    """, ct, new { episode.Id }, tx));
                fires.Add(Fire(row, input, input.Trigger, start, "reapply", 0, input.Actions, episode.Id, baselines, ruleMode, appliedAt));
                foreach (var step in (input.Steps ?? []).Select((step, index) => (Step: step, Number: index + 1))
                             .Where(step => firedSteps.Contains(step.Number) && step.Step.Actions.Count > 0))
                    fires.Add(Fire(row, input, StepTrigger(step.Step), start, "reapply", step.Number, step.Step.Actions, episode.Id, baselines, ruleMode,
                        appliedAt));
                changed = true;
            }
            else restores.Add(episode.Id);
        }

        // An episode of a rule that was disabled or deleted ends now, so the devices it changed come back.
        var enabled = rules.Select(rule => rule.Row.Id).ToHashSet();
        foreach (var orphan in episodes.Values.Where(episode => !enabled.Contains(episode.RuleId)))
        {
            if (orphan.Status == "active")
            {
                await db.ExecuteAsync(Query("""
                    UPDATE automation_episodes SET status = 'restoring', end_detected_at_utc = @now, restore_next_at_utc = @now,
                        close_reason = 'ruleDisabled' WHERE id = @Id
                    """, ct, new { now = now.UtcDateTime, orphan.Id }, tx));
                changed = true;
            }
            restores.Add(orphan.Id);
        }
        await db.ExecuteAsync(Query("UPDATE automation_evaluation_locks SET last_evaluated_at_utc = @now WHERE property_id = @property", ct,
            new { now = now.UtcDateTime, property }, tx));
        await tx.CommitAsync(ct);
        return new(fires, settings, restores, changed, skips, advanceNotifications);

        async Task EndAsync(long episodeId, string? reason)
        {
            await db.ExecuteAsync(Query("""
                UPDATE automation_episodes SET status = 'restoring', end_detected_at_utc = @now, restore_next_at_utc = @now,
                    close_reason = COALESCE(@reason, close_reason) WHERE id = @episodeId
                """, ct, new { now = now.UtcDateTime, reason, episodeId }, tx));
            restores.Add(episodeId);
            changed = true;
        }

        // Why a new episode may not open now, or null. Readable details go to the run history.
        (string Reason, string? Detail)? Gate(AutomationStore.RuleRow row, AutomationRuleInput input, long yieldsTo)
        {
            var options = input.Options;
            if (!AutomationWindows.Inside(options?.Window, now, zone, settings.Latitude, settings.Longitude))
            {
                var (from, to, sun) = AutomationWindows.For(options!.Window!, now, zone, settings.Latitude, settings.Longitude);
                return (AutomationSkip.OutsideWindow, $"{(sun ? "Прозорец по слънцето" : "Прозорец")} {TimeZoneInfo.ConvertTime(from, zone):HH:mm}–{TimeZoneInfo.ConvertTime(to, zone):HH:mm}");
            }
            if (yieldsTo != 0)
                return (AutomationSkip.Yielded, rules.FirstOrDefault(rule => rule.Row.Id == yieldsTo).Row?.Name is { } name ? $"Активен епизод „{name}“" : null);
            if (closed.TryGetValue(row.Id, out var last))
            {
                if (last.CloseReason == "effectFailed" && options?.EffectBackoffMinutes is > 0 and var backoff && last.EndDetectedAt is { } failedAt &&
                    now - Utc(failedAt) < TimeSpan.FromMinutes(backoff))
                    return (AutomationSkip.Backoff, $"Изчакване {backoff} мин след неуспешна проверка на ефекта");
                var wait = last.CloseReason == "notStarted" ? Math.Max(input.CooldownMinutes, 10) : input.CooldownMinutes;
                if (wait > 0 && last.ClosedAt is { } closedAt && now - Utc(closedAt) < TimeSpan.FromMinutes(wait))
                    return (AutomationSkip.Cooldown, $"Cooldown of {wait} min");
            }
            return null;
        }

        // Before an episode starts: each effect check's watches with their current sums and limits, and the load power.
        async Task<(List<EffectBaseline> Baselines, DateTimeOffset DueAt, double? LoadWatts)> EffectPlanAsync(AutomationRuleInput input, DateTimeOffset at)
        {
            var baselinesPlan = new List<EffectBaseline>();
            var delay = 0;
            double? load = null;
            foreach (var (action, index) in input.Actions.Select((action, index) => (action, index)))
            {
                if (action is not { Operation: AutomationOperations.Power, Value: "on" }) continue;
                var power = await DevicePowerAsync(db, tx, action.DeviceId, at, ct) ?? action.Check?.FallbackPowerWatts;
                if (power is { } watts) load = (load ?? 0) + watts;
                if (action.Check is not { } check) continue;
                delay = Math.Max(delay, check.DelaySeconds);
                foreach (var watch in check.Watches)
                {
                    var reading = WatchReading(read!, watch, at);
                    baselinesPlan.Add(new EffectBaseline(index, action.DeviceId, watch.Label, watch.Signals, watch.Direction, reading.Sum,
                        EffectChecks.Limit(watch, power ?? check.FallbackPowerWatts), Telemetry.Unit(watch.Signals[0].Metric!.Value)));
                }
            }
            return (baselinesPlan, at + TimeSpan.FromSeconds(delay), load);
        }

        (string Status, string Detail)? EffectOutcomeFor(EpisodeRow episode, IReadOnlyList<SnapshotRef> snapshots, DateTimeOffset at)
        {
            var plan = AlertJson.Read<EffectBaseline[]>(episode.EffectBaseline) ?? [];
            var device = plan.FirstOrDefault()?.DeviceId;
            var applied = snapshots.FirstOrDefault(item => item.Device == device && item.Operation == AutomationOperations.Power);
            if (plan.Length == 0 || applied is null) return ("skipped", "Действието не беше изпълнено, затова няма какво да се провери.");
            var (outcome, detail) = EffectChecks.Evaluate(plan, baseline => WatchReading(read!, new EffectWatch(baseline.Label, baseline.Signals,
                baseline.Direction, baseline.Limit), at), Utc(applied.AppliedAt), Utc(episode.EffectDueAt!.Value), at);
            return outcome switch
            {
                EffectOutcome.Passed => ("passed", detail),
                EffectOutcome.Failed => ("failed", detail),
                _ => null,
            };
        }

        // The failed check is recorded in the run history and reported; the episode then restores its changes.
        async Task EffectFailedAsync(AutomationStore.RuleRow row, AutomationRuleInput input, EpisodeRow episode, IReadOnlyList<SnapshotRef> snapshots,
            string detail)
        {
            var mode = episode.Mode == "live" ? "live" : "simulate";
            var fireId = Guid.NewGuid().ToString("N");
            foreach (var item in snapshots.Where(item => item.Operation == AutomationOperations.Power).Take(AutomationLimits.MaxActions))
                await db.ExecuteAsync(Query("""
                    INSERT INTO automation_runs (property_id, rule_id, rule_revision, rule_name, fire_id, occurred_at_utc, trigger_kind, trigger_detail,
                        action_index, device_id, device_name, operation, value, mode, result, reason, reason_detail, command_id, resolved_at_utc, episode_id, phase)
                    VALUES (@property, @rule, @revision, @name, @fireId, @now, @kind, @triggerDetail, 0, @Device, @DeviceName, @Operation, @Applied, @mode,
                        'skipped', @reason, @detail, NULL, @now, @episodeId, 'check')
                    """, ct, new
                {
                    property, rule = row.Id, revision = row.Revision, name = Truncate(row.Name, 120), fireId, now = now.UtcDateTime,
                    kind = Lower(input.Trigger.Kind.ToString()), triggerDetail = AlertJson.Write(new AutomationTriggerDetail("Effect check")), item.Device,
                    item.DeviceName, item.Operation, item.Applied, mode, reason = AutomationSkip.EffectCheckFailed, detail = Truncate(detail, 300),
                    episodeId = episode.Id,
                }, tx));
            var policy = input.Notifications ?? new EpisodeNotifications();
            advanceNotifications.AddRange(await AutomationIncidents.EffectFailedAsync(db, tx, property, row.Id, row.Name, detail,
                input.Options?.EffectBackoffMinutes ?? 0, policy.OnProblem, now, ct));
        }

        async Task<TriggerStep> TriggerAsync(AutomationStore.RuleRow row, string key, AutomationTrigger trigger)
        {
            states.TryGetValue((row.Id, key), out var stored);
            var next = new StateUpdate(stored?.Phase ?? "inactive", "unknown", Utc(stored?.TrueSince), Utc(stored?.FalseSince), Utc(stored?.ActiveSince),
                Utc(stored?.InputsObservedAt), Utc(stored?.ScheduleSlot), stored?.IncidentEventId, Utc(stored?.LastFiredAt), null);
            AutomationTriggerDetail? fired = null;
            var fresh = true;
            switch (trigger.Kind)
            {
                case AutomationTriggerKind.Condition:
                {
                    var runtime = stored is null ? RuleRuntime.Initial : new RuleRuntime(Enum.Parse<RulePhase>(stored.Phase, true), Utc(stored.TrueSince),
                        Utc(stored.FalseSince), Utc(stored.ActiveSince), Utc(stored.InputsObservedAt));
                    var evaluation = RuleEvaluator.Evaluate(trigger.Condition!, read!, now, runtime.Latched);
                    var (state, transition) = RuleStateMachine.Step(runtime, evaluation.Result, evaluation.NewestObservation, now,
                        TimeSpan.FromSeconds(trigger.HoldSeconds), TimeSpan.FromSeconds(trigger.RecoverySeconds));
                    next = next with
                    {
                        Phase = Lower(state.Phase.ToString()), Truth = Lower(evaluation.Result.ToString()), TrueSince = state.TrueSince, FalseSince = state.FalseSince,
                        ActiveSince = state.ActiveSince, InputsObservedAt = state.InputsObservedAt, Evidence = AlertJson.Write(evaluation.Conditions),
                    };
                    // Any stale, missing or invalid input blocks the action, even when an OR group became true through another signal.
                    fresh = evaluation.Conditions.SelectMany(condition => condition.Signals).All(signal => signal.Quality == SignalQuality.Fresh);
                    if (transition == RuleTransition.Activated)
                        fired = new AutomationTriggerDetail("Conditions held", evaluation.Conditions, evaluation.NewestObservation);
                    break;
                }
                case AutomationTriggerKind.Incident:
                {
                    var events = await IncidentEventsAsync(db, tx, property, trigger.IncidentFamily!, trigger.IncidentEdge ?? IncidentEdge.Opened,
                        stored?.IncidentEventId, ct);
                    var latest = events.Count == 0 ? null : events[^1];
                    if (stored?.IncidentEventId is null)
                        // A new rule starts after the incidents that already happened; it never acts on history.
                        next = next with { IncidentEventId = await LatestEventIdAsync(db, tx, property, ct) };
                    else if (latest is not null)
                    {
                        next = next with { IncidentEventId = latest.Id };
                        fired = new AutomationTriggerDetail($"Incident “{latest.Title}” {(trigger.IncidentEdge == IncidentEdge.Resolved ? "resolved" : "opened")}",
                            At: Utc(latest.OccurredAt), IncidentId: latest.IncidentId);
                    }
                    break;
                }
                case AutomationTriggerKind.Schedule:
                {
                    var occurrence = AutomationSchedules.LatestOccurrence(trigger.Schedule!, zone, now);
                    if (AutomationSchedules.ShouldFire(occurrence, next.ScheduleSlot, now))
                        fired = new AutomationTriggerDetail($"Scheduled for {trigger.Schedule!.Time}", At: occurrence);
                    // A new rule, or a slot missed for longer than the grace period, is taken without firing.
                    if (occurrence is { } slot && (next.ScheduleSlot is null || slot > next.ScheduleSlot)) next = next with { ScheduleSlot = slot };
                    break;
                }
            }
            if (fired is not null) next = next with { LastFiredAt = now };
            await db.ExecuteAsync(Query("""
                INSERT INTO automation_rule_state (rule_id, trigger_key, property_id, revision, phase, truth, true_since_utc, false_since_utc,
                    active_since_utc, inputs_observed_at_utc, schedule_slot_utc, incident_event_id, last_evaluated_at_utc, last_fired_at_utc, evidence)
                VALUES (@rule, @key, @property, @revision, @Phase, @Truth, @trueSince, @falseSince, @activeSince, @observed, @slot, @IncidentEventId, @now,
                    @fired, @Evidence) AS incoming
                ON DUPLICATE KEY UPDATE revision = incoming.revision, phase = incoming.phase, truth = incoming.truth,
                    true_since_utc = incoming.true_since_utc, false_since_utc = incoming.false_since_utc, active_since_utc = incoming.active_since_utc,
                    inputs_observed_at_utc = incoming.inputs_observed_at_utc, schedule_slot_utc = incoming.schedule_slot_utc,
                    incident_event_id = incoming.incident_event_id, last_evaluated_at_utc = incoming.last_evaluated_at_utc,
                    last_fired_at_utc = incoming.last_fired_at_utc, evidence = incoming.evidence
                """, ct, new
            {
                rule = row.Id, key, property, revision = row.Revision, next.Phase, next.Truth, trueSince = next.TrueSince?.UtcDateTime,
                falseSince = next.FalseSince?.UtcDateTime, activeSince = next.ActiveSince?.UtcDateTime, observed = next.InputsObservedAt?.UtcDateTime,
                slot = next.ScheduleSlot?.UtcDateTime, next.IncidentEventId, now = now.UtcDateTime, fired = next.LastFiredAt?.UtcDateTime, next.Evidence,
            }, tx));
            return new TriggerStep(next, fired, fresh);
        }

        Task SetStepsAsync(long episode, IEnumerable<int> numbers) => db.ExecuteAsync(Query(
            "UPDATE automation_episodes SET fired_steps = @steps WHERE id = @episode", ct,
            new { episode, steps = string.Join(",", numbers.Distinct().Order()) }, tx));

        async Task<IReadOnlyList<SnapshotRef>> SnapshotsAsync(long episode) =>
            (await db.QueryAsync<SnapshotRef>(Query("""
                SELECT device_id AS Device, device_name AS DeviceName, operation AS Operation, before_value AS `Before`, applied_value AS Applied,
                       applied_at_utc AS AppliedAt, status AS Status
                FROM automation_snapshots WHERE episode_id = @episode
                """, ct, new { episode }, tx))).ToArray();
    }

    private static IEnumerable<(string Key, AutomationTrigger Trigger)> Triggers(AutomationRuleInput input)
    {
        yield return ("start", input.Trigger);
        if (input.EndTrigger is null) yield break;
        yield return ("end", input.EndTrigger);
        foreach (var (step, index) in (input.Steps ?? []).Select((step, index) => (step, index + 1)))
            if (step.Enabled) yield return ($"step:{index}", StepTrigger(step));
    }

    /// <summary>A step is a condition trigger with its own hold period; it recovers after a minute below its threshold.</summary>
    private static AutomationTrigger StepTrigger(AutomationStep step) =>
        new(AutomationTriggerKind.Condition, step.Condition, step.HoldSeconds, RecoverySeconds: 60);

    private static AutomationFire Fire(AutomationStore.RuleRow row, AutomationRuleInput input, AutomationTrigger trigger, TriggerStep step, string phase,
        int stage, IReadOnlyList<AutomationAction> actions, long? episode, IReadOnlyDictionary<(long, string), string>? baselines, AutomationMode mode,
        IReadOnlyDictionary<(long, string), DateTimeOffset>? appliedAt = null) =>
        new(row.Id, row.Revision, row.Name, input.Priority, mode, trigger.Kind, step.Fired ?? new("Conditions held"), step.Fresh, actions,
            // Episode rules keep their cooldown between episodes (checked when an episode opens); only single rules use it per firing.
            new AutomationRuleLimits(input.EndTrigger is null ? input.CooldownMinutes : 0, input.MaxRunsPerHour, null, 0), phase, stage, episode, baselines,
            appliedAt);

    /// <summary>The current sum of a watch's signals and its oldest reading; no sum when any reading is unavailable, missing, stale or invalid.</summary>
    private static EffectReading WatchReading(Func<RuleCondition, SignalRef, SignalReading> read, EffectWatch watch, DateTimeOffset now)
    {
        var condition = WatchCondition(watch);
        double sum = 0;
        DateTimeOffset? oldest = null;
        foreach (var signal in watch.Signals)
        {
            var reading = read(condition, signal);
            if (reading.Unavailable is not null || reading.ObservedAt is not { } observed || reading.Number is not { } number || !double.IsFinite(number) ||
                observed > now + AlertLimits.FutureTolerance || now - observed > TimeSpan.FromSeconds(condition.FreshnessSeconds))
                return new EffectReading(null, null);
            sum += number;
            if (oldest is null || observed < oldest) oldest = observed;
        }
        return new EffectReading(sum, oldest);
    }

    /// <summary>The device's power while on: its latest active power reading of at least 50 W in the last 30 days.</summary>
    internal static Task<double?> DevicePowerAsync(MySqlConnection db, MySqlTransaction? tx, long device, DateTimeOffset now, CancellationToken ct) =>
        db.ExecuteScalarAsync<double?>(Query("""
            SELECT s.numeric_value FROM telemetry_samples s JOIN telemetry_series ts ON ts.id = s.series_id
            JOIN device_endpoints e ON e.id = ts.endpoint_id
            WHERE e.device_id = @device AND ts.metric = 'ActivePower' AND s.numeric_value >= 50 AND s.observed_at_utc >= @since
              AND s.observed_at_utc <= @now
            ORDER BY s.observed_at_utc DESC LIMIT 1
            """, ct, new { device, since = (now - TimeSpan.FromDays(30)).UtcDateTime, now = now.UtcDateTime }, tx));

    /// <summary>
    /// Phase 3: one restore step for an ending episode, under the property lock so concurrent evaluations never restore a device twice.
    /// Restores are live only when the episode started live and live execution is still allowed; otherwise they are simulated.
    /// </summary>
    private static async Task<(int Runs, bool Changed, List<long> Notifications)> RestoreAsync(MySqlConnection db, long property, long episodeId,
        IReadOnlyDictionary<long, AutomationTarget> targets, Func<string, IAutomationDeviceControl?> controls, DateTimeOffset now, CancellationToken ct)
    {
        var notifications = new List<long>();
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteScalarAsync<long?>(Query("SELECT property_id FROM automation_evaluation_locks WHERE property_id = @property FOR UPDATE", ct,
            new { property }, tx));
        var episode = await db.QuerySingleOrDefaultAsync<RestoringRow>(Query("""
            SELECT e.id AS Id, e.rule_id AS RuleId, e.rule_name AS RuleName, e.mode AS Mode, e.status AS Status, e.restore_next_at_utc AS NextAt,
                   r.mode AS RuleMode, r.revision AS Revision, CAST(r.restore_step_seconds AS SIGNED) AS StepSeconds,
                   r.episode_notifications AS Notifications, r.end_trigger AS EndTrigger
            FROM automation_episodes e JOIN automation_rules r ON r.id = e.rule_id WHERE e.id = @episodeId FOR UPDATE
            """, ct, new { episodeId }, tx));
        if (episode is not { Status: "restoring" })
        {
            await tx.CommitAsync(ct);
            return (0, false, notifications);
        }
        var settings = await AutomationStore.SettingsAsync(db, tx, property, ct);
        var entries = await EntriesAsync(db, tx, episodeId, ct);
        var live = episode.Mode == "live" && AutomationGuards.Effective(episode.RuleMode == "live" ? AutomationMode.Live : AutomationMode.Simulate,
            settings.Live, settings.Stopped) == AutomationMode.Live;
        var policy = AlertJson.Read<EpisodeNotifications>(episode.Notifications) ?? new EpisodeNotifications();
        var result = await AutomationRestorer.StepAsync(new RestoreContext(property, episode.RuleId, now, live ? AutomationMode.Live : AutomationMode.Simulate,
            (int)episode.StepSeconds, Utc(episode.NextAt), entries, targets), controls, ct);
        foreach (var update in result.Updates)
            await db.ExecuteAsync(Query("""
                UPDATE automation_snapshots SET status = @Status, reason = @Reason, attempts = @Attempts, next_attempt_at_utc = @next, command_id = @CommandId,
                    restored_value = COALESCE(@RestoredValue, restored_value), restored_at_utc = COALESCE(@restoredAt, restored_at_utc)
                WHERE id = @Id
                """, ct, new { update.Status, update.Reason, update.Attempts, next = update.NextAttemptAt?.UtcDateTime, update.CommandId,
                    update.RestoredValue, restoredAt = update.RestoredAt?.UtcDateTime, update.Id }, tx));
        var kind = (AlertJson.Read<AutomationTrigger>(episode.EndTrigger)?.Kind ?? AutomationTriggerKind.Condition).ToString();
        var fireId = Guid.NewGuid().ToString("N");
        foreach (var run in result.Runs)
            await db.ExecuteAsync(Query("""
                INSERT INTO automation_runs (property_id, rule_id, rule_revision, rule_name, fire_id, occurred_at_utc, trigger_kind, trigger_detail,
                    action_index, device_id, device_name, operation, value, mode, result, reason, reason_detail, command_id, resolved_at_utc, episode_id, phase)
                VALUES (@property, @rule, @revision, @name, @fireId, @now, @kind, @triggerDetail, 0, @DeviceId, @DeviceName, @Operation, @Value, @mode,
                    @result, @Reason, @Detail, @CommandId, @now, @episodeId, 'restore')
                """, ct, new
            {
                property, rule = episode.RuleId, revision = episode.Revision, name = episode.RuleName, fireId, now = now.UtcDateTime,
                kind = Lower(kind), triggerDetail = AlertJson.Write(new AutomationTriggerDetail("Episode ended")), run.DeviceId,
                DeviceName = Truncate(run.DeviceName, 160), run.Operation, run.Value, mode = AutomationStore.ModeName(run.Mode),
                result = AutomationStore.ResultName(run.Result), run.Reason, Detail = run.Detail is null ? null : Truncate(run.Detail, 300), run.CommandId,
                episodeId,
            }, tx));
        foreach (var device in result.Problems.Distinct())
            notifications.AddRange(await AutomationIncidents.EpisodeProblemAsync(db, tx, property, episode.RuleId, episode.RuleName, device, policy.OnProblem,
                now, ct));
        if (result.Done)
        {
            await db.ExecuteAsync(Query("""
                UPDATE automation_episodes SET status = 'closed', closed_at_utc = @now, restore_next_at_utc = NULL,
                    close_reason = COALESCE(close_reason, 'restored') WHERE id = @episodeId
                """, ct, new { now = now.UtcDateTime, episodeId }, tx));
            await db.ExecuteAsync(Query("UPDATE automation_snapshots SET consumed_at_utc = @now WHERE episode_id = @episodeId", ct,
                new { now = now.UtcDateTime, episodeId }, tx));
            notifications.AddRange(await AutomationIncidents.EpisodeClosedAsync(db, tx, property, episode.RuleId, episode.RuleName,
                RestoreSummary(await EntriesAsync(db, tx, episodeId, ct)), policy.OnEnd, now, ct));
        }
        else
            await db.ExecuteAsync(Query("UPDATE automation_episodes SET restore_next_at_utc = @next WHERE id = @episodeId", ct,
                new { next = result.NextAt?.UtcDateTime, episodeId }, tx));
        await tx.CommitAsync(ct);
        return (result.Runs.Count, result.Done || result.Problems.Count > 0, notifications);
    }

    internal static async Task<IReadOnlyList<SnapshotEntry>> EntriesAsync(MySqlConnection db, MySqlTransaction? tx, long episode, CancellationToken ct) =>
        (await db.QueryAsync<SnapshotRow>(Query("""
            SELECT id AS Id, device_id AS DeviceId, device_name AS DeviceName, operation AS Operation, CAST(stage AS SIGNED) AS Stage, sequence AS Sequence,
                   before_value AS `Before`, applied_value AS Applied, applied_at_utc AS AppliedAt, restore_mode AS Restore, restore_value AS RestoreValue,
                   status AS Status, CAST(attempts AS SIGNED) AS Attempts, next_attempt_at_utc AS NextAttemptAt, command_id AS CommandId,
                   reason AS Reason
            FROM automation_snapshots WHERE episode_id = @episode ORDER BY sequence
            """, ct, new { episode }, tx))).Select(row => new SnapshotEntry(row.Id, row.DeviceId, row.DeviceName, row.Operation, (int)row.Stage, row.Sequence,
            row.Before, row.Applied, Utc(row.AppliedAt), Enum.Parse<RestoreMode>(row.Restore, true), row.RestoreValue, row.Status, (int)row.Attempts,
            Utc(row.NextAttemptAt), row.CommandId, row.Reason)).ToArray();

    private static async Task SnapshotAsync(MySqlConnection db, MySqlTransaction tx, long property, AutomationRunRecord record, DateTimeOffset now,
        CancellationToken ct)
    {
        var episode = record.Fire.EpisodeId!.Value;
        var sequence = await db.ExecuteScalarAsync<int>(Query(
            "SELECT COALESCE(MAX(sequence), 0) + 1 FROM automation_snapshots WHERE episode_id = @episode", ct, new { episode }, tx));
        var before = record.Before;
        // Another open episode already changed this device (for example the surplus rule switched the boiler on and the grid outage rule now
        // switches it off): this episode takes the device over with that episode's value before, and the other episode leaves it alone.
        var owner = await db.QuerySingleOrDefaultAsync<(long Id, string? Before)?>(Query("""
            SELECT s.id, s.before_value FROM automation_snapshots s JOIN automation_episodes e ON e.id = s.episode_id
            WHERE e.property_id = @property AND e.status <> 'closed' AND s.episode_id <> @episode AND s.device_id = @device AND s.operation = @operation
              AND s.status IN ('applied', 'retry', 'restoring')
              AND NOT EXISTS (SELECT 1 FROM automation_snapshots mine WHERE mine.episode_id = @episode AND mine.device_id = @device
                              AND mine.operation = @operation)
            ORDER BY s.id LIMIT 1 FOR UPDATE
            """, ct, new { property, episode, device = record.Action.DeviceId, operation = record.Action.Operation }, tx));
        if (owner is { } previous)
        {
            before = previous.Before;
            await db.ExecuteAsync(Query("""
                UPDATE automation_snapshots SET status = 'kept', reason = @reason, next_attempt_at_utc = NULL WHERE id = @Id
                """, ct, new { reason = AutomationSkip.TakenOver, previous.Id }, tx));
        }
        await db.ExecuteAsync(Query("""
            INSERT INTO automation_snapshots (episode_id, property_id, rule_id, device_id, device_name, operation, stage, sequence, before_value,
                applied_value, applied_at_utc, restore_mode, restore_value, status)
            VALUES (@episode, @property, @rule, @device, @name, @operation, @stage, @sequence, @before, @applied, @now, @restore, @restoreValue, 'applied')
                AS incoming
            ON DUPLICATE KEY UPDATE applied_value = incoming.applied_value, applied_at_utc = incoming.applied_at_utc, status = 'applied',
                reason = NULL, attempts = 0, next_attempt_at_utc = NULL, command_id = NULL, restored_value = NULL, restored_at_utc = NULL
            """, ct, new
        {
            episode, property, rule = record.Fire.RuleId, device = record.Action.DeviceId, name = Truncate(record.DeviceName, 160),
            operation = record.Action.Operation, stage = record.Fire.Stage, sequence, before, applied = record.Action.Value,
            now = now.UtcDateTime, restore = Lower(record.Action.Restore.ToString()), restoreValue = record.Action.RestoreValue,
        }, tx));
    }

    private static async Task<(EpisodeNotifications Notifications, string? Label)> EpisodeSettingsAsync(MySqlConnection db, MySqlTransaction tx, long rule,
        CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<(string? Notifications, string? Label)>(Query(
            "SELECT episode_notifications, recovery_label FROM automation_rules WHERE id = @rule", ct, new { rule }, tx));
        return (AlertJson.Read<EpisodeNotifications>(row.Notifications) ?? new EpisodeNotifications(), row.Label);
    }

    /// <summary>“Изключени: Бойлер, Печка; променени: Климатик (вентилатор quiet)” from the changes an episode made.</summary>
    internal static string ChangeSummary(IEnumerable<AutomationRunRecord> applied)
    {
        var records = applied.ToArray();
        var off = records.Where(record => record.Action is { Operation: AutomationOperations.Power, Value: "off" }).Select(record => record.DeviceName).Distinct().ToArray();
        var other = records.Where(record => !(record.Action is { Operation: AutomationOperations.Power, Value: "off" }))
            .GroupBy(record => record.DeviceName).Select(group => $"{group.Key} ({string.Join(", ", group.Select(record => $"{record.Action.Operation} {record.Action.Value}"))})")
            .ToArray();
        var parts = new List<string>();
        if (off.Length > 0) parts.Add("изключени: " + string.Join(", ", off));
        if (other.Length > 0) parts.Add("променени: " + string.Join(", ", other));
        return parts.Count == 0 ? "Нищо не беше променено." : string.Join("; ", parts) + ".";
    }

    /// <summary>“Върнати: Бойлер; оставени: Печка; не са върнати: Климатик (ръчна промяна)” at the end of an episode.</summary>
    internal static string RestoreSummary(IReadOnlyList<SnapshotEntry> entries)
    {
        static string Names(IEnumerable<SnapshotEntry> items) => string.Join(", ", items.Select(entry => entry.DeviceName).Distinct());
        var parts = new List<string>();
        var restored = entries.Where(entry => entry.Status is SnapshotStatus.Restored or SnapshotStatus.WouldRestore).ToArray();
        if (restored.Length > 0) parts.Add((restored.All(entry => entry.Status == SnapshotStatus.WouldRestore) ? "щяха да се върнат: " : "върнати: ") + Names(restored));
        var kept = entries.Where(entry => entry.Status == SnapshotStatus.Kept).ToArray();
        if (kept.Length > 0) parts.Add("оставени: " + Names(kept));
        var not = entries.Where(entry => entry.Status is SnapshotStatus.NotRestored or SnapshotStatus.Failed).ToArray();
        if (not.Length > 0) parts.Add("не са върнати: " + string.Join(", ", not.Select(entry => $"{entry.DeviceName} ({entry.Reason})").Distinct()));
        return parts.Count == 0 ? "Нямаше какво да се връща." : char.ToUpperInvariant(parts[0][0]) + string.Join("; ", parts)[1..] + ".";
    }

    private static async Task<IReadOnlyList<IncidentEventRow>> IncidentEventsAsync(MySqlConnection db, MySqlTransaction tx, long property, string family,
        IncidentEdge edge, long? after, CancellationToken ct)
    {
        if (after is null) return [];
        return (await db.QueryAsync<IncidentEventRow>(Query("""
            SELECT e.id AS Id, e.incident_id AS IncidentId, e.occurred_at_utc AS OccurredAt, i.title AS Title
            FROM alert_incident_events e JOIN alert_incidents i ON i.id = e.incident_id
            WHERE e.property_id = @property AND i.correlation_key = @family AND e.kind = @kind AND e.id > @after
            ORDER BY e.id LIMIT 50
            """, ct, new { property, family, kind = edge == IncidentEdge.Resolved ? "resolved" : "opened", after }, tx))).ToArray();
    }

    private static async Task<long> LatestEventIdAsync(MySqlConnection db, MySqlTransaction tx, long property, CancellationToken ct) =>
        await db.ExecuteScalarAsync<long?>(Query("SELECT MAX(id) FROM alert_incident_events WHERE property_id = @property", ct, new { property }, tx)) ?? 0;

    /// <summary>When each rule last ran (simulated runs count) and how many firings ran in the last hour.</summary>
    private static async Task<Dictionary<long, (DateTimeOffset? LastRun, int RunsLastHour)>> LimitsAsync(MySqlConnection db, long[] rules,
        DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.QueryAsync<(long Rule, DateTime? LastRun, long Runs)>(Query("""
            SELECT rule_id, MAX(occurred_at_utc), COUNT(DISTINCT CASE WHEN occurred_at_utc >= @hour THEN fire_id END)
            FROM automation_runs WHERE rule_id IN @rules AND result IN ('would_run', 'sent', 'confirmed', 'failed') AND occurred_at_utc >= @since
              AND phase NOT IN ('restore', 'check')
            GROUP BY rule_id
            """, ct, new { rules, hour = (now - TimeSpan.FromHours(1)).UtcDateTime, since = (now - TimeSpan.FromDays(2)).UtcDateTime }));
        return rows.ToDictionary(row => row.Rule, row => (Utc(row.LastRun), (int)row.Runs));
    }

    private static Task InsertRunAsync(MySqlConnection db, MySqlTransaction tx, long property, AutomationRunRecord record, DateTimeOffset now,
        CancellationToken ct) =>
        db.ExecuteAsync(Query("""
            INSERT INTO automation_runs (property_id, rule_id, rule_revision, rule_name, fire_id, occurred_at_utc, trigger_kind, trigger_detail,
                action_index, device_id, device_name, operation, value, mode, result, reason, reason_detail, command_id, resolved_at_utc, episode_id, phase)
            VALUES (@property, @RuleId, @Revision, @RuleName, @FireId, @now, @kind, @detail, @ActionIndex, @DeviceId, @DeviceName, @Operation, @Value,
                @mode, @result, @Reason, @ReasonDetail, @CommandId, @resolved, @EpisodeId, @Phase)
            """, ct, new
        {
            property, record.Fire.RuleId, record.Fire.Revision, RuleName = Truncate(record.Fire.RuleName, 120), record.FireId, now = now.UtcDateTime,
            kind = Lower(record.Fire.TriggerKind.ToString()), detail = AlertJson.Write(record.Fire.Trigger), record.ActionIndex, record.Action.DeviceId,
            DeviceName = Truncate(record.DeviceName, 160), record.Action.Operation, record.Action.Value, mode = AutomationStore.ModeName(record.Mode),
            result = AutomationStore.ResultName(record.Result), record.Reason, ReasonDetail = record.ReasonDetail is null ? null : Truncate(record.ReasonDetail, 300),
            record.CommandId, resolved = record.Result == AutomationResult.Sent ? (DateTime?)null : now.UtcDateTime, record.Fire.EpisodeId,
            record.Fire.Phase,
        }, tx));

    /// <summary>
    /// Live commands awaiting readback: confirmed when the provider audit confirms them, failed when it reports a failure or nothing is
    /// confirmed within <see cref="AutomationLimits.ConfirmationTimeout"/>. A failure opens (or adds to) the rule's automation incident.
    /// </summary>
    private static async Task<(bool Changed, List<long> Notifications)> FollowUpAsync(MySqlConnection db, long property,
        IReadOnlyList<IAutomationDeviceControl> controls, DateTimeOffset now, CancellationToken ct)
    {
        var open = (await db.QueryAsync<OpenRun>(Query("""
            SELECT u.id AS Id, u.rule_id AS RuleId, u.rule_name AS RuleName, u.device_name AS DeviceName, u.command_id AS CommandId,
                   u.occurred_at_utc AS OccurredAt,
                   COALESCE((SELECT MIN(c.provider_code) FROM provider_bindings b JOIN integration_connections c ON c.id = b.connection_id
                             WHERE b.device_id = u.device_id), 'unknown') AS Provider
            FROM automation_runs u WHERE u.property_id = @property AND u.result = 'sent' AND u.resolved_at_utc IS NULL AND u.phase <> 'restore'
            ORDER BY u.id LIMIT 100
            """, ct, new { property }))).ToArray();
        var notifications = new List<long>();
        var changed = false;
        foreach (var run in open)
        {
            var control = controls.FirstOrDefault(item => item.Provider == run.Provider);
            var status = run.CommandId is null || control is null ? "failed" : await control.CommandStatusAsync(run.CommandId, ct);
            var timedOut = status == "pending" && now - Utc(run.OccurredAt) > AutomationLimits.ConfirmationTimeout;
            if (status == "pending" && !timedOut) continue;
            var result = status == "confirmed" ? "confirmed" : "failed";
            var reason = result == "confirmed" ? null : timedOut ? AutomationSkip.NotConfirmed : AutomationSkip.DispatchFailed;
            await using var tx = await db.BeginTransactionAsync(ct);
            if (await db.ExecuteAsync(Query("""
                    UPDATE automation_runs SET result = @result, reason = @reason, resolved_at_utc = @now WHERE id = @Id AND result = 'sent'
                    """, ct, new { result, reason, now = now.UtcDateTime, run.Id }, tx)) == 1)
            {
                var added = result == "failed"
                    ? await AutomationIncidents.FailedAsync(db, tx, property, run.RuleId, run.RuleName, run.DeviceName, reason, now, ct)
                    : await AutomationIncidents.RecoveredAsync(db, tx, property, run.RuleId, run.RuleName, now, ct);
                notifications.AddRange(added);
                changed |= result == "failed" || added.Count > 0;
            }
            await tx.CommitAsync(ct);
        }
        return (changed, notifications);
    }

    private static string Lower(string value) => char.ToLowerInvariant(value[0]) + value[1..];
    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";

    private sealed record StateRow(long RuleId, string TriggerKey, int Revision, string Phase, DateTime? TrueSince, DateTime? FalseSince,
        DateTime? ActiveSince, DateTime? InputsObservedAt, DateTime? ScheduleSlot, long? IncidentEventId, DateTime? LastFiredAt);
    private sealed record StateUpdate(string Phase, string Truth, DateTimeOffset? TrueSince, DateTimeOffset? FalseSince, DateTimeOffset? ActiveSince,
        DateTimeOffset? InputsObservedAt, DateTimeOffset? ScheduleSlot, long? IncidentEventId, DateTimeOffset? LastFiredAt, string? Evidence);
    private sealed record IncidentEventRow(long Id, long IncidentId, DateTime OccurredAt, string Title);
    private sealed record OpenRun(long Id, long RuleId, string RuleName, string DeviceName, string? CommandId, DateTime OccurredAt, string Provider);
    private sealed record EpisodeRow(long Id, long RuleId, string Mode, string Status, DateTime StartedAt, string FiredSteps, string? CloseReason,
        string? EffectStatus, DateTime? EffectDueAt, string? EffectBaseline);
    private sealed record ClosedRow(long RuleId, DateTime? ClosedAt, DateTime? EndDetectedAt, string? CloseReason);
    private sealed record SnapshotRef(long Device, string DeviceName, string Operation, string? Before, string Applied, DateTime AppliedAt, string Status);
    private sealed record RestoringRow(long Id, long RuleId, string RuleName, string Mode, string Status, DateTime? NextAt, string RuleMode, int Revision,
        long StepSeconds, string? Notifications, string? EndTrigger);
    private sealed record SnapshotRow(long Id, long DeviceId, string DeviceName, string Operation, long Stage, int Sequence, string? Before, string Applied,
        DateTime AppliedAt, string Restore, string? RestoreValue, string Status, long Attempts, DateTime? NextAttemptAt, string? CommandId,
        string? Reason);
}

/// <summary>
/// Incidents for live automation failures, in the alert incident tables under the reserved family automation.rule:N, so they appear in Alerts
/// and notify members like other incidents. The alert evaluator never reconciles this family; a later confirmed run of the rule resolves it.
/// </summary>
internal static class AutomationIncidents
{
    public const string FamilyPrefix = "automation.";

    public static string Family(long rule) => $"automation.rule:{rule}";

    public static async Task<IReadOnlyList<long>> FailedAsync(MySqlConnection db, MySqlTransaction tx, long property, long rule, string ruleName,
        string device, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        var key = Family(rule);
        var detail = AlertJson.Write(new IncidentEventDetail(ruleName, null, $"{device}: {reason ?? AutomationSkip.DispatchFailed}"));
        var existing = await db.ExecuteScalarAsync<long?>(Query(
            "SELECT id FROM alert_incidents WHERE property_id = @property AND correlation_key = @key AND status = 'active' FOR UPDATE", ct,
            new { property, key }, tx));
        if (existing is { } open)
        {
            await EventAsync(db, tx, open, property, "automationFailed", null, "warning", detail, now, ct);
            await db.ExecuteAsync(Query("UPDATE alert_incidents SET last_changed_at_utc = @now WHERE id = @open", ct, new { now = now.UtcDateTime, open }, tx));
            return [];
        }
        var title = Truncate($"Automation failed: {ruleName}", 120);
        await db.ExecuteAsync(Query("""
            INSERT INTO alert_incidents (property_id, correlation_key, title, status, severity, original_severity, max_severity, started_at_utc,
                last_changed_at_utc)
            VALUES (@property, @key, @title, 'active', 'warning', 'warning', 'warning', @now, @now)
            """, ct, new { property, key, title, now = now.UtcDateTime }, tx));
        var incident = await db.ExecuteScalarAsync<long>(Query("SELECT LAST_INSERT_ID()", ct, transaction: tx));
        var eventId = await EventAsync(db, tx, incident, property, "opened", null, "warning", detail, now, ct);
        return [await NotifyAsync(db, tx, property, incident, eventId, NotificationKind.Activated, AlertSeverity.Warning, title,
            $"{device}: the automatic command was not confirmed ({reason ?? AutomationSkip.DispatchFailed}). Check the device.", now, ct)];
    }

    public static async Task<IReadOnlyList<long>> RecoveredAsync(MySqlConnection db, MySqlTransaction tx, long property, long rule, string ruleName,
        DateTimeOffset now, CancellationToken ct)
    {
        var key = Family(rule);
        var incident = await db.QuerySingleOrDefaultAsync<(long Id, string Title, DateTime Started)?>(Query(
            "SELECT id, title, started_at_utc FROM alert_incidents WHERE property_id = @property AND correlation_key = @key AND status = 'active' FOR UPDATE",
            ct, new { property, key }, tx));
        if (incident is not { } open) return [];
        await db.ExecuteAsync(Query("""
            UPDATE alert_incidents SET status = 'resolved', resolved_at_utc = @now, resolution = 'recovered', last_changed_at_utc = @now WHERE id = @Id
            """, ct, new { now = now.UtcDateTime, open.Id }, tx));
        var duration = now - Utc(open.Started);
        var eventId = await EventAsync(db, tx, open.Id, property, "resolved", "warning", null,
            AlertJson.Write(new IncidentEventDetail(ruleName, null, "recovered", duration.TotalSeconds)), now, ct);
        return [await NotifyAsync(db, tx, property, open.Id, eventId, NotificationKind.Resolved, AlertSeverity.Info, $"{open.Title} resolved",
            "A later automatic command was confirmed.", now, ct)];
    }

    public static string EpisodeFamily(long rule) => $"automation.episode:{rule}";

    /// <summary>An episode started: an incident in the reserved family and, when the rule asks for it, a notification with what was changed.</summary>
    public static async Task<IReadOnlyList<long>> EpisodeStartedAsync(MySqlConnection db, MySqlTransaction tx, long property, long rule, string ruleName,
        AutomationMode mode, string summary, bool notify, DateTimeOffset now, CancellationToken ct)
    {
        var key = EpisodeFamily(rule);
        var severity = mode == AutomationMode.Live ? AlertSeverity.Warning : AlertSeverity.Info;
        var title = Truncate(mode == AutomationMode.Live ? ruleName : $"{ruleName} (симулация)", 120);
        var detail = AlertJson.Write(new IncidentEventDetail(ruleName, null, summary));
        var existing = await db.ExecuteScalarAsync<long?>(Query(
            "SELECT id FROM alert_incidents WHERE property_id = @property AND correlation_key = @key AND status = 'active' FOR UPDATE", ct,
            new { property, key }, tx));
        long incident;
        if (existing is { } open) incident = open;
        else
        {
            await db.ExecuteAsync(Query("""
                INSERT INTO alert_incidents (property_id, correlation_key, title, status, severity, original_severity, max_severity, started_at_utc,
                    last_changed_at_utc)
                VALUES (@property, @key, @title, 'active', @severity, @severity, @severity, @now, @now)
                """, ct, new { property, key, title, severity = AlertJson.Severity(severity), now = now.UtcDateTime }, tx));
            incident = await db.ExecuteScalarAsync<long>(Query("SELECT LAST_INSERT_ID()", ct, transaction: tx));
        }
        var eventId = await EventAsync(db, tx, incident, property, "opened", null, AlertJson.Severity(severity), detail, now, ct);
        return notify ? [await NotifyAsync(db, tx, property, incident, eventId, NotificationKind.Activated, severity, title, summary, now, ct)] : [];
    }

    /// <summary>A device could not be restored after the last attempt.</summary>
    public static async Task<IReadOnlyList<long>> EpisodeProblemAsync(MySqlConnection db, MySqlTransaction tx, long property, long rule, string ruleName,
        string device, bool notify, DateTimeOffset now, CancellationToken ct)
    {
        var key = EpisodeFamily(rule);
        var incident = await db.ExecuteScalarAsync<long?>(Query(
            "SELECT id FROM alert_incidents WHERE property_id = @property AND correlation_key = @key AND status = 'active' FOR UPDATE", ct,
            new { property, key }, tx));
        if (incident is not { } open) return [];
        var title = Truncate($"{device} не беше върнато", 120);
        var eventId = await EventAsync(db, tx, open, property, "automationFailed", null, "warning",
            AlertJson.Write(new IncidentEventDetail(ruleName, null, title)), now, ct);
        return notify ? [await NotifyAsync(db, tx, property, open, eventId, NotificationKind.Escalated, AlertSeverity.Warning, title,
            $"{ruleName}: {device} не беше върнато след {AutomationLimits.MaxRestoreAttempts} опита. Провери устройството.", now, ct)] : [];
    }

    /// <summary>An effect check failed: the episode ends at once and the rule waits for its back-off.</summary>
    public static async Task<IReadOnlyList<long>> EffectFailedAsync(MySqlConnection db, MySqlTransaction tx, long property, long rule, string ruleName,
        string detail, int backoffMinutes, bool notify, DateTimeOffset now, CancellationToken ct)
    {
        var key = EpisodeFamily(rule);
        var incident = await db.ExecuteScalarAsync<long?>(Query(
            "SELECT id FROM alert_incidents WHERE property_id = @property AND correlation_key = @key AND status = 'active' FOR UPDATE", ct,
            new { property, key }, tx));
        if (incident is not { } open) return [];
        var title = Truncate($"{ruleName}: няма ефект", 120);
        var body = $"Проверката на ефекта не мина ({detail}). Промените се връщат, правилото изчаква {backoffMinutes} мин.";
        var eventId = await EventAsync(db, tx, open, property, "automationFailed", null, "warning",
            AlertJson.Write(new IncidentEventDetail(ruleName, null, body)), now, ct);
        return notify ? [await NotifyAsync(db, tx, property, open, eventId, NotificationKind.Escalated, AlertSeverity.Warning, title, body, now, ct)] : [];
    }

    /// <summary>An episode ended: the incident resolves with a summary of what was restored.</summary>
    public static async Task<IReadOnlyList<long>> EpisodeClosedAsync(MySqlConnection db, MySqlTransaction tx, long property, long rule, string ruleName,
        string summary, bool notify, DateTimeOffset now, CancellationToken ct)
    {
        var key = EpisodeFamily(rule);
        var incident = await db.QuerySingleOrDefaultAsync<(long Id, string Title, DateTime Started)?>(Query(
            "SELECT id, title, started_at_utc FROM alert_incidents WHERE property_id = @property AND correlation_key = @key AND status = 'active' FOR UPDATE",
            ct, new { property, key }, tx));
        if (incident is not { } open) return [];
        await db.ExecuteAsync(Query("""
            UPDATE alert_incidents SET status = 'resolved', resolved_at_utc = @now, resolution = 'recovered', last_changed_at_utc = @now WHERE id = @Id
            """, ct, new { now = now.UtcDateTime, open.Id }, tx));
        var eventId = await EventAsync(db, tx, open.Id, property, "resolved", null, null,
            AlertJson.Write(new IncidentEventDetail(ruleName, null, summary, (now - Utc(open.Started)).TotalSeconds)), now, ct);
        return notify ? [await NotifyAsync(db, tx, property, open.Id, eventId, NotificationKind.Resolved, AlertSeverity.Info,
            $"{open.Title}: край", summary, now, ct)] : [];
    }

    private static async Task<long> EventAsync(MySqlConnection db, MySqlTransaction tx, long incident, long property, string kind,
        string? from, string? to, string detail, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecuteAsync(Query("""
            INSERT INTO alert_incident_events (incident_id, property_id, occurred_at_utc, kind, from_severity, to_severity, detail)
            VALUES (@incident, @property, @now, @kind, @from, @to, @detail)
            """, ct, new { incident, property, now = now.UtcDateTime, kind, from, to, detail }, tx));
        return await db.ExecuteScalarAsync<long>(Query("SELECT LAST_INSERT_ID()", ct, transaction: tx));
    }

    /// <summary>One notification for every member, routed by their preferences as alert notifications are.</summary>
    private static async Task<long> NotifyAsync(MySqlConnection db, MySqlTransaction tx, long property, long incident, long eventId, NotificationKind kind,
        AlertSeverity severity, string title, string body, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecuteAsync(Query("""
            INSERT INTO notifications (property_id, incident_id, event_id, kind, severity, title, body, created_at_utc)
            VALUES (@property, @incident, @eventId, @kind, @severity, @title, @body, @now)
            """, ct, new { property, incident, eventId, kind = kind.ToString().ToLowerInvariant(), severity = AlertJson.Severity(severity),
                title = Truncate(title, 160), body = Truncate(body, 500), now = now.UtcDateTime }, tx));
        var id = await db.ExecuteScalarAsync<long>(Query("SELECT LAST_INSERT_ID()", ct, transaction: tx));
        var members = (await db.QueryAsync<string>(Query("SELECT user_id FROM property_memberships WHERE property_id = @property ORDER BY user_id", ct,
            new { property }, tx))).ToArray();
        var preferences = await NotificationStore.PreferencesAsync(db, tx, members, ct);
        foreach (var user in members)
        {
            var (inApp, channels) = preferences[user].Route(severity, kind);
            await db.ExecuteAsync(Query("INSERT INTO notification_recipients (notification_id, user_id, in_app) VALUES (@id, @user, @inApp)", ct,
                new { id, user, inApp }, tx));
            foreach (var channel in channels)
                await db.ExecuteAsync(Query("""
                    INSERT INTO notification_deliveries (notification_id, user_id, channel, status, created_at_utc, updated_at_utc)
                    VALUES (@id, @user, @channel, 'pending', @now, @now)
                    """, ct, new { id, user, channel, now = now.UtcDateTime }, tx));
        }
        await db.ExecuteAsync(Query("UPDATE alert_incidents SET last_notified_at_utc = @now WHERE id = @incident", ct,
            new { now = now.UtcDateTime, incident }, tx));
        return id;
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";
}
