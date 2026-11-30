using System.Text.Json;
using Dapper;
using HomeAutomation.Infrastructure.MySql;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Daikin;

/// <summary>One bar: a 2-hour slot, a day or a Monday–Sunday week, in the property's local time.</summary>
public sealed record HeatPumpEnergyPoint(DateTime LocalStart, DateTime LocalEnd, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    decimal? ElectricalKwh, decimal? HeatKwh, decimal? Cop, bool Preliminary);
public sealed record HeatPumpEnergyTotals(decimal? ElectricalKwh, decimal? HeatKwh, decimal? Cop, bool Preliminary);
public sealed record HeatPumpRawBucket(int Index, DateTime LocalStart, DateTime LocalEnd, decimal? Value);
public sealed record HeatPumpRawSeries(string Kind, string Array, IReadOnlyList<HeatPumpRawBucket> Buckets);
/// <param name="HeatAvailable">A heat series exists for the device; without it COP is never computed.</param>
/// <param name="Raw">The latest d/w/m arrays with their assumed labels, for checking the interpretation against the Onecta app.</param>
public sealed record HeatPumpEnergyView(string Resolution, string TimeZone, DateOnly From, DateOnly To, bool HeatAvailable,
    IReadOnlyList<HeatPumpEnergyPoint> Points, HeatPumpEnergyTotals Totals, DateTimeOffset? SourceAt,
    IReadOnlyList<HeatPumpRawSeries>? Raw = null, IReadOnlyList<string>? ConsumptionKeys = null);

internal sealed record EnergySlot(string Kind, string Resolution, DateTime LocalStart, DateTime LocalEnd, DateTimeOffset StartUtc,
    DateTimeOffset EndUtc, decimal Value, bool Preliminary, char Array, int Index);

/// <summary>
/// Labels and aggregates ONECTA heat-pump consumption buckets. The arrays hold the previous period then the current period:
/// d = yesterday and today in twelve local two-hour slots each, w = last week and this week Monday–Sunday, m = last year and
/// this year January–December. "Today" is the property-local date of the device's source time, so a poll just after midnight
/// whose data predates midnight still labels the old day. Daikin counts by local clock, so a DST day keeps twelve two-hour
/// slots; in zones that change at an odd hour (Europe/Sofia at 03:00/04:00) no slot boundary is skipped or repeated, and the
/// 02:00–04:00 slot lasts one or three real hours, which its UTC start and end record.
/// </summary>
internal static class HeatPumpEnergy
{
    public const string Electrical = "electricalHeating";
    public const string Heat = "heatProduced";

