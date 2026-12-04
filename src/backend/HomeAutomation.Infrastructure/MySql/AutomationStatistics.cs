using Dapper;
using HomeAutomation.Application;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

/// <summary>
/// Episode statistics from the stored episodes and snapshots: how many episodes started in a period, how long their power-on changes were
/// applied (from the change to its restore, or to the episode's close) and the estimated energy (the episode's load power × that time).
/// Simulated episodes count the time the device would have been on.
/// </summary>
internal static class AutomationStatistics
{
    internal sealed record Interval(long RuleId, long EpisodeId, string Mode, DateTimeOffset StartedAt, DateTimeOffset? OnAt, DateTimeOffset? OffAt,
        double? LoadWatts);

    public static async Task<IReadOnlyList<Interval>> ReadAsync(MySqlConnection db, long property, long[]? rules, DateTimeOffset from, DateTimeOffset to,
        DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.QueryAsync<Row>(Query($"""
            SELECT e.rule_id AS RuleId, e.id AS EpisodeId, e.mode AS Mode, e.started_at_utc AS StartedAt, e.load_watts AS LoadWatts,
                   MIN(s.applied_at_utc) AS OnAt, MAX(COALESCE(s.restored_at_utc, e.closed_at_utc)) AS OffAt
            FROM automation_episodes e
            LEFT JOIN automation_snapshots s ON s.episode_id = e.id AND s.operation = 'power' AND s.applied_value = 'on'
            WHERE e.property_id = @property {(rules is null ? "" : "AND e.rule_id IN @rules")}
              AND (e.close_reason IS NULL OR e.close_reason <> 'notStarted')
              AND e.started_at_utc < @to AND (e.closed_at_utc IS NULL OR e.closed_at_utc >= @from)
            GROUP BY e.id
            """, ct, new { property, rules, from = from.UtcDateTime, to = to.UtcDateTime }));
        return rows.Select(row => new Interval(row.RuleId, row.EpisodeId, row.Mode, Utc(row.StartedAt), Utc(row.OnAt), Utc(row.OffAt), row.LoadWatts))
            .ToArray();
    }

    public static AutomationStatsPeriod Period(IReadOnlyList<Interval> intervals, long? rule, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
    {
        var selected = intervals.Where(item => rule is null || item.RuleId == rule).ToArray();
        var episodes = selected.Count(item => item.StartedAt >= from && item.StartedAt < to);
        double hours = 0, kwh = 0;
        var known = false;
        foreach (var item in selected)
        {
            if (item.OnAt is not { } on) continue;
            var off = item.OffAt ?? now;
            var start = on > from ? on : from;
            var end = off < to ? off : to;
            if (end <= start) continue;
            var span = (end - start).TotalHours;
            hours += span;
            if (item.LoadWatts is { } watts) { kwh += span * watts / 1000; known = true; }
        }
        return new AutomationStatsPeriod(from, to, episodes, Math.Round(hours, 3), known ? Math.Round(kwh, 3) : null);
    }

    private sealed record Row(long RuleId, long EpisodeId, string Mode, DateTime StartedAt, double? LoadWatts, DateTime? OnAt, DateTime? OffAt);
}
