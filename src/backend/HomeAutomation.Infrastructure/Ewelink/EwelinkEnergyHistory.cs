using System.Globalization;
using Microsoft.Extensions.Logging;

namespace HomeAutomation.Infrastructure.Ewelink;

/// <summary>One decoded day of <c>hundredDaysKwhData</c>. <see cref="Date"/> assumes that index 0 is today in Europe/Sofia.</summary>
public sealed record EwelinkEnergyHistoryDay(int Index, string Date, string Group, double Kwh);

/// <summary>
/// The result of one manual <c>hundredDaysKwh</c> probe (prompt 0093). Statuses: ok, deviceUnavailable (CoolKit 504),
/// rejected (another CoolKit code), timeout (no acknowledgement in 4 s), noData (acknowledged, no data in 10 s), busy
/// (the account socket was occupied) and invalidData (data that does not decode). Nothing in it is stored.
/// </summary>
public sealed record EwelinkEnergyHistoryProbe(string Status, int? ProviderCode, string? Raw, int? Length,
    IReadOnlyList<EwelinkEnergyHistoryDay> Days, double? Last7Kwh, double? Last30Kwh, double? Last100Kwh, string? DecodeError,
    string DateAssumption, double? DeviceTimeZone, DateTimeOffset RequestedAt);

/// <summary>
/// Decodes <c>hundredDaysKwhData</c>: six hexadecimal characters per day, newest first. Following SonoffLAN (unconfirmed
/// for PSF-X67), a group g gives int(g[0..1], 16) + int(g[3] + g[5], 16) / 100 kWh; characters 2 and 4 are not used but
/// must still be hexadecimal.
/// </summary>
public static class EwelinkEnergyHistory
{
    public const int CharactersPerDay = 6;
    public const int MaximumDays = 100;
    public const string Zone = "Europe/Sofia";

    public sealed record Decoded(IReadOnlyList<(string Group, double Kwh)> Days, string? Error);

    /// <summary>Never throws: empty, incomplete (length not a multiple of six), too long or non-hexadecimal data is an error.</summary>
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
            var whole = int.Parse(group.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var hundredths = int.Parse($"{group[3]}{group[5]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            days.Add((group, Math.Round(whole + hundredths / 100d, 2)));
        }
        return new(days, null);
    }

    public static double Sum(IReadOnlyList<(string Group, double Kwh)> days, int count) =>
        Math.Round(days.Take(count).Sum(day => day.Kwh), 2);

    /// <summary>The display date of index <paramref name="index"/>, assuming index 0 is today's local date.</summary>
    public static string AssumedDate(DateTimeOffset now, int index)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return today.AddDays(-index).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

public sealed partial class EwelinkService
{
    internal const string ProbeDateAssumption =
        "Dates assume that index 0 is today in Europe/Sofia (SonoffLAN order, unconfirmed for this device).";

    /// <summary>
    /// Sends one <c>{"hundredDaysKwh":"get"}</c> request over the authenticated account socket (never HTTP, never a second
    /// connection) and returns what came back. Only the eWeLink account operator, for an owned, online UIID 5/32 device
    /// assigned to a property the operator can read, at most once per device per ten minutes. Charged to the regional
    /// budget like an activation. Writes nothing to the database.
    /// </summary>
    public async Task<EwelinkEnergyHistoryProbe> ProbeEnergyHistoryAsync(string user, long property, string id, CancellationToken ct)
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
        var reply = await channel.RequestEnergyHistoryAsync(row.ExternalId, ct);
        var result = Result(reply, requestedAt, row.Device.TimeZone);
        logger?.LogInformation(
            "eWeLink energy history probe for device {DeviceRowId} ({DeviceId}, {DeviceName}): status {Status}, CoolKit code {ProviderCode}, length {Length}, days {Days}, last 7 days {Last7Kwh} kWh, last 30 days {Last30Kwh} kWh, decode error {DecodeError}, raw {Raw}.",
            row.Id, row.DeviceId, row.Device.Name, result.Status, result.ProviderCode, result.Length, result.Days.Count,
            result.Last7Kwh, result.Last30Kwh, result.DecodeError, result.Raw);
        return result;
    }

    internal static EwelinkEnergyHistoryProbe Result(EwelinkEnergyHistoryReply reply, DateTimeOffset requestedAt, double? timeZone)
    {
        if (reply.Status != "ok")
            return new(reply.Status, reply.ProviderCode, null, null, [], null, null, null, null, ProbeDateAssumption, timeZone, requestedAt);
        var decoded = EwelinkEnergyHistory.Decode(reply.Data);
        var days = decoded.Days.Select((day, index) =>
            new EwelinkEnergyHistoryDay(index, EwelinkEnergyHistory.AssumedDate(requestedAt, index), day.Group, day.Kwh)).ToArray();
        return new(decoded.Error is null ? "ok" : "invalidData", reply.ProviderCode, reply.Data, reply.Data?.Length, days,
            decoded.Error is null ? EwelinkEnergyHistory.Sum(decoded.Days, 7) : null,
            decoded.Error is null ? EwelinkEnergyHistory.Sum(decoded.Days, 30) : null,
            decoded.Error is null ? EwelinkEnergyHistory.Sum(decoded.Days, 100) : null,
            decoded.Error, ProbeDateAssumption, timeZone, requestedAt);
    }
}