    /// <summary>The UTC instant of a local wall-clock time: a skipped time moves forward, a repeated time takes its first occurrence.</summary>
    public static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    public static DateTime Monday(DateTime date) => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>The local start and end of every bucket of one array, relative to the local "today".</summary>
    public static IReadOnlyList<(int Index, DateTime Start, DateTime End)> Buckets(char array, DateTime today) => array switch
    {
        'd' => Enumerable.Range(0, 24).Select(index =>
        {
            var start = today.Date.AddDays(index < 12 ? -1 : 0).AddHours(index % 12 * 2);
            return (index, start, start.AddHours(2));
        }).ToArray(),
        'w' => Enumerable.Range(0, 14).Select(index =>
        {
            var start = Monday(today).AddDays(index - 7);
            return (index, start, start.AddDays(1));
        }).ToArray(),
        'm' => Enumerable.Range(0, 24).Select(index =>
        {
            var start = new DateTime(today.Year - (index < 12 ? 1 : 0), index % 12 + 1, 1);
            return (index, start, start.AddMonths(1));
        }).ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(array)),
    };

    private static readonly (char Array, string Resolution)[] Arrays = [('d', "2h"), ('w', "day"), ('m', "month")];

    private static IEnumerable<(string Kind, char Array, decimal?[] Values)> Series(DaikinConsumption consumption)
    {
        foreach (var (kind, series) in new[] { (Electrical, consumption.ElectricalHeating), (Heat, consumption.HeatProduced) })
        {
            if (series is null) continue;
            if (series.D is { } d) yield return (kind, 'd', d);
            if (series.W is { } w) yield return (kind, 'w', w);
            if (series.M is { } m) yield return (kind, 'm', m);
        }
    }

    /// <summary>Every published bucket as a slot. Null buckets are skipped; a bucket not yet closed at the source time is preliminary.</summary>
    public static IReadOnlyList<EnergySlot> Slots(DaikinConsumption consumption, DateTimeOffset sourceTime, TimeZoneInfo zone)
    {
        var now = TimeZoneInfo.ConvertTime(sourceTime, zone).DateTime;
        var slots = new List<EnergySlot>();
        foreach (var (kind, array, values) in Series(consumption))
        {
            var resolution = Arrays.Single(item => item.Array == array).Resolution;
            foreach (var (index, start, end) in Buckets(array, now.Date))
                if (values[index] is { } value && start <= now)
                    slots.Add(new(kind, resolution, start, end, ToUtc(start, zone), ToUtc(end, zone), value, end > now, array, index));
        }
        return slots;
    }

    public static IReadOnlyList<HeatPumpRawSeries> Raw(DaikinConsumption consumption, DateTimeOffset sourceTime, TimeZoneInfo zone)
    {
        var today = TimeZoneInfo.ConvertTime(sourceTime, zone).Date;
        return Series(consumption).Select(series => new HeatPumpRawSeries(series.Kind, series.Array.ToString(),
            Buckets(series.Array, today).Select(bucket => new HeatPumpRawBucket(bucket.Index, bucket.Start, bucket.End, series.Values[bucket.Index]))
                .ToArray())).ToArray();
    }

    public static decimal? Cop(decimal? electrical, decimal? heat) =>
        heat is { } produced && electrical is > 0 and var used ? Math.Round(produced / used, 2) : null;

    /// <summary>
    /// A day's value of one kind: the sum of its twelve 2-hour slots when they are complete (or it is today), otherwise the
    /// provider's own daily value from w, otherwise the partial sum, marked preliminary.
    /// </summary>
    private static (decimal? Value, bool Preliminary) Day(IReadOnlyList<EnergySlot> rows, string kind, DateTime date, DateTime today)
    {
        var slots = rows.Where(row => row.Kind == kind && row.Resolution == "2h" && row.LocalStart.Date == date).ToArray();
        var daily = rows.FirstOrDefault(row => row.Kind == kind && row.Resolution == "day" && row.LocalStart.Date == date);
        if (slots.Length == 12 || slots.Length > 0 && date >= today)
            return (slots.Sum(slot => slot.Value), date >= today || slots.Any(slot => slot.Preliminary));
        if (daily is not null) return (daily.Value, daily.Preliminary || date >= today);
        return slots.Length > 0 ? (slots.Sum(slot => slot.Value), true) : (null, false);
    }

    public static (IReadOnlyList<HeatPumpEnergyPoint> Points, HeatPumpEnergyTotals Totals) Aggregate(IReadOnlyList<EnergySlot> rows,
        string resolution, DateOnly from, DateOnly to, TimeZoneInfo zone, DateTime today)
    {
        var points = new List<HeatPumpEnergyPoint>();
        var first = from.ToDateTime(TimeOnly.MinValue);
        var last = to.ToDateTime(TimeOnly.MinValue);
        HeatPumpEnergyPoint Point(DateTime start, DateTime end, decimal? electrical, decimal? heat, bool preliminary) =>
            new(start, end, ToUtc(start, zone), ToUtc(end, zone), electrical, heat, Cop(electrical, heat), preliminary);

        if (resolution == "2h")
        {
            foreach (var group in rows.Where(row => row.Resolution == "2h" && row.LocalStart.Date >= first && row.LocalStart.Date <= last)
                         .GroupBy(row => row.LocalStart).OrderBy(group => group.Key))
            {
                var electrical = group.FirstOrDefault(row => row.Kind == Electrical);
                var heat = group.FirstOrDefault(row => row.Kind == Heat);
                points.Add(Point(group.Key, group.Key.AddHours(2), electrical?.Value, heat?.Value, group.Any(row => row.Preliminary)));
            }
        }
        else
        {
            var days = new List<(DateTime Date, decimal? Electrical, decimal? Heat, bool Preliminary)>();
            var start = resolution == "week" ? Monday(first) : first;
            var end = resolution == "week" ? Monday(last).AddDays(6) : last;
            for (var date = start; date <= end; date = date.AddDays(1))
            {
                var electrical = Day(rows, Electrical, date, today);
                var heat = Day(rows, Heat, date, today);
                days.Add((date, electrical.Value, heat.Value, electrical.Preliminary || heat.Preliminary || date >= today));
            }
            if (resolution == "day")
                points.AddRange(days.Where(day => day.Electrical is not null || day.Heat is not null)
                    .Select(day => Point(day.Date, day.Date.AddDays(1), day.Electrical, day.Heat, day.Preliminary)));
            else
                foreach (var week in days.GroupBy(day => Monday(day.Date)))
                {
                    var known = week.Where(day => day.Electrical is not null || day.Heat is not null).ToArray();
                    if (known.Length == 0) continue;
                    decimal? Sum(Func<(DateTime Date, decimal? Electrical, decimal? Heat, bool Preliminary), decimal?> pick) =>
                        known.Any(day => pick(day) is not null) ? known.Sum(day => pick(day) ?? 0) : null;
                    points.Add(Point(week.Key, week.Key.AddDays(7), Sum(day => day.Electrical), Sum(day => day.Heat),
                        week.Any(day => day.Preliminary) || known.Length < 7));
                }
        }

        var electricalTotal = points.Any(point => point.ElectricalKwh is not null) ? points.Sum(point => point.ElectricalKwh ?? 0) : (decimal?)null;
        var heatTotal = points.Any(point => point.HeatKwh is not null) ? points.Sum(point => point.HeatKwh ?? 0) : (decimal?)null;
        return (points, new(electricalTotal, heatTotal, Cop(electricalTotal, heatTotal), points.Any(point => point.Preliminary)));
    }
}

