using System.Globalization;
using Microsoft.Extensions.Logging;

namespace HomeAutomation.Infrastructure.Ewelink;

/// <summary>One decoded day of <c>hundredDaysKwhData</c>: index 0 is today (still open) in the property's time zone.</summary>
public sealed record EwelinkEnergyHistoryDay(int Index, string Date, string Group, double Kwh);

/// <summary>
/// The result of one manual <c>hundredDaysKwh</c> probe (prompts 0093, 0094). Statuses: ok, deviceUnavailable (CoolKit 504),
/// rejected (another CoolKit code), timeout (no acknowledgement in 4 s), noData (acknowledged, no data in 10 s), busy
/// (the account socket was occupied) and invalidData (data that does not decode). <see cref="ClosedKwh"/> sums the closed
/// days (index 1 onward). <see cref="Archived"/> is true when the closed days were also stored (the archive is enabled).
/// </summary>
public sealed record EwelinkEnergyHistoryProbe(string Status, int? ProviderCode, string? Raw, int? Length,
    IReadOnlyList<EwelinkEnergyHistoryDay> Days, double? Last7Kwh, double? Last30Kwh, double? Last100Kwh, string? DecodeError,
    string DateRule, double? DeviceTimeZone, DateTimeOffset RequestedAt, double? ClosedKwh = null, bool Archived = false);

/// <summary>
/// Decodes <c>hundredDaysKwhData</c> (UIID 5/32, verified against the eWeLink app export on 2026-12-31 for PSF-X67): 100 groups of
/// three bytes b0 b1 b2 written as six hexadecimal characters, newest first. kWh = b0 + b1 / 10 + b2 / 100, where b0 is the whole
/// kilowatt-hours and b1 and b2 are one decimal digit each (0–9). Index 0 is today, still open; index i is today − i days.
/// </summary>
public static class EwelinkEnergyHistory
{
    public const int CharactersPerDay = 6;
    public const int MaximumDays = 100;
    public const string DefaultZone = "Europe/Sofia";

    public sealed record Decoded(IReadOnlyList<(string Group, double Kwh)> Days, string? Error);

    /// <summary>
    /// Never throws: empty, incomplete (length not a multiple of six), too long, non-hexadecimal data or a tenths or hundredths byte
    /// above 9 is an error.
    /// </summary>
    public static Decoded Decode(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return new([], "empty");
        if (raw.Length % CharactersPerDay != 0) return new([], "incompleteData");
        if (raw.Length > CharactersPerDay * MaximumDays) return new([], "tooLong");
        if (!raw.All(char.IsAsciiHexDigit)) return new([], "invalidCharacters");
        var days = new List<(string, double)>(raw.Length / CharactersPerDay);
        for (var start = 0; start < raw.Length; start += CharactersPerDay)
        {
            var group = raw.Substring(start, CharactersPerDay);
            var whole = Byte(group, 0);
            var tenths = Byte(group, 2);
            var hundredths = Byte(group, 4);
            if (tenths > 9 || hundredths > 9) return new([], "invalidDigits");
            days.Add((group, (whole * 100 + tenths * 10 + hundredths) / 100d));
        }
        return new(days, null);
    }

