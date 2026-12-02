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
/// Evaluates one property's enabled automation rules. Phase 1, under a per-property lock row, advances every trigger and stores which rules
/// fired, so a firing is consumed exactly once even with concurrent evaluations or a restart. Phase 2 checks the safeguards and either
/// records what would have run (simulation) or sends through the provider control (live). Phase 3 stores the run history and, for live
/// failures, opens an incident. A stopped property is not evaluated at all.
/// </summary>
public sealed class AutomationEngine(Database database, TimeProvider clock, TelemetryHoldPolicy? holdPolicy = null)
{
    private readonly TelemetryHoldPolicy holds = holdPolicy ?? TelemetryHoldPolicy.Defaults();

    /// <summary>Properties with enabled automation rules or live commands still awaiting readback.</summary>
    public async Task<IReadOnlyList<long>> PropertiesDueAsync(CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        return (await db.QueryAsync<long>(Query("""
            SELECT p.id FROM properties p WHERE p.deleted_at_utc IS NULL AND (
                EXISTS (SELECT 1 FROM automation_rules r WHERE r.property_id = p.id AND r.enabled AND r.deleted_at_utc IS NULL) OR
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

        var (fires, settings) = await AdvanceAsync(db, property, zone, now, ct);
        var notifications = new List<long>();
        var changed = false;
        var runs = 0;
        if (fires.Count > 0)
        {
            var targets = (await AutomationTargetReader.LoadAsync(db, null, property, controls, ct)).ToDictionary(target => target.DeviceId);
            var limits = await LimitsAsync(db, fires.Select(fire => fire.RuleId).ToArray(), now, ct);
            var cycle = new AutomationCycle(property, now, settings.Live, settings.Stopped, (int)settings.ManualHoldMinutes,
                fires.Select(fire => fire with { Limits = limits.TryGetValue(fire.RuleId, out var stored)
                    ? fire.Limits with { LastRunAt = stored.LastRun, RunsLastHour = stored.RunsLastHour } : fire.Limits }).ToArray(), targets);
            var records = await AutomationExecutor.RunAsync(cycle, provider => controls.FirstOrDefault(control => control.Provider == provider), ct);
            await using var tx = await db.BeginTransactionAsync(CancellationToken.None);
            foreach (var record in records) await InsertRunAsync(db, tx, property, record, now, CancellationToken.None);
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

        var followUp = await FollowUpAsync(db, property, controls, now, ct);
        notifications.AddRange(followUp.Notifications);
        return new AutomationCycleResult(property, runs, changed || followUp.Changed, notifications);
    }

    /// <summary>Phase 1: advances every enabled rule's trigger under the property lock and returns the rules that fired.</summary>
    private async Task<(List<AutomationFire> Fires, AutomationStore.SettingsRow Settings)> AdvanceAsync(MySqlConnection db, long property,
        TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecuteAsync(Query("INSERT IGNORE INTO automation_evaluation_locks (property_id) SELECT id FROM properties WHERE id = @property", ct,
            new { property }));
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteScalarAsync<long?>(Query("SELECT property_id FROM automation_evaluation_locks WHERE property_id = @property FOR UPDATE", ct,
            new { property }, tx));
        var settings = await AutomationStore.SettingsAsync(db, tx, property, ct);
        var fires = new List<AutomationFire>();
        if (settings.Stopped)
        {
            await tx.CommitAsync(ct);
            return (fires, settings);
        }
        var rules = (await db.QueryAsync<AutomationStore.RuleRow>(Query(AutomationStore.SelectRules +
            " WHERE r.property_id = @property AND r.enabled AND r.deleted_at_utc IS NULL ORDER BY r.id", ct, new { property }, tx)))
            .Select(row => (Row: row, Input: row.Input())).ToArray();
        var states = (await db.QueryAsync<StateRow>(Query("""
            SELECT rule_id AS RuleId, revision AS Revision, phase AS Phase, true_since_utc AS TrueSince, false_since_utc AS FalseSince,
                   active_since_utc AS ActiveSince, inputs_observed_at_utc AS InputsObservedAt, schedule_slot_utc AS ScheduleSlot,
                   incident_event_id AS IncidentEventId, last_fired_at_utc AS LastFiredAt
            FROM automation_rule_state WHERE property_id = @property FOR UPDATE
            """, ct, new { property }, tx))).ToDictionary(row => row.RuleId);
        var conditions = rules.Where(rule => rule.Input.Trigger.Condition is not null)
            .SelectMany(rule => AlertSignals.Conditions(rule.Input.Trigger.Condition!)).ToArray();
        var read = conditions.Length == 0 ? null : await AlertSignalReader.LoadAsync(db, tx, property, holds, conditions, now, ct);

        foreach (var (row, input) in rules)
        {
            states.TryGetValue(row.Id, out var stored);
            var trigger = input.Trigger;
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
                    if (transition == RuleTransition.Activated)
                    {
                        // Any stale, missing or invalid input blocks the action, even when an OR group became true through another signal.
                        fresh = evaluation.Conditions.SelectMany(condition => condition.Signals).All(signal => signal.Quality == SignalQuality.Fresh);
                        fired = new AutomationTriggerDetail("Conditions held", evaluation.Conditions, evaluation.NewestObservation);
                    }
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
            if (fired is not null)
            {
                next = next with { LastFiredAt = now };
                fires.Add(new AutomationFire(row.Id, row.Revision, row.Name, input.Priority, input.Mode, trigger.Kind, fired, fresh, input.Actions,
                    new AutomationRuleLimits(input.CooldownMinutes, input.MaxRunsPerHour, null, 0)));
            }
            await db.ExecuteAsync(Query("""
                INSERT INTO automation_rule_state (rule_id, property_id, revision, phase, truth, true_since_utc, false_since_utc, active_since_utc,
                    inputs_observed_at_utc, schedule_slot_utc, incident_event_id, last_evaluated_at_utc, last_fired_at_utc, evidence)
                VALUES (@rule, @property, @revision, @Phase, @Truth, @trueSince, @falseSince, @activeSince, @observed, @slot, @IncidentEventId, @now,
                    @fired, @Evidence) AS incoming
                ON DUPLICATE KEY UPDATE revision = incoming.revision, phase = incoming.phase, truth = incoming.truth,
                    true_since_utc = incoming.true_since_utc, false_since_utc = incoming.false_since_utc, active_since_utc = incoming.active_since_utc,
                    inputs_observed_at_utc = incoming.inputs_observed_at_utc, schedule_slot_utc = incoming.schedule_slot_utc,
                    incident_event_id = incoming.incident_event_id, last_evaluated_at_utc = incoming.last_evaluated_at_utc,
                    last_fired_at_utc = incoming.last_fired_at_utc, evidence = incoming.evidence
                """, ct, new
            {
                rule = row.Id, property, revision = row.Revision, next.Phase, next.Truth, trueSince = next.TrueSince?.UtcDateTime,
                falseSince = next.FalseSince?.UtcDateTime, activeSince = next.ActiveSince?.UtcDateTime, observed = next.InputsObservedAt?.UtcDateTime,
                slot = next.ScheduleSlot?.UtcDateTime, next.IncidentEventId, now = now.UtcDateTime, fired = next.LastFiredAt?.UtcDateTime, next.Evidence,
            }, tx));
        }
        await db.ExecuteAsync(Query("UPDATE automation_evaluation_locks SET last_evaluated_at_utc = @now WHERE property_id = @property", ct,
            new { now = now.UtcDateTime, property }, tx));
        await tx.CommitAsync(ct);
        return (fires, settings);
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
            GROUP BY rule_id
            """, ct, new { rules, hour = (now - TimeSpan.FromHours(1)).UtcDateTime, since = (now - TimeSpan.FromDays(2)).UtcDateTime }));
        return rows.ToDictionary(row => row.Rule, row => (Utc(row.LastRun), (int)row.Runs));
    }

    private static Task InsertRunAsync(MySqlConnection db, MySqlTransaction tx, long property, AutomationRunRecord record, DateTimeOffset now,
        CancellationToken ct) =>
        db.ExecuteAsync(Query("""
            INSERT INTO automation_runs (property_id, rule_id, rule_revision, rule_name, fire_id, occurred_at_utc, trigger_kind, trigger_detail,
                action_index, device_id, device_name, operation, value, mode, result, reason, reason_detail, command_id, resolved_at_utc)
            VALUES (@property, @RuleId, @Revision, @RuleName, @FireId, @now, @kind, @detail, @ActionIndex, @DeviceId, @DeviceName, @Operation, @Value,
                @mode, @result, @Reason, @ReasonDetail, @CommandId, @resolved)
            """, ct, new
        {
            property, record.Fire.RuleId, record.Fire.Revision, RuleName = Truncate(record.Fire.RuleName, 120), record.FireId, now = now.UtcDateTime,
            kind = Lower(record.Fire.TriggerKind.ToString()), detail = AlertJson.Write(record.Fire.Trigger), record.ActionIndex, record.Action.DeviceId,
            DeviceName = Truncate(record.DeviceName, 160), record.Action.Operation, record.Action.Value, mode = AutomationStore.ModeName(record.Mode),
            result = AutomationStore.ResultName(record.Result), record.Reason, ReasonDetail = record.ReasonDetail is null ? null : Truncate(record.ReasonDetail, 300),
            record.CommandId, resolved = record.Result == AutomationResult.Sent ? (DateTime?)null : now.UtcDateTime,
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
            FROM automation_runs u WHERE u.property_id = @property AND u.result = 'sent' AND u.resolved_at_utc IS NULL ORDER BY u.id LIMIT 100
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

    private sealed record StateRow(long RuleId, int Revision, string Phase, DateTime? TrueSince, DateTime? FalseSince, DateTime? ActiveSince,
        DateTime? InputsObservedAt, DateTime? ScheduleSlot, long? IncidentEventId, DateTime? LastFiredAt);
    private sealed record StateUpdate(string Phase, string Truth, DateTimeOffset? TrueSince, DateTimeOffset? FalseSince, DateTimeOffset? ActiveSince,
        DateTimeOffset? InputsObservedAt, DateTimeOffset? ScheduleSlot, long? IncidentEventId, DateTimeOffset? LastFiredAt, string? Evidence);
    private sealed record IncidentEventRow(long Id, long IncidentId, DateTime OccurredAt, string Title);
    private sealed record OpenRun(long Id, long RuleId, string RuleName, string DeviceName, string? CommandId, DateTime OccurredAt, string Provider);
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