/// <summary>Persists and reads heat-pump energy buckets (migration 024). Writes happen inside the normal poll; reads never call ONECTA.</summary>
internal sealed class HeatPumpEnergyStore(Database database, Migrations migrations, TimeProvider clock)
{
    public Task<bool> ReadyAsync(CancellationToken ct) => migrations.VerifyHeatPumpEnergyAsync(ct);

    /// <summary>Upserts every published bucket of an assigned heat pump in its property's time zone. Returns the slots written.</summary>
    public async Task<int> SaveAsync(string deviceKey, DaikinDevice device, CancellationToken ct)
    {
        if (device.Consumption is not { } consumption || !await ReadyAsync(ct)) return 0;
        await using var db = await database.OpenAsync(ct);
        var zoneId = await db.QuerySingleOrDefaultAsync<string>(Query("""
            SELECT p.time_zone FROM daikin_devices d JOIN properties p ON p.id=d.property_id WHERE d.public_id=@deviceKey
            """, ct, new { deviceKey }));
        if (zoneId is null) return 0;
        var slots = HeatPumpEnergy.Slots(consumption, device.SourceAt ?? device.ObservedAt, TimeZoneInfo.FindSystemTimeZoneById(zoneId));
        if (slots.Count == 0) return 0;
        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(Query("""
            INSERT INTO heatpump_energy_slots(device_key,kind,resolution,local_start,start_utc,end_utc,value_kwh,preliminary,
                source_array,source_index,updated_at_utc)
            VALUES(@DeviceKey,@Kind,@Resolution,@LocalStart,@StartUtc,@EndUtc,@Value,@Preliminary,@Array,@Index,@Now) AS incoming
            ON DUPLICATE KEY UPDATE start_utc=incoming.start_utc,end_utc=incoming.end_utc,value_kwh=incoming.value_kwh,
                preliminary=incoming.preliminary,source_array=incoming.source_array,source_index=incoming.source_index,
                updated_at_utc=incoming.updated_at_utc
            """, ct, slots.Select(slot => new
            {
                DeviceKey = deviceKey, slot.Kind, slot.Resolution, slot.LocalStart, StartUtc = slot.StartUtc.UtcDateTime,
                EndUtc = slot.EndUtc.UtcDateTime, slot.Value, slot.Preliminary, Array = slot.Array.ToString(), slot.Index, Now = now
            }), tx));
        await tx.CommitAsync(ct);
        return slots.Count;
    }

