using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

/// <summary>
/// Writes one notification for every member of a property, routed by each member's preferences as alert notifications are: an in-app
/// recipient row and a pending delivery per optional channel. Notifications without an incident (migration 030) carry a category and a link.
/// </summary>
internal static class NotificationWriter
{
    public static async Task<long> CreateAsync(MySqlConnection db, MySqlTransaction tx, long property, long? incident, long? eventId, NotificationKind kind,
        AlertSeverity severity, string title, string body, string category, string? link, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecuteAsync(Query("""
            INSERT INTO notifications (property_id, incident_id, event_id, kind, severity, title, body, created_at_utc, category, link)
            VALUES (@property, @incident, @eventId, @kind, @severity, @title, @body, @now, @category, @link)
            """, ct, new
        {
            property, incident, eventId, kind = kind.ToString().ToLowerInvariant(), severity = AlertJson.Severity(severity), title = Truncate(title, 160),
            body = Truncate(body, 500), now = now.UtcDateTime, category, link,
        }, tx));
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
        return id;
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";
}
