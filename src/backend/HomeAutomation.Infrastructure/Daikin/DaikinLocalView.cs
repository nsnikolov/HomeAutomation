using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.DaikinLocal;

namespace HomeAutomation.Infrastructure.Daikin;

/// <summary>
/// The Daikin card's values from the ONECTA snapshot and the local LAN reading, chosen per value with the shared rule
/// (<see cref="SourceSelection"/>): the newest reading that is still fresh for its own stream, the local one on a tie. ONECTA stays
/// the only source of controls, command eligibility and confirmation; this changes what is displayed, never what is sent.
/// </summary>
internal static class DaikinLocalView
{
    public static DaikinDeviceView Merge(DaikinDeviceView cloud, DaikinLocalDeviceStatus? status, DateTimeOffset now, TimeSpan freshness)
    {
        if (status is null) return cloud with { ReadingSource = DaikinReadingSources.Cloud, ReadingAt = cloud.ObservedAt, ReadingNote = null };
        var reading = status.Reading;
        var localFresh = reading is not null && Telemetry.Quality(reading.ReceivedAt, now, freshness) == ReadingQuality.Fresh;
        var cloudFresh = cloud.Quality == ReadingQuality.Fresh;
        var used = false;

        bool Local(bool cloudHas, bool localHas)
        {
            if (reading is null || !localHas) return false;
            var choice = !cloudHas ? SourceSelection.DaikinLocal : SourceSelection.Pick(
                new[] { (Source: "daikin", At: (DateTimeOffset?)cloud.ObservedAt, Fresh: cloudFresh),
                        (Source: SourceSelection.DaikinLocal, At: (DateTimeOffset?)reading.ReceivedAt, Fresh: localFresh) }
                    .Select(item => Tuple.Create(item.Source, item.At, item.Fresh)),
                item => item.Item2, item => item.Item1, item => item.Item3)!.Item1;
            var local = choice == SourceSelection.DaikinLocal;
            used |= local;
            return local;
        }

        var power = Local(cloud.Power is not null, reading?.On is not null) ? reading!.On!.Value ? "on" : "off" : cloud.Power;
        var mode = Local(cloud.Mode is not null, reading?.Mode is not null) ? reading!.Mode : cloud.Mode;
        var indoor = Local(cloud.Indoor is not null, reading?.Indoor is not null) ? reading!.Indoor : cloud.Indoor;
        var outdoor = Local(cloud.Outdoor is not null, reading?.Outdoor is not null) ? reading!.Outdoor : cloud.Outdoor;
        var target = Local(cloud.Target is not null, reading?.Target is not null) ? reading!.Target : cloud.Target;
        var humidity = Local(cloud.Humidity is not null, reading?.Humidity is not null) ? reading!.Humidity : cloud.Humidity;
        var localFan = Local(cloud.FanMode is not null, reading?.FanMode is not null);
        var fanMode = localFan ? reading!.FanMode : cloud.FanMode;
        var fan = localFan ? reading!.Fan : cloud.Fan;
        if (!used)
            return cloud with { ReadingSource = DaikinReadingSources.Cloud, ReadingAt = cloud.ObservedAt, ReadingNote = Note(status, localFresh) };

        var fault = cloud.Fault ?? (localFresh && reading!.Error is > 0 and var error ? $"LAN-{error}" : null);
        return cloud with
        {
            Power = power, Mode = mode, Indoor = indoor, Outdoor = outdoor, Target = target, Humidity = humidity, FanMode = fanMode, Fan = fan,
            Fault = fault,
            Quality = localFresh ? ReadingQuality.Fresh : cloud.Quality,
            // A unit that answers on the LAN is reachable even when its cloud connection is down.
            Connectivity = localFresh ? Connectivity.Online : cloud.Connectivity,
            OfflineSince = localFresh ? null : cloud.OfflineSince,
            ReadingSource = DaikinReadingSources.Local, ReadingAt = reading!.ReceivedAt,
            ReadingNote = "Чете се директно от климатика в локалната мрежа.",
        };
    }

    /// <summary>Why the card shows the cloud although a local source is configured.</summary>
    internal static string Note(DaikinLocalDeviceStatus status, bool localFresh) => status.State switch
    {
        DaikinLocalState.Unreachable => "Локалната връзка не е достъпна.",
        DaikinLocalState.NameMismatch => "Климатикът на локалния адрес има друго име; локалните данни не се ползват.",
        DaikinLocalState.Unbound => "Локалният адрес не е свързан с това устройство.",
        DaikinLocalState.Waiting => "Локалното четене още не е започнало.",
        _ when !localFresh => "Локалните данни са стари.",
        _ => "Облачните данни са по-нови от локалните.",
    };
}