    /// <summary>The view for a heat pump assigned to the property, or null when there is none.</summary>
    public async Task<HeatPumpEnergyView?> ReadAsync(long property, string deviceKey, string resolution, DateOnly? from, DateOnly? to,
        bool includeRaw, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var device = await db.QuerySingleOrDefaultAsync<DeviceRow>(Query("""
            SELECT d.snapshot AS Snapshot, p.time_zone AS TimeZone FROM daikin_devices d JOIN properties p ON p.id=d.property_id
            WHERE d.public_id=@deviceKey AND d.property_id=@property
            """, ct, new { deviceKey, property }));
        var snapshot = device?.Snapshot is { } json ? JsonSerializer.Deserialize<DaikinDevice>(json) : null;
        if (device is null || snapshot?.Equipment != DaikinEquipment.HeatPump) return null;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(device.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        var last = to ?? today;
        var first = from ?? (resolution == "week" ? DateOnly.FromDateTime(HeatPumpEnergy.Monday(last.ToDateTime(TimeOnly.MinValue))).AddDays(-49)
            : last.AddDays(-6));
        if (first > last || last.DayNumber - first.DayNumber > 400) throw new ArgumentOutOfRangeException(nameof(from));
        var rangeStart = resolution == "week" ? HeatPumpEnergy.Monday(first.ToDateTime(TimeOnly.MinValue)) : first.ToDateTime(TimeOnly.MinValue);
        var rangeEnd = (resolution == "week" ? HeatPumpEnergy.Monday(last.ToDateTime(TimeOnly.MinValue)).AddDays(7) : last.ToDateTime(TimeOnly.MinValue).AddDays(1));
        var rows = (await db.QueryAsync<SlotRow>(Query("""
            SELECT kind AS Kind,resolution AS Resolution,local_start AS LocalStart,start_utc AS StartUtc,end_utc AS EndUtc,
                   value_kwh AS Value,preliminary AS Preliminary,source_array AS SourceArray,source_index AS SourceIndex
            FROM heatpump_energy_slots
            WHERE device_key=@deviceKey AND resolution IN ('2h','day') AND local_start>=@rangeStart AND local_start<@rangeEnd
            """, ct, new { deviceKey, rangeStart, rangeEnd }))).Select(row => row.Slot()).ToArray();
        var (points, totals) = HeatPumpEnergy.Aggregate(rows, resolution, first, last, zone, today.ToDateTime(TimeOnly.MinValue));
        var heatAvailable = snapshot.Consumption?.HeatProduced is not null || await db.ExecuteScalarAsync<bool>(Query("""
            SELECT EXISTS(SELECT 1 FROM heatpump_energy_slots WHERE device_key=@deviceKey AND kind='heatProduced')
            """, ct, new { deviceKey }));
        var sourceAt = snapshot.SourceAt ?? snapshot.ObservedAt;
        return new(resolution, device.TimeZone, first, last, heatAvailable, points, totals, sourceAt,
            includeRaw && snapshot.Consumption is { } consumption ? HeatPumpEnergy.Raw(consumption, sourceAt, zone) : null,
            includeRaw ? snapshot.Consumption?.Keys : null);
    }

    private sealed record DeviceRow(string? Snapshot, string TimeZone);
    private sealed record SlotRow(string Kind, string Resolution, DateTime LocalStart, DateTime StartUtc, DateTime EndUtc, decimal Value,
        bool Preliminary, string SourceArray, byte SourceIndex)
    {
        public EnergySlot Slot() => new(Kind, Resolution, LocalStart, Resolution == "2h" ? LocalStart.AddHours(2) : LocalStart.AddDays(1),
            new DateTimeOffset(StartUtc, TimeSpan.Zero), new DateTimeOffset(EndUtc, TimeSpan.Zero), Value, Preliminary, SourceArray[0], SourceIndex);
    }
}
