using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

/// <summary>
/// History of the daily totals a device measures itself (<c>device_energy_measured_days</c>, migration 032; the eWeLink
/// relays' hundredDaysKwh archive and app exports). They exist only per property-local day: hours are never invented. A day
/// counts for one physical device only when a single assignment covers the whole day; a day with a device change or an
/// unassigned part keeps no value, because a daily total cannot be split by time (counter energy is split at the boundary
/// instead). Today, still open, has no measured value. Estimates from power stay separate (prompt 0095).
/// </summary>
internal static class MeasuredDailyHistory
{
    public const string Basis = "providerDaily";
    public const string Source = "ewelink-daily";

    /// <summary>One device over an interval: a logical assignment, or the whole history for a physical device.</summary>
    internal sealed record Owner(long DeviceId, TimeWindow Interval);

    internal sealed record Day(DateOnly Date, TimeWindow Window, HistoryEnergy Energy, IReadOnlyList<string> Flags);

    public static IReadOnlyList<Day> Days(IReadOnlyList<(TimeWindow Window, DateOnly? Date)> windows, IReadOnlyList<Owner> owners,
        IReadOnlyDictionary<(long Device, DateOnly Date), decimal> measured, DateTime now)
    {
        var days = new List<Day>(windows.Count);
        foreach (var (window, date) in windows)
        {
            var day = date ?? throw new ArgumentException("Measured daily history needs daily windows.", nameof(windows));
            Day Of(string status, double? wh, params string[] flags) => new(day, window, new(status, Basis, wh, null, null), flags);
            if (window.End > now)
            {
                days.Add(Of("noData", null, "partialPeriod"));
                continue;
            }
            var overlapping = owners.Where(owner => owner.Interval.Start < window.End && owner.Interval.End > window.Start).ToList();
            if (overlapping.Count == 0) days.Add(Of("noData", null, "unassigned"));
            else if (overlapping.Select(owner => owner.DeviceId).Distinct().Count() > 1) days.Add(Of("incomplete", null, "deviceReplaced"));
            else if (!overlapping.Any(owner => owner.Interval.Start <= window.Start && owner.Interval.End >= window.End))
                days.Add(Of("incomplete", null, "unassigned"));
            else days.Add(measured.TryGetValue((overlapping[0].DeviceId, day), out var kwh)
                ? Of("measured", (double)(kwh * 1000m))
                : Of("noData", null));
        }
        return days;
    }

    /// <summary>A daily bucket whose only content is the measured total: covered completely when measured, otherwise not at all.</summary>
    public static HistoryBucket Bucket(Day day, DateTime now, int recomputeHours)
    {
        var measured = day.Energy.Status == "measured";
        var quality = measured ? "complete" : day.Energy.Status == "incomplete" ? "incomplete" : "noData";
        var duration = day.Window.Duration.TotalSeconds;
        return new HistoryBucket(Utc(day.Window.Start), Utc(day.Window.End), day.Date, duration, quality, measured ? 1 : 0,
            measured ? duration : 0, 0, null, null, null, null, null, null, null, null, null, day.Energy,
            day.Window.End > now.AddHours(-recomputeHours), day.Flags, []);
    }

    public static HistoryDailySummary Summary(IEnumerable<Day> days)
    {
        var list = days.ToList();
        var measured = list.Where(day => day.Energy.Status == "measured").ToList();
        return new(measured.Count == 0 ? null : Math.Round(measured.Sum(day => day.Energy.Wh!.Value), 3), measured.Count, list.Count - measured.Count);
    }

    /// <summary>Which of the devices have at least one measured day.</summary>
    public static async Task<HashSet<long>> DevicesAsync(MySqlConnection db, IReadOnlyCollection<long> devices, CancellationToken ct)
    {
        if (devices.Count == 0) return [];
        return (await db.QueryAsync<long>(Query(
            "SELECT DISTINCT device_id FROM device_energy_measured_days WHERE device_id IN @devices", ct, new { devices }))).ToHashSet();
    }

    /// <summary>Current devices of the property with measured days, with their names, for the series list.</summary>
    public static async Task<IReadOnlyList<(long DeviceId, string DeviceName)>> PropertyDevicesAsync(MySqlConnection db, long propertyId,
        CancellationToken ct) =>
        (await db.QueryAsync<(long, string)>(Query("""
            SELECT d.id, COALESCE(d.display_name, d.name) FROM devices d
            WHERE d.property_id=@propertyId AND d.retired_at_utc IS NULL
              AND EXISTS (SELECT 1 FROM device_energy_measured_days m WHERE m.device_id=d.id)
            ORDER BY d.id
            """, ct, new { propertyId }))).ToList();

    /// <summary>Endpoints of devices with measured days, so a logical channel lists Energy for them.</summary>
    public static async Task<IReadOnlyList<(long DeviceId, long EndpointId)>> EndpointsAsync(MySqlConnection db, MySqlTransaction? tx,
        long propertyId, CancellationToken ct)
    {
        try
        {
            return (await db.QueryAsync<(long, long)>(Query("""
                SELECT e.device_id, e.id FROM device_endpoints e
                WHERE e.property_id=@propertyId AND EXISTS (SELECT 1 FROM device_energy_measured_days m WHERE m.device_id=e.device_id)
                """, ct, new { propertyId }, tx))).ToList();
        }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
        {
            return [];
        }
    }
}
