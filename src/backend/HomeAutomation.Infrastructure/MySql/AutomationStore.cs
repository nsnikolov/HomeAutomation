using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

/// <summary>
/// Automation rules, property switches, device automation settings and the run history (migration 027). Any member reads; Owner, Admin and
/// Operator change rules and may stop everything; only an Owner resumes, turns live execution on or allows a device to be automated.
/// Rules are soft-deleted so the run history keeps its references. Nothing here sends a device command.
/// </summary>
public sealed class AutomationStore(Database database, TimeProvider clock, IEnumerable<IAutomationDeviceControl> controls,
    IAutomationTrigger? trigger = null, TelemetryHoldPolicy? holdPolicy = null) : IAutomations
{
    private readonly TelemetryHoldPolicy holds = holdPolicy ?? TelemetryHoldPolicy.Defaults();
    internal const string NoLiveMessage = "Реалното изпълнение е изключено за този имот. Правилата вървят като симулация, докато собственик не го включи в Настройки.";

    public async Task<AutomationOverview?> OverviewAsync(string user, long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var role = await PropertyManagementStore.RoleAsync(db, null, property, user, ct);
        if (role is null) return null;
        var settings = await SettingsAsync(db, null, property, ct);
        var rows = (await db.QueryAsync<RuleRow>(Query(SelectRules + " WHERE r.property_id = @property AND r.deleted_at_utc IS NULL ORDER BY r.priority DESC, r.name, r.id",
            ct, new { property }))).ToArray();
        var targets = rows.Length == 0 ? new Dictionary<long, AutomationTarget>()
            : (await AutomationTargetReader.LoadAsync(db, null, property, controls, ct)).ToDictionary(target => target.DeviceId);
        var families = await FamiliesAsync(db, property, ct);
        var episodes = await EpisodeViewsAsync(db, property, null, 20, openOnly: true, ct);
        return new AutomationOverview(AlertRuleStore.CanConfigure(role), IsOwner(role), View(settings),
            rows.Select(row => View(row, settings, targets)).ToArray(), families, episodes);
    }

    public async Task<IReadOnlyList<AutomationEpisodeView>?> EpisodesAsync(string user, long property, long? rule, int limit, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await PropertyManagementStore.RoleAsync(db, null, property, user, ct) is null) return null;
        return await EpisodeViewsAsync(db, property, rule, Math.Clamp(limit, 1, 100), openOnly: false, ct);
    }

    public async Task<IReadOnlyList<AutomationRuleInput>?> TemplatesAsync(string user, long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await PropertyManagementStore.RoleAsync(db, null, property, user, ct) is null) return null;
        var catalog = await AlertSignalReader.CatalogAsync(db, property, holds, clock.GetUtcNow(), ct);
        var targets = await AutomationTargetReader.LoadAsync(db, null, property, controls, ct);
        var drafts = new List<AutomationRuleInput>();
        if (AutomationTemplates.GridOutageEpisode(catalog, targets) is { } grid) drafts.Add(grid);
        if (AutomationTemplates.SolarSurplusEpisode(catalog, targets) is { } surplus) drafts.Add(surplus);
        return drafts;
    }

    public async Task<IReadOnlyList<AutomationRuleStats>?> StatsAsync(string user, long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await PropertyManagementStore.RoleAsync(db, null, property, user, ct) is null) return null;
        var zoneId = await db.ExecuteScalarAsync<string?>(Query("SELECT time_zone FROM properties WHERE id = @property", ct, new { property }));
        var zone = zoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found) ? found : TimeZoneInfo.Utc;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var day = (Start(today), Start(today.AddDays(1)));
        var week = (Start(monday), Start(monday.AddDays(7)));
        var stats = await AutomationStatistics.ReadAsync(db, property, null, week.Item1, week.Item2, now, ct);
        var rules = (await db.QueryAsync<(long Id, string Name, string? Template, string Mode)>(Query("""
            SELECT id, name, template_code, mode FROM automation_rules
            WHERE property_id = @property AND deleted_at_utc IS NULL AND end_trigger IS NOT NULL ORDER BY priority DESC, name, id
            """, ct, new { property }))).ToArray();
        return rules.Select(rule => new AutomationRuleStats(rule.Id, rule.Name, rule.Template, rule.Mode == "live" ? AutomationMode.Live : AutomationMode.Simulate,
            AutomationStatistics.Period(stats, rule.Id, day.Item1, day.Item2, now), AutomationStatistics.Period(stats, rule.Id, week.Item1, week.Item2, now)))
            .ToArray();

        DateTimeOffset Start(DateOnly date) => AutomationSchedules.Resolve(date.ToDateTime(TimeOnly.MinValue), zone);
    }

    public async Task<ManagementResult> SetLocationAsync(string user, long property, AutomationLocationRequest request, CancellationToken ct)
    {
        if ((request.Latitude is null) != (request.Longitude is null) || request.Latitude is { } lat && (!double.IsFinite(lat) || lat is < -90 or > 90) ||
            request.Longitude is { } lon && (!double.IsFinite(lon) || lon is < -180 or > 180))
            return Invalid("Enter both coordinates (latitude -90..90, longitude -180..180), or clear both.");
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockOwnerAsync(db, tx, property, user, "Only a property Owner can change the property coordinates.", ct) is { } denied) return denied;
        await EnsureSettingsAsync(db, tx, property, ct);
        await db.ExecuteAsync(Query("""
            UPDATE automation_settings SET latitude = @lat, longitude = @lon, updated_by = @user, updated_at_utc = @now WHERE property_id = @property
            """, ct, new { property, lat = request.Latitude is { } a ? Math.Round(a, 5) : (double?)null,
                lon = request.Longitude is { } b ? Math.Round(b, 5) : (double?)null, user, now = Now() }, tx));
        await tx.CommitAsync(ct);
        trigger?.PropertyChanged(property);
        return ManagementResult.Done(property);
    }

    /// <summary>Episodes with every device change: before, applied, and how it ended.</summary>
    private static async Task<IReadOnlyList<AutomationEpisodeView>> EpisodeViewsAsync(MySqlConnection db, long property, long? rule, int limit, bool openOnly,
        CancellationToken ct)
    {
        var episodes = (await db.QueryAsync<EpisodeRow>(Query($"""
            SELECT e.id AS Id, e.rule_id AS RuleId, e.rule_name AS RuleName, e.mode AS Mode, e.status AS Status, e.started_at_utc AS StartedAt,
                   e.end_detected_at_utc AS EndDetectedAt, e.closed_at_utc AS ClosedAt, e.close_reason AS CloseReason, e.interruptions AS Interruptions,
                   r.recovery_label AS RecoveryLabel, r.end_trigger AS EndTrigger, e.effect_status AS EffectStatus, e.effect_due_at_utc AS EffectDueAt,
                   e.effect_detail AS EffectDetail, e.load_watts AS LoadWatts
            FROM automation_episodes e JOIN automation_rules r ON r.id = e.rule_id
            WHERE e.property_id = @property AND (@rule IS NULL OR e.rule_id = @rule) {(openOnly ? "AND e.status <> 'closed'" : "")}
            ORDER BY e.started_at_utc DESC, e.id DESC LIMIT @limit
            """, ct, new { property, rule, limit }))).ToArray();
        var views = new List<AutomationEpisodeView>();
        foreach (var episode in episodes)
        {
            var entries = await AutomationEngine.EntriesAsync(db, null, episode.Id, ct);
            var restored = (await db.QueryAsync<(long Id, string? Reason, string? Value, DateTime? At)>(Query(
                "SELECT id, reason, restored_value, restored_at_utc FROM automation_snapshots WHERE episode_id = @Id", ct, new { episode.Id })))
                .ToDictionary(row => row.Id);
            views.Add(new AutomationEpisodeView(episode.Id, episode.RuleId, episode.RuleName, episode.Mode == "live" ? AutomationMode.Live : AutomationMode.Simulate,
                episode.Status, Utc(episode.StartedAt), Utc(episode.EndDetectedAt), Utc(episode.ClosedAt), episode.CloseReason, episode.Interruptions,
                episode.RecoveryLabel, AlertJson.Read<AutomationTrigger>(episode.EndTrigger)?.HoldSeconds ?? 0,
                entries.Select(entry => new AutomationEpisodeEntry(entry.DeviceId, entry.DeviceName, entry.Operation, entry.Stage, entry.Before, entry.Applied,
                    entry.AppliedAt, entry.Restore, entry.RestoreValue, entry.Status, restored[entry.Id].Reason, entry.Attempts, restored[entry.Id].Value,
                    Utc(restored[entry.Id].At))).ToArray(), episode.EffectStatus, Utc(episode.EffectDueAt), episode.EffectDetail, episode.LoadWatts));
        }
        return views;
    }

    public async Task<IReadOnlyList<AutomationTarget>?> TargetsAsync(string user, long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await PropertyManagementStore.RoleAsync(db, null, property, user, ct) is null) return null;
        return await AutomationTargetReader.LoadAsync(db, null, property, controls, ct);
    }

    public async Task<IReadOnlyList<AutomationRunView>?> RunsAsync(string user, long property, AutomationRunQuery query, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await PropertyManagementStore.RoleAsync(db, null, property, user, ct) is null) return null;
        var rows = await db.QueryAsync<RunRow>(Query("""
            SELECT id AS Id, rule_id AS RuleId, rule_name AS RuleName, fire_id AS FireId, occurred_at_utc AS OccurredAt, trigger_kind AS TriggerKind,
                   trigger_detail AS TriggerDetail, CAST(action_index AS SIGNED) AS ActionIndex, device_id AS DeviceId, device_name AS DeviceName,
                   operation AS Operation, value AS Value, mode AS Mode, result AS Result, reason AS Reason, reason_detail AS ReasonDetail,
                   resolved_at_utc AS ResolvedAt, episode_id AS EpisodeId, phase AS Phase
            FROM automation_runs
            WHERE property_id = @property AND (@rule IS NULL OR rule_id = @rule) AND (@device IS NULL OR device_id = @device)
              AND (@result IS NULL OR result = @result)
            ORDER BY occurred_at_utc DESC, id DESC LIMIT @limit
            """, ct, new { property, rule = query.RuleId, device = query.DeviceId, result = query.Result is { } value ? ResultName(value) : null,
                limit = Math.Clamp(query.Limit, 1, 500) }));
        return rows.Select(row => new AutomationRunView(row.Id, row.RuleId, row.RuleName, row.FireId, Utc(row.OccurredAt),
            Enum.Parse<AutomationTriggerKind>(row.TriggerKind, true), AlertJson.Read<AutomationTriggerDetail>(row.TriggerDetail), (int)row.ActionIndex,
            row.DeviceId, row.DeviceName, row.Operation, row.Value, Enum.Parse<AutomationMode>(row.Mode, true), ParseResult(row.Result), row.Reason,
            row.ReasonDetail, Utc(row.ResolvedAt), row.EpisodeId, row.Phase)).ToArray();
    }

    public async Task<ManagementResult> CreateAsync(string user, long property, AutomationRuleInput input, CancellationToken ct)
    {
        var (rule, errors) = Normalize(input);
        if (errors.Count > 0) return Invalid(string.Join(" ", errors));
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockPropertyAsync(db, tx, property, user, ct) is { } denied) return denied;
        if (await ReferenceErrorsAsync(db, tx, property, rule!, ct) is { Count: > 0 } references) return Invalid(string.Join(" ", references));
        var id = await InsertAsync(db, tx, property, user, rule!, ct);
        await tx.CommitAsync(ct);
        trigger?.PropertyChanged(property);
        return ManagementResult.Done(id);
    }

    public async Task<ManagementResult> UpdateAsync(string user, long property, long rule, AutomationRuleInput input, CancellationToken ct)
    {
        var (normalized, errors) = Normalize(input);
        if (errors.Count > 0) return Invalid(string.Join(" ", errors));
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockPropertyAsync(db, tx, property, user, ct) is { } denied) return denied;
        var current = await LockRuleAsync(db, tx, property, rule, ct);
        if (current is null) return ManagementResult.Fail(ManagementStatus.NotFound, "The automation no longer exists.");
        if (input.ExpectedRevision != current.Revision) return Conflict();
        if (await ReferenceErrorsAsync(db, tx, property, normalized!, ct) is { Count: > 0 } references) return Invalid(string.Join(" ", references));
        await db.ExecuteAsync(Query("""
            UPDATE automation_rules SET name = @Name, description = @Description, enabled = @Enabled, mode = @Mode, trigger_definition = @Trigger,
                actions = @Actions, cooldown_minutes = @CooldownMinutes, max_runs_per_hour = @MaxRunsPerHour, priority = @Priority,
                template_code = @TemplateCode, end_trigger = @EndTrigger, steps = @Steps, restore_step_seconds = @RestoreStepSeconds,
                episode_notifications = @Notifications, recovery_label = @RecoveryLabel, episode_options = @Options, revision = revision + 1,
                updated_by = @user, updated_at_utc = @now
            WHERE id = @rule
            """, ct, new DynamicParameters(Parameters(normalized!, property, user, Now())).With(new { rule }), tx));
        // A changed trigger starts its detection again: hold periods, schedules and incident positions restart from now.
        await ResetStateAsync(db, tx, rule, ct);
        await tx.CommitAsync(ct);
        trigger?.PropertyChanged(property);
        return ManagementResult.Done(rule);
    }

    public async Task<ManagementResult> SetEnabledAsync(string user, long property, long rule, AutomationEnabledRequest request, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockPropertyAsync(db, tx, property, user, ct) is { } denied) return denied;
        var current = await LockRuleAsync(db, tx, property, rule, ct);
        if (current is null) return ManagementResult.Fail(ManagementStatus.NotFound, "The automation no longer exists.");
        if (request.ExpectedRevision != current.Revision) return Conflict();
        if (current.Enabled == request.Enabled) return ManagementResult.Done(rule);
        if (request.Enabled && await ReferenceErrorsAsync(db, tx, property, Normalize(current.Input()).Rule!, ct) is { Count: > 0 } references)
            return Invalid(string.Join(" ", references) + " Edit the automation before enabling it.");
        await db.ExecuteAsync(Query("""
            UPDATE automation_rules SET enabled = @Enabled, revision = revision + 1, updated_by = @user, updated_at_utc = @now WHERE id = @rule
            """, ct, new { request.Enabled, user, now = Now(), rule }, tx));
        await ResetStateAsync(db, tx, rule, ct);
        await tx.CommitAsync(ct);
        trigger?.PropertyChanged(property);
        return ManagementResult.Done(rule);
    }

    public async Task<ManagementResult> DeleteAsync(string user, long property, long rule, int expectedRevision, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockPropertyAsync(db, tx, property, user, ct) is { } denied) return denied;
        var current = await LockRuleAsync(db, tx, property, rule, ct);
        if (current is null) return ManagementResult.Fail(ManagementStatus.NotFound, "The automation no longer exists.");
        if (expectedRevision != current.Revision) return Conflict();
        await db.ExecuteAsync(Query("""
            UPDATE automation_rules SET enabled = FALSE, deleted_at_utc = @now, revision = revision + 1, updated_by = @user, updated_at_utc = @now
            WHERE id = @rule
            """, ct, new { now = Now(), user, rule }, tx));
        await ResetStateAsync(db, tx, rule, ct);
        await tx.CommitAsync(ct);
        return ManagementResult.Done(rule);
    }

    /// <summary>
    /// Creates the example rules the property can support, disabled and in simulation, once each (by template code). Device settings,
    /// including allowAutomation, are never changed.
    /// </summary>
    public async Task<ManagementResult> CreateExamplesAsync(string user, long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var catalog = await AlertSignalReader.CatalogAsync(db, property, holds, clock.GetUtcNow(), ct);
        var targets = await AutomationTargetReader.LoadAsync(db, null, property, controls, ct);
        var families = await FamiliesAsync(db, property, ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockPropertyAsync(db, tx, property, user, ct) is { } denied) return denied;
        var existing = (await db.QueryAsync<string>(Query("""
            SELECT template_code FROM automation_rules WHERE property_id = @property AND deleted_at_utc IS NULL AND template_code IS NOT NULL
            """, ct, new { property }, tx))).ToHashSet(StringComparer.Ordinal);
        long? last = null;
        var created = 0;
        foreach (var example in AutomationTemplates.Build(catalog, targets, families.Select(family => family.Key).ToArray()))
        {
            if (existing.Contains(example.TemplateCode!)) continue;
            var (rule, errors) = Normalize(example);
            if (errors.Count > 0 || (await ReferenceErrorsAsync(db, tx, property, rule!, ct)).Count > 0) continue;
            last = await InsertAsync(db, tx, property, user, rule!, ct);
            created++;
        }
        await tx.CommitAsync(ct);
        return created == 0 && last is null
            ? ManagementResult.Fail(ManagementStatus.Conflict, "The examples already exist, or this property lacks the devices and signals they need.")
            : ManagementResult.Done(last);
    }

    /// <summary>The examples that <see cref="CreateExamplesAsync"/> would create now, for a read-only plan. Writes nothing.</summary>
    public async Task<(bool PropertyExists, string? Owner, IReadOnlyList<(AutomationRuleInput Rule, string Summary, string? Problem)> Examples)> PlanExamplesAsync(
        long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await db.ExecuteScalarAsync<long?>(Query("SELECT id FROM properties WHERE id = @property AND deleted_at_utc IS NULL", ct, new { property })) is null)
            return (false, null, []);
        var owner = await db.ExecuteScalarAsync<string?>(Query(
            "SELECT user_id FROM property_memberships WHERE property_id = @property AND UPPER(role_code) = 'OWNER' ORDER BY user_id LIMIT 1", ct, new { property }));
        var catalog = await AlertSignalReader.CatalogAsync(db, property, holds, clock.GetUtcNow(), ct);
        var targets = await AutomationTargetReader.LoadAsync(db, null, property, controls, ct);
        var families = await FamiliesAsync(db, property, ct);
        var existing = (await db.QueryAsync<string>(Query("""
            SELECT template_code FROM automation_rules WHERE property_id = @property AND deleted_at_utc IS NULL AND template_code IS NOT NULL
            """, ct, new { property }))).ToHashSet(StringComparer.Ordinal);
        await using var tx = await db.BeginTransactionAsync(ct);
        var plan = new List<(AutomationRuleInput, string, string?)>();
        var labels = catalog.ToDictionary(entry => entry.Key, entry => entry.Label, StringComparer.Ordinal);
        var names = targets.ToDictionary(target => target.DeviceId, target => target.Name);
        foreach (var example in AutomationTemplates.Build(catalog, targets, families.Select(family => family.Key).ToArray()))
        {
            var (rule, errors) = Normalize(example);
            if (errors.Count == 0) errors.AddRange(await ReferenceErrorsAsync(db, tx, property, rule!, ct));
            // A readable plan: which signals and devices the example uses, by their names in this property.
            var trigger = example.Trigger.Condition is { } group
                ? string.Join(" AND ", Domain.AlertSignals.Conditions(group).Select(condition =>
                    $"{condition.Aggregation} of [{string.Join(", ", condition.Signals.Select(signal => labels.GetValueOrDefault(Domain.AlertSignals.Key(signal), "?")))}] " +
                    $"{condition.Operator} {condition.Number} {condition.Unit}")) + $", hold {example.Trigger.HoldSeconds} s"
                : $"incident {example.Trigger.IncidentFamily} {example.Trigger.IncidentEdge}";
            var actions = string.Join(", ", example.Actions.Select(action => $"{names.GetValueOrDefault(action.DeviceId, "?")} {action.Operation} {action.Value}"));
            plan.Add((example, $"when {trigger}: {actions}",
                existing.Contains(example.TemplateCode!) ? "already exists" : errors.Count > 0 ? string.Join(" ", errors) : null));
        }
        await tx.RollbackAsync(ct);
        return (true, owner, plan);
    }

    public async Task<ManagementResult> StopAsync(string user, long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockPropertyAsync(db, tx, property, user, ct) is { } denied) return denied;
        await EnsureSettingsAsync(db, tx, property, ct);
        await db.ExecuteAsync(Query("""
            UPDATE automation_settings SET stopped = TRUE, stopped_at_utc = @now, stopped_by = @user, updated_by = @user, updated_at_utc = @now
            WHERE property_id = @property
            """, ct, new { property, user, now = Now() }, tx));
        await AuditAsync(db, tx, property, user, "automationsStopped", null, "All automations stopped", ct);
        await tx.CommitAsync(ct);
        return ManagementResult.Done(property);
    }

    public async Task<ManagementResult> ResumeAsync(string user, long property, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockOwnerAsync(db, tx, property, user, "Only a property Owner can resume automations.", ct) is { } denied) return denied;
        await EnsureSettingsAsync(db, tx, property, ct);
        await db.ExecuteAsync(Query("""
            UPDATE automation_settings SET stopped = FALSE, stopped_at_utc = NULL, stopped_by = NULL, updated_by = @user, updated_at_utc = @now
            WHERE property_id = @property
            """, ct, new { property, user, now = Now() }, tx));
        // Everything starts again from now: hold periods restart, missed schedules and incidents are not replayed.
        await db.ExecuteAsync(Query("DELETE FROM automation_rule_state WHERE property_id = @property", ct, new { property }, tx));
        await AuditAsync(db, tx, property, user, "automationsResumed", null, "Automations resumed", ct);
        await tx.CommitAsync(ct);
        trigger?.PropertyChanged(property);
        return ManagementResult.Done(property);
    }

    public async Task<ManagementResult> SetLiveAsync(string user, long property, AutomationLiveRequest request, CancellationToken ct)
    {
        if (request.Live && !request.Confirmed) return Invalid("Confirm that automations may send real commands to devices.");
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockOwnerAsync(db, tx, property, user, "Only a property Owner can turn live automations on or off.", ct) is { } denied) return denied;
        await EnsureSettingsAsync(db, tx, property, ct);
        await db.ExecuteAsync(Query("""
            UPDATE automation_settings SET live = @Live, updated_by = @user, updated_at_utc = @now WHERE property_id = @property
            """, ct, new { property, request.Live, user, now = Now() }, tx));
        await AuditAsync(db, tx, property, user, "automationsLiveChanged", null, request.Live ? "Live execution on" : "Simulation only", ct);
        await tx.CommitAsync(ct);
        return ManagementResult.Done(property);
    }

    public async Task<ManagementResult> SetManualHoldAsync(string user, long property, AutomationHoldRequest request, CancellationToken ct)
    {
        if (request.ManualHoldMinutes is < 0 or > AutomationLimits.MaxManualHoldMinutes)
            return Invalid("Manual commands keep priority for 0 minutes to 24 hours.");
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockOwnerAsync(db, tx, property, user, "Only a property Owner can change this setting.", ct) is { } denied) return denied;
        await EnsureSettingsAsync(db, tx, property, ct);
        await db.ExecuteAsync(Query("""
            UPDATE automation_settings SET manual_hold_minutes = @minutes, updated_by = @user, updated_at_utc = @now WHERE property_id = @property
            """, ct, new { property, minutes = request.ManualHoldMinutes, user, now = Now() }, tx));
        await tx.CommitAsync(ct);
        return ManagementResult.Done(property);
    }

    public async Task<ManagementResult> SetDeviceAsync(string user, long property, long device, DeviceAutomationRequest request, CancellationToken ct)
    {
        if (request.MinOnMinutes is < 0 or > AutomationLimits.MaxDeviceMinutes || request.MinOffMinutes is < 0 or > AutomationLimits.MaxDeviceMinutes)
            return Invalid("Minimum on and off times are between 0 minutes and 24 hours.");
        if (request.AllowAutomation == true && !request.Confirmed) return Invalid("Confirm that automations may control this device.");
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await LockOwnerAsync(db, tx, property, user, "Only a property Owner can change device automation.", ct) is { } denied) return denied;
        var current = await db.QuerySingleOrDefaultAsync<DeviceSettings>(Query("""
            SELECT d.allow_automation AS Allow, CAST(d.min_on_minutes AS SIGNED) AS MinOn, CAST(d.min_off_minutes AS SIGNED) AS MinOff, d.kind AS Kind,
                   COALESCE((SELECT MIN(c.provider_code) FROM provider_bindings b JOIN integration_connections c ON c.id = b.connection_id
                             WHERE b.device_id = d.id), 'unknown') AS Provider
            FROM devices d WHERE d.property_id = @property AND d.id = @device AND d.retired_at_utc IS NULL FOR UPDATE
            """, ct, new { property, device }, tx));
        if (current is null) return ManagementResult.Fail(ManagementStatus.NotFound, "The device is not in this property.");
        if (request.AllowAutomation == true && AutomationRules.NeverTargetReason(current.Provider, current.Kind) is { } never) return Invalid(never);
        var allow = request.AllowAutomation ?? current.Allow;
        var minOn = request.MinOnMinutes ?? (int)current.MinOn;
        var minOff = request.MinOffMinutes ?? (int)current.MinOff;
        await db.ExecuteAsync(Query("""
            UPDATE devices SET allow_automation = @allow, min_on_minutes = @minOn, min_off_minutes = @minOff WHERE property_id = @property AND id = @device
            """, ct, new { property, device, allow, minOn, minOff }, tx));
        if (allow != current.Allow || minOn != current.MinOn || minOff != current.MinOff)
            await AuditAsync(db, tx, property, user, "deviceAutomationChanged", device,
                $"{(allow ? "Automation allowed" : "Automation not allowed")}; minimum on {minOn} min, off {minOff} min", ct);
        await tx.CommitAsync(ct);
        return ManagementResult.Done(device);
    }

    internal sealed record NormalizedRule(string Name, string? Description, bool Enabled, AutomationMode Mode, AutomationTrigger Trigger,
        IReadOnlyList<AutomationAction> Actions, int CooldownMinutes, int MaxRunsPerHour, int Priority, string? TemplateCode,
        AutomationTrigger? EndTrigger = null, IReadOnlyList<AutomationStep>? Steps = null, int RestoreStepSeconds = AutomationLimits.DefaultRestoreStepSeconds,
        EpisodeNotifications? Notifications = null, string? RecoveryLabel = null, EpisodeOptions? Options = null)
    {
        /// <summary>Every action of the rule: the start actions and those of its steps.</summary>
        public IEnumerable<AutomationAction> AllActions => Actions.Concat((Steps ?? []).SelectMany(step => step.Actions));
    }

    internal static (NormalizedRule? Rule, List<string> Errors) Normalize(AutomationRuleInput? input)
    {
        if (input is null) return (null, ["Send an automation."]);
        var errors = new List<string>();
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > AlertLimits.MaxNameLength) errors.Add("Give the automation a name of at most 120 characters.");
        var description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (description?.Length > AlertLimits.MaxDescriptionLength) errors.Add("The description can have at most 500 characters.");
        if (!Enum.IsDefined(input.Mode)) errors.Add("Choose simulate or live.");
        if (input.CooldownMinutes is < 0 or > AutomationLimits.MaxCooldownMinutes) errors.Add("The cooldown is between 0 minutes and 24 hours.");
        if (input.MaxRunsPerHour is < 1 or > AutomationLimits.MaxRunsPerHour) errors.Add("Allow between 1 and 60 runs per hour.");
        if (input.Priority is < -AutomationLimits.MaxPriority or > AutomationLimits.MaxPriority) errors.Add("The priority is between -100 and 100.");
        var template = string.IsNullOrWhiteSpace(input.TemplateCode) ? null : input.TemplateCode.Trim();
        if (template?.Length > 48) errors.Add("The template code is too long.");
        errors.AddRange(AutomationRules.Validate(input.Trigger, input.Actions));
        if (input.Actions is not null)
            errors.AddRange(AutomationRules.ValidateEpisode(input.EndTrigger, input.Steps, input.RestoreStepSeconds, input.Actions.Count));
        var label = string.IsNullOrWhiteSpace(input.RecoveryLabel) ? null : input.RecoveryLabel.Trim();
        if (label?.Length > 60) errors.Add("The recovery text can have at most 60 characters.");
        if (input.EndTrigger is null && input.Actions?.Any(action => action.Restore == RestoreMode.SetSpecific) == true)
            errors.Add("A specific restore needs an end trigger.");
        errors.AddRange(AutomationRules.ValidateOptions(input.Options));
        if (input.EndTrigger is null && (input.Options is not null || input.Actions?.Any(action => action.Check is not null) == true))
            errors.Add("Effect checks, time windows and yielding need an end trigger.");
        if (errors.Count > 0) return (null, errors);
        var steps = input.EndTrigger is null ? null : (input.Steps ?? []).Select(step => step with
        {
            Name = string.IsNullOrWhiteSpace(step.Name) ? "Step" : step.Name.Trim(), Actions = (step.Actions ?? []).ToArray(),
        }).ToArray();
        return (new NormalizedRule(name, description, input.Enabled, input.Mode, Trigger(input.Trigger), input.Actions!.ToArray(), input.CooldownMinutes,
            input.MaxRunsPerHour, input.Priority, template, input.EndTrigger is null ? null : Trigger(input.EndTrigger), steps,
            input.EndTrigger is null ? AutomationLimits.DefaultRestoreStepSeconds : input.RestoreStepSeconds,
            input.EndTrigger is null ? null : input.Notifications ?? new EpisodeNotifications(), input.EndTrigger is null ? null : label,
            input.EndTrigger is null ? null : input.Options is { } options ? options with { YieldTo = options.YieldTo?.Distinct().ToArray() } : null), errors);

        static AutomationTrigger Trigger(AutomationTrigger trigger) => trigger.Kind == AutomationTriggerKind.Incident
            ? trigger with { IncidentFamily = trigger.IncidentFamily!.Trim().ToLowerInvariant() }
            : trigger.Kind == AutomationTriggerKind.Schedule
                ? trigger with { Schedule = trigger.Schedule! with { Days = trigger.Schedule.Days.Order().ToArray() } }
                : trigger;
    }

    /// <summary>
    /// Checks the rule against the property: condition signals exist, every target is a current device that automations can control and
    /// advertises the operation and value, and live mode is allowed. A device that does not allow automation yet is accepted: its actions are
    /// skipped until an Owner allows it.
    /// </summary>
    private async Task<List<string>> ReferenceErrorsAsync(MySqlConnection db, MySqlTransaction tx, long property, NormalizedRule rule, CancellationToken ct)
    {
        var errors = new List<string>();
        var groups = new[] { rule.Trigger.Condition, rule.EndTrigger?.Condition }.Concat((rule.Steps ?? []).Select(step => step.Condition)).OfType<RuleGroup>();
        foreach (var condition in groups) errors.AddRange(await AlertSignalReader.ValidateReferencesAsync(db, tx, property, condition, ct));
        foreach (var watch in rule.AllActions.Select(action => action.Check).OfType<AutomationEffectCheck>().SelectMany(check => check.Watches))
            errors.AddRange((await AlertSignalReader.ValidateReferencesAsync(db, tx, property, new RuleGroup(LogicalOperator.And,
                [new RuleNode(AutomationEngine.WatchCondition(watch))]), ct)).Select(error => $"{watch.Label}: {error}"));
        var targets = (await AutomationTargetReader.LoadAsync(db, tx, property, controls, ct)).ToDictionary(target => target.DeviceId);
        foreach (var action in rule.AllActions)
        {
            if (!targets.TryGetValue(action.DeviceId, out var target)) errors.Add("An action refers to a device that is not in this property.");
            else if (!target.Eligible) errors.Add($"{target.Name}: {target.IneligibleReason}");
            else if (AutomationRules.CapabilityError(target, action) is { } capability) errors.Add(capability);
            else if (action.Restore == RestoreMode.SetSpecific &&
                     AutomationRules.CapabilityError(target, action with { Value = action.RestoreValue!, Relative = false }) is { } restore)
                errors.Add("Restore: " + restore);
        }
        if (rule.Mode == AutomationMode.Live && !(await SettingsAsync(db, tx, property, ct)).Live) errors.Add(NoLiveMessage);
        return errors.Distinct().ToList();
    }

    private async Task<long> InsertAsync(MySqlConnection db, MySqlTransaction tx, long property, string user, NormalizedRule rule, CancellationToken ct)
    {
        await db.ExecuteAsync(Query("""
            INSERT INTO automation_rules (property_id, name, description, enabled, mode, trigger_definition, actions, cooldown_minutes,
                max_runs_per_hour, priority, template_code, end_trigger, steps, restore_step_seconds, episode_notifications, recovery_label,
                episode_options, revision, created_by, created_at_utc, updated_by, updated_at_utc)
            VALUES (@property, @Name, @Description, @Enabled, @Mode, @Trigger, @Actions, @CooldownMinutes, @MaxRunsPerHour, @Priority,
                @TemplateCode, @EndTrigger, @Steps, @RestoreStepSeconds, @Notifications, @RecoveryLabel, @Options, 1, @user, @now, @user, @now)
            """, ct, Parameters(rule, property, user, Now()), tx));
        return await db.ExecuteScalarAsync<long>(Query("SELECT LAST_INSERT_ID()", ct, transaction: tx));
    }

    private static object Parameters(NormalizedRule rule, long property, string user, DateTime now) => new
    {
        property, user, now, rule.Name, rule.Description, rule.Enabled, Mode = ModeName(rule.Mode), Trigger = AlertJson.Write(rule.Trigger),
        Actions = AlertJson.Write(rule.Actions), rule.CooldownMinutes, rule.MaxRunsPerHour, rule.Priority, rule.TemplateCode,
        EndTrigger = rule.EndTrigger is null ? null : AlertJson.Write(rule.EndTrigger), Steps = rule.Steps is null ? null : AlertJson.Write(rule.Steps),
        rule.RestoreStepSeconds, Notifications = rule.Notifications is null ? null : AlertJson.Write(rule.Notifications), rule.RecoveryLabel,
        Options = rule.Options is null ? null : AlertJson.Write(rule.Options),
    };

    internal static Task ResetStateAsync(MySqlConnection db, MySqlTransaction tx, long rule, CancellationToken ct) =>
        db.ExecuteAsync(Query("DELETE FROM automation_rule_state WHERE rule_id = @rule", ct, new { rule }, tx));

    internal static async Task<SettingsRow> SettingsAsync(MySqlConnection db, MySqlTransaction? tx, long property, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<SettingsRow>(Query("""
            SELECT live AS Live, stopped AS Stopped, stopped_at_utc AS StoppedAt, CAST(manual_hold_minutes AS SIGNED) AS ManualHoldMinutes,
                   CAST(latitude AS DOUBLE) AS Latitude, CAST(longitude AS DOUBLE) AS Longitude
            FROM automation_settings WHERE property_id = @property
            """, ct, new { property }, tx)) ?? new SettingsRow(false, false, null, 60, null, null);

    private static Task EnsureSettingsAsync(MySqlConnection db, MySqlTransaction tx, long property, CancellationToken ct) =>
        db.ExecuteAsync(Query("INSERT IGNORE INTO automation_settings (property_id) VALUES (@property)", ct, new { property }, tx));

    /// <summary>Alert incident groups of the property: correlation families, and rule:N for rules without one.</summary>
    private static async Task<IReadOnlyList<AutomationFamily>> FamiliesAsync(MySqlConnection db, long property, CancellationToken ct)
    {
        var rules = await db.QueryAsync<(long Id, string Name, string? Key, string? Title)>(Query("""
            SELECT id, name, correlation_key, incident_title FROM alert_rules WHERE property_id = @property AND deleted_at_utc IS NULL ORDER BY name, id
            """, ct, new { property }));
        return rules.GroupBy(rule => IncidentPlanner.CorrelationKey(rule.Id, rule.Key), StringComparer.Ordinal)
            .Select(group => new AutomationFamily(group.Key, group.First().Title ?? group.First().Name))
            .Where(family => AutomationRules.ValidFamily(family.Key)).ToArray();
    }

    private static AutomationSettingsView View(SettingsRow settings) =>
        new(settings.Live, settings.Stopped, Utc(settings.StoppedAt), (int)settings.ManualHoldMinutes, settings.Latitude, settings.Longitude);

    private static AutomationRuleView View(RuleRow row, SettingsRow settings, IReadOnlyDictionary<long, AutomationTarget> targets)
    {
        var input = row.Input();
        var warnings = new List<string>();
        foreach (var action in input.Actions.Concat((input.Steps ?? []).Where(step => step.Enabled).SelectMany(step => step.Actions)))
        {
            if (!targets.TryGetValue(action.DeviceId, out var target)) warnings.Add("Целево устройство е преместено в друг имот или е премахнато.");
            else if (!target.Eligible) warnings.Add($"{target.Name}: {target.IneligibleReason}");
            else if (!target.AllowAutomation) warnings.Add($"{target.Name} още не разрешава автоматизация; действията му се пропускат.");
        }
        if (input.Mode == AutomationMode.Live && !settings.Live) warnings.Add(NoLiveMessage);
        var mode = AutomationGuards.Effective(input.Mode, settings.Live, settings.Stopped);
        return new AutomationRuleView(row.Id, row.PropertyId, row.Name, row.Description, row.Enabled, input.Mode, mode, input.Trigger, input.Actions,
            (int)row.CooldownMinutes, (int)row.MaxRunsPerHour, (int)row.Priority, row.TemplateCode, row.Revision, Utc(row.CreatedAt), Utc(row.UpdatedAt),
            new AutomationRuleStatus(row.Phase is null ? RulePhase.Inactive : Enum.Parse<RulePhase>(row.Phase, true),
                row.Truth is null ? Truth.Unknown : Enum.Parse<Truth>(row.Truth, true), Utc(row.LastEvaluatedAt), Utc(row.LastFiredAt)),
            warnings.Distinct().ToArray(), input.EndTrigger, input.Steps ?? [], input.RestoreStepSeconds,
            input.EndTrigger is null ? null : input.Notifications ?? new EpisodeNotifications(), input.RecoveryLabel, input.Options);
    }

    private static async Task<ManagementResult?> LockPropertyAsync(MySqlConnection db, MySqlTransaction tx, long property, string user, CancellationToken ct)
    {
        var role = await LockedRoleAsync(db, tx, property, user, ct);
        if (role is null) return ManagementResult.Fail(ManagementStatus.NotFound, "The property is unavailable.");
        return AlertRuleStore.CanConfigure(role) ? null
            : ManagementResult.Fail(ManagementStatus.Forbidden, "Only property Owners, Admins and Operators can change automations.");
    }

    private static async Task<ManagementResult?> LockOwnerAsync(MySqlConnection db, MySqlTransaction tx, long property, string user, string message,
        CancellationToken ct)
    {
        var role = await LockedRoleAsync(db, tx, property, user, ct);
        if (role is null) return ManagementResult.Fail(ManagementStatus.NotFound, "The property is unavailable.");
        return IsOwner(role) ? null : ManagementResult.Fail(ManagementStatus.Forbidden, message);
    }

    private static async Task<string?> LockedRoleAsync(MySqlConnection db, MySqlTransaction tx, long property, string user, CancellationToken ct)
    {
        var exists = await db.ExecuteScalarAsync<long?>(Query(
            "SELECT id FROM properties WHERE id = @property AND deleted_at_utc IS NULL FOR UPDATE", ct, new { property }, tx));
        return exists is null ? null : await PropertyManagementStore.RoleAsync(db, tx, property, user, ct);
    }

    private static Task<RuleRow?> LockRuleAsync(MySqlConnection db, MySqlTransaction tx, long property, long rule, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<RuleRow?>(Query(SelectRules +
            " WHERE r.id = @rule AND r.property_id = @property AND r.deleted_at_utc IS NULL FOR UPDATE", ct, new { rule, property }, tx));

    private Task AuditAsync(MySqlConnection db, MySqlTransaction tx, long property, string actor, string action, long? device, string detail,
        CancellationToken ct) =>
        db.ExecuteAsync(Query("""
            INSERT INTO management_audit(property_id, occurred_at_utc, actor, action, device_id, detail) VALUES (@property, @now, @actor, @action, @device, @detail)
            """, ct, new { property, now = Now(), actor = actor.Length > 64 ? actor[..64] : actor, action, device, detail }, tx));

    private static bool IsOwner(string? role) => role?.ToUpperInvariant() == "OWNER";
    private DateTime Now() => clock.GetUtcNow().UtcDateTime;
    private static ManagementResult Invalid(string message) => ManagementResult.Fail(ManagementStatus.Invalid, message);
    private static ManagementResult Conflict() =>
        ManagementResult.Fail(ManagementStatus.Conflict, "Someone changed this automation in the meantime. Reload it and try again.");

    internal static string ModeName(AutomationMode mode) => mode == AutomationMode.Live ? "live" : "simulate";

    internal static string ResultName(AutomationResult result) => result switch
    {
        AutomationResult.WouldRun => "would_run",
        AutomationResult.WouldRestore => "would_restore",
        AutomationResult.Sent => "sent",
        AutomationResult.Confirmed => "confirmed",
        AutomationResult.Failed => "failed",
        _ => "skipped",
    };

    internal static AutomationResult ParseResult(string value) => value switch
    {
        "would_run" => AutomationResult.WouldRun,
        "would_restore" => AutomationResult.WouldRestore,
        "sent" => AutomationResult.Sent,
        "confirmed" => AutomationResult.Confirmed,
        "failed" => AutomationResult.Failed,
        _ => AutomationResult.Skipped,
    };

    internal const string SelectRules = """
        SELECT r.id AS Id, r.property_id AS PropertyId, r.name AS Name, r.description AS Description, r.enabled AS Enabled, r.mode AS Mode,
               r.trigger_definition AS TriggerDefinition, r.actions AS Actions, CAST(r.cooldown_minutes AS SIGNED) AS CooldownMinutes,
               CAST(r.max_runs_per_hour AS SIGNED) AS MaxRunsPerHour, CAST(r.priority AS SIGNED) AS Priority, r.template_code AS TemplateCode,
               r.revision AS Revision, r.created_at_utc AS CreatedAt, r.updated_at_utc AS UpdatedAt,
               s.phase AS Phase, s.truth AS Truth, s.last_evaluated_at_utc AS LastEvaluatedAt, s.last_fired_at_utc AS LastFiredAt,
               r.end_trigger AS EndTrigger, r.steps AS Steps, CAST(r.restore_step_seconds AS SIGNED) AS RestoreStepSeconds,
               r.episode_notifications AS EpisodeNotifications, r.recovery_label AS RecoveryLabel, r.episode_options AS EpisodeOptions
        FROM automation_rules r LEFT JOIN automation_rule_state s ON s.rule_id = r.id AND s.trigger_key = 'start'
        """;

    internal sealed record RuleRow(long Id, long PropertyId, string Name, string? Description, bool Enabled, string Mode, string TriggerDefinition,
        string Actions, long CooldownMinutes, long MaxRunsPerHour, long Priority, string? TemplateCode, int Revision, DateTime CreatedAt,
        DateTime UpdatedAt, string? Phase, string? Truth, DateTime? LastEvaluatedAt, DateTime? LastFiredAt, string? EndTrigger, string? Steps,
        long RestoreStepSeconds, string? EpisodeNotifications, string? RecoveryLabel, string? EpisodeOptions)
    {
        public AutomationRuleInput Input() => new(Name, Description, Enabled, Mode == "live" ? AutomationMode.Live : AutomationMode.Simulate,
            AlertJson.Read<AutomationTrigger>(TriggerDefinition)!, AlertJson.Read<AutomationAction[]>(Actions) ?? [], (int)CooldownMinutes,
            (int)MaxRunsPerHour, (int)Priority, TemplateCode, Revision, AlertJson.Read<AutomationTrigger>(EndTrigger),
            AlertJson.Read<AutomationStep[]>(Steps), (int)RestoreStepSeconds, AlertJson.Read<EpisodeNotifications>(EpisodeNotifications), RecoveryLabel,
            AlertJson.Read<EpisodeOptions>(EpisodeOptions));
    }

    internal sealed record SettingsRow(bool Live, bool Stopped, DateTime? StoppedAt, long ManualHoldMinutes, double? Latitude, double? Longitude);
    private sealed record DeviceSettings(bool Allow, long MinOn, long MinOff, string Kind, string Provider);
    private sealed record RunRow(long Id, long RuleId, string RuleName, string FireId, DateTime OccurredAt, string TriggerKind, string? TriggerDetail,
        long ActionIndex, long DeviceId, string DeviceName, string Operation, string Value, string Mode, string Result, string? Reason,
        string? ReasonDetail, DateTime? ResolvedAt, long? EpisodeId, string Phase);
    private sealed record EpisodeRow(long Id, long RuleId, string RuleName, string Mode, string Status, DateTime StartedAt, DateTime? EndDetectedAt,
        DateTime? ClosedAt, string? CloseReason, int Interruptions, string? RecoveryLabel, string? EndTrigger, string? EffectStatus, DateTime? EffectDueAt,
        string? EffectDetail, double? LoadWatts);
}
