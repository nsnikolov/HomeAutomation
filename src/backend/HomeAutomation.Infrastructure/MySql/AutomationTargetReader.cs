using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

/// <summary>
/// Every current device of a property as an automation sees it: the provider-neutral settings from the device row and the facts a provider
/// control reports. A device without a control, or read-only equipment (Altherma, Tuya, Growatt), is listed as not eligible.
/// </summary>
internal static class AutomationTargetReader
{
    public static async Task<IReadOnlyList<AutomationTarget>> LoadAsync(MySqlConnection db, MySqlTransaction? tx, long property,
        IEnumerable<IAutomationDeviceControl> controls, CancellationToken ct)
    {
        var devices = (await db.QueryAsync<DeviceRow>(Query("""
            SELECT d.id AS Id, COALESCE(d.display_name, d.name) AS Name, d.kind AS Kind, d.allow_automation AS AllowAutomation,
                   CAST(d.min_on_minutes AS SIGNED) AS MinOn, CAST(d.min_off_minutes AS SIGNED) AS MinOff,
                   COALESCE((SELECT MIN(c.provider_code) FROM provider_bindings b JOIN integration_connections c ON c.id = b.connection_id
                             WHERE b.device_id = d.id), 'unknown') AS Provider
            FROM devices d
            WHERE d.property_id = @property AND d.retired_at_utc IS NULL AND d.inventory_key NOT LIKE 'simulator:%'
            ORDER BY Name, d.id
            """, ct, new { property }, tx))).ToArray();
        var facts = new Dictionary<long, ProviderTargetFacts>();
        foreach (var control in controls)
            foreach (var fact in await control.TargetsAsync(property, ct))
                facts[fact.DeviceId] = fact;

        // When the power state last changed, only for devices with a minimum on or off time.
        var timed = devices.Where(device => (device.MinOn > 0 || device.MinOff > 0) && facts.ContainsKey(device.Id)).Select(device => device.Id).ToArray();
        var powerSince = await PowerSinceAsync(db, tx, property, timed, ct);

        return devices.Select(device =>
        {
            var never = AutomationRules.NeverTargetReason(device.Provider, device.Kind);
            facts.TryGetValue(device.Id, out var fact);
            var state = fact?.State ?? new AutomationDeviceState();
            if (powerSince.TryGetValue(device.Id, out var since)) state = state with { PowerSince = since };
            return new AutomationTarget(device.Id, device.Name, device.Provider, device.Kind, fact?.PublicId, never is null && fact is not null,
                never ?? (fact is null ? "This device has no controls that automations can use." : null), device.AllowAutomation, (int)device.MinOn,
                (int)device.MinOff, fact?.Online ?? false, fact?.WritesEnabled ?? false, fact?.Capabilities ?? [], state, fact?.LastManualCommandAt,
                fact?.StateLifetimeMinutes ?? 60);
        }).ToArray();
    }

    /// <summary>The first sample of the current on/off state, from the device's SwitchOn series (bounded to the last 7 days).</summary>
    private static async Task<Dictionary<long, DateTimeOffset>> PowerSinceAsync(MySqlConnection db, MySqlTransaction? tx, long property,
        long[] devices, CancellationToken ct)
    {
        var result = new Dictionary<long, DateTimeOffset>();
        if (devices.Length == 0) return result;
        var series = await db.QueryAsync<(long Device, long Series)>(Query("""
            SELECT e.device_id, s.id FROM device_endpoints e JOIN telemetry_series s ON s.endpoint_id = e.id
            WHERE e.property_id = @property AND e.device_id IN @devices AND s.metric = 'SwitchOn' AND s.source_key <> 'simulator'
            """, ct, new { property, devices }, tx));
        foreach (var (device, id) in series)
        {
            var samples = (await db.QueryAsync<(DateTime At, bool? On)>(Query("""
                SELECT observed_at_utc, boolean_value FROM telemetry_samples
                WHERE series_id = @id AND observed_at_utc >= UTC_TIMESTAMP(6) - INTERVAL 7 DAY ORDER BY observed_at_utc DESC LIMIT 2000
                """, ct, new { id }, tx))).ToArray();
            if (samples.Length == 0) continue;
            var current = samples[0].On;
            var since = samples[0].At;
            foreach (var sample in samples)
            {
                if (sample.On != current) break;
                since = sample.At;
            }
            var at = Utc(since);
            if (!result.TryGetValue(device, out var existing) || at > existing) result[device] = at;
        }
        return result;
    }

    private sealed record DeviceRow(long Id, string Name, string Kind, bool AllowAutomation, long MinOn, long MinOff, string Provider);
}