    private static int Byte(string group, int offset) =>
        int.Parse(group.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    public static double Sum(IEnumerable<(string Group, double Kwh)> days, int count) =>
        Math.Round(days.Take(count).Sum(day => day.Kwh), 2);

    /// <summary>The property-local date of today at <paramref name="at"/>.</summary>
    public static DateOnly Today(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    /// <summary>The local date of index <paramref name="index"/>: today at <paramref name="at"/> minus the index, in days.</summary>
    public static DateOnly DateOf(DateTimeOffset at, TimeZoneInfo zone, int index) => Today(at, zone).AddDays(-index);

    /// <summary>The closed days (index 1 onward) with their local dates, for storage; today's open day is never included.</summary>
    public static IReadOnlyList<EwelinkMeasuredDay> ClosedDays(Decoded decoded, DateTimeOffset at, TimeZoneInfo zone) =>
        decoded.Error is not null ? [] : decoded.Days.Select((day, index) => (day, index)).Skip(1)
            .Select(item => new EwelinkMeasuredDay(DateOf(at, zone, item.index), (decimal)Math.Round(item.day.Kwh, 2))).ToArray();

    public static TimeZoneInfo Zone(string? id) =>
        id is not null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.FindSystemTimeZoneById(DefaultZone);
}

public sealed partial class EwelinkService
{
    internal const string ProbeDateRule = "Index 0 is today (still open) in the property's time zone; index i is today minus i days.";

    /// <summary>
    /// Sends one <c>{"hundredDaysKwh":"get"}</c> request over the authenticated account socket (never HTTP, never a second
    /// connection) and returns what came back. Only the eWeLink account operator, for an owned, online UIID 5/32 device
    /// assigned to a property the operator can read, at most once per device per ten minutes. Charged to the regional
    /// budget like an activation. With the energy-history archive enabled the closed days are also stored; otherwise
    /// nothing is written.
    /// </summary>
    public async Task<EwelinkEnergyHistoryProbe> ProbeEnergyHistoryAsync(string user, long property, string id, CancellationToken ct)
    {
        var (reply, row, requestedAt) = await RequestEnergyHistoryAsync(user, property, id, ct);
        var zone = await ZoneAsync(property, ct);
        var result = Result(reply, requestedAt, row.Device.TimeZone, zone);
        logger?.LogInformation(
            "eWeLink energy history probe for device {DeviceRowId} ({DeviceId}, {DeviceName}): status {Status}, CoolKit code {ProviderCode}, length {Length}, days {Days}, last 7 days {Last7Kwh} kWh, last 30 days {Last30Kwh} kWh, decode error {DecodeError}, raw {Raw}.",
            row.Id, row.DeviceId, row.Device.Name, result.Status, result.ProviderCode, result.Length, result.Days.Count,
            result.Last7Kwh, result.Last30Kwh, result.DecodeError, result.Raw);
        if (result.Status != "ok") return result;
        link?.ProbeSucceeded(row.ExternalId, reply.Data!, requestedAt);
        if (!historyOptions.Enabled || archive is null || row.DeviceId is not { } deviceId || !await archive.ReadyAsync(ct)) return result;
        try
        {
            var saved = await archive.SaveDeviceDaysAsync(deviceId, property,
                EwelinkEnergyHistory.ClosedDays(EwelinkEnergyHistory.Decode(reply.Data), requestedAt, zone), row.Device.TimeZone, requestedAt, ct);
            LogArchive(logger, row, deviceId, "probe", saved);
            return result with { Archived = true };
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("eWeLink energy history from the probe for device {DeviceId} was not archived: {Error}.", deviceId, error.GetType().Name);
            return result;
        }
    }

    /// <summary>The property's zone for the dates; Europe/Sofia when it cannot be read (the request has already been sent).</summary>
    private async Task<TimeZoneInfo> ZoneAsync(long property, CancellationToken ct)
    {
        if (archive is null) return EwelinkEnergyHistory.Zone(null);
        try { return await archive.ZoneAsync(property, ct); }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("The time zone of property {PropertyId} could not be read for the energy history probe ({Error}); {Zone} is used.",
                property, error.GetType().Name, EwelinkEnergyHistory.DefaultZone);
            return EwelinkEnergyHistory.Zone(null);
        }
    }

    /// <summary>The checks, the budget charge and the socket request shared by the probe and the daily archive.</summary>
    internal async Task<(EwelinkEnergyHistoryReply Reply, EwelinkRow Row, DateTimeOffset RequestedAt)> RequestEnergyHistoryAsync(
        string user, long property, string id, CancellationToken ct)
    {
        if (!options.EnableWebSocket || link is null) throw new EwelinkFailure("socketUnavailable");
        EwelinkRow row;
        EwelinkActivationChannel channel;
        await gate.WaitAsync(ct);
        try
        {
            var account = await store.AccountAsync(ct);
            if (account?.Owner != user || !await permissions.CanReadAsync(user, property, ct)) throw new EwelinkFailure("forbidden");
            row = (await store.DevicesAsync(user, ct)).SingleOrDefault(item => item.Id == id && item.PropertyId == property)
                ?? throw new EwelinkFailure("notFound");
            var device = row.Device;
            if (!EwelinkElectricalReporting.IsMeter(device)) throw new EwelinkFailure("probeUnsupported");
            if (!EligibleMeter(device)) throw new EwelinkFailure("deviceOffline");
            if (link.Current is not { } connection || !MayActivate(account, connection.Identity))
                throw new EwelinkFailure("socketUnavailable");
            if (link.ProbeBlockedUntil(row.ExternalId) is { } blocked) throw new EwelinkFailure("rateLimited", blocked);
            await client.ReserveElectricalActivationAsync(connection.Identity.Tokens.Region, ct);
            link.ProbeSent(row.ExternalId);
            channel = connection.Channel;
        }
        finally { gate.Release(); }
        var requestedAt = clock.GetUtcNow();
        return (await channel.RequestEnergyHistoryAsync(row.ExternalId, ct), row, requestedAt);
    }

    internal static void LogArchive(ILogger? logger, EwelinkRow row, long deviceId, string origin, EwelinkArchiveSave saved)
    {
        logger?.LogInformation(
            "eWeLink energy history archived from the {Origin} for device {DeviceId} ({DeviceName}): {Inserted} new, {Updated} updated, {ReplacedExport} replaced export, {Unchanged} unchanged days, oldest {Oldest}, newest {Newest}.",
            origin, deviceId, row.Device.Name, saved.Inserted, saved.Updated, saved.ReplacedExport, saved.Unchanged, saved.Oldest, saved.Newest);
        foreach (var change in saved.Changed)
            logger?.LogWarning(
                "eWeLink energy history for device {DeviceId} ({DeviceName}) changed on {Date}: {PreviousKwh} kWh before, {CurrentKwh} kWh now.",
                deviceId, row.Device.Name, change.Date, change.Previous, change.Current);
    }

    internal static EwelinkEnergyHistoryProbe Result(EwelinkEnergyHistoryReply reply, DateTimeOffset requestedAt, double? timeZone,
        TimeZoneInfo zone)
    {
        if (reply.Status != "ok")
            return new(reply.Status, reply.ProviderCode, null, null, [], null, null, null, null, ProbeDateRule, timeZone, requestedAt);
        var decoded = EwelinkEnergyHistory.Decode(reply.Data);
        var days = decoded.Days.Select((day, index) => new EwelinkEnergyHistoryDay(index,
            EwelinkEnergyHistory.DateOf(requestedAt, zone, index).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), day.Group, day.Kwh)).ToArray();
        var ok = decoded.Error is null;
        return new(ok ? "ok" : "invalidData", reply.ProviderCode, reply.Data, reply.Data?.Length, days,
            ok ? EwelinkEnergyHistory.Sum(decoded.Days, 7) : null,
            ok ? EwelinkEnergyHistory.Sum(decoded.Days, 30) : null,
            ok ? EwelinkEnergyHistory.Sum(decoded.Days, 100) : null,
            decoded.Error, ProbeDateRule, timeZone, requestedAt,
            ok ? EwelinkEnergyHistory.Sum(decoded.Days.Skip(1), EwelinkEnergyHistory.MaximumDays) : null);
    }
}
