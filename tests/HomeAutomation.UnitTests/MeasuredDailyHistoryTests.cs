using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;

namespace HomeAutomation.UnitTests;

/// <summary>Measured daily totals in History (prompt 0095): property-local days, today open, device changes never split.</summary>
public sealed class MeasuredDailyHistoryTests
{
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");
    private static readonly TimeWindow Always = new(DateTime.UnixEpoch, DateTime.MaxValue);

    private static List<(TimeWindow Window, DateOnly? Date)> Days(DateOnly from, DateOnly to)
    {
        var windows = new List<(TimeWindow, DateOnly?)>();
        for (var day = from; day <= to; day = day.AddDays(1)) windows.Add((CalendarDays.Day(day, Sofia), day));
        return windows;
    }

    private static DateTime Utc(int year, int month, int day, int hour = 0, int minute = 0) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void ADayWithARowIsMeasuredAndADayWithoutOneHasNoDataNotZero()
    {
        var measured = new Dictionary<(long, DateOnly), decimal> { [(7, new DateOnly(2026, 12, 1))] = 21.37m };
        var days = MeasuredDailyHistory.Days(Days(new(2026, 12, 1), new(2026, 12, 2)), [new(7, Always)], measured, Utc(2026, 12, 31, 12));

        Assert.Equal(("measured", "providerDaily", 21370d), (days[0].Energy.Status, days[0].Energy.Basis, days[0].Energy.Wh!.Value));
        Assert.Empty(days[0].Flags);
        Assert.Equal("noData", days[1].Energy.Status);
        Assert.Null(days[1].Energy.Wh);
        Assert.Null(days[0].Energy.PositiveWh);
    }

    [Fact]
    public void TodayIsOpenAndNeverMeasuredEvenWithARow()
    {
        var today = new DateOnly(2026, 12, 31);
        var measured = new Dictionary<(long, DateOnly), decimal> { [(7, today)] = 3m };
        var day = Assert.Single(MeasuredDailyHistory.Days(Days(today, today), [new(7, Always)], measured, Utc(2026, 12, 31, 15)));

        Assert.Equal("noData", day.Energy.Status);
        Assert.Contains("partialPeriod", day.Flags);
    }

    [Fact]
    public void DaylightSavingDaysKeepTheirLocalLengthAndValue()
    {
        var autumn = new DateOnly(2026, 10, 25);
        var spring = new DateOnly(2027, 3, 28);
        var measured = new Dictionary<(long, DateOnly), decimal> { [(7, autumn)] = 12.5m, [(7, spring)] = 9.25m };
        var windows = Days(autumn, autumn).Concat(Days(spring, spring)).ToList();
        var days = MeasuredDailyHistory.Days(windows, [new(7, Always)], measured, Utc(2027, 4, 1));

        Assert.Equal(25, days[0].Window.Duration.TotalHours);
        Assert.Equal(23, days[1].Window.Duration.TotalHours);
        Assert.Equal([12500d, 9250d], days.Select(day => day.Energy.Wh!.Value));
        var buckets = days.Select(day => MeasuredDailyHistory.Bucket(day, Utc(2027, 4, 1), 72)).ToList();
        Assert.Equal([90000d, 82800d], buckets.Select(bucket => bucket.DurationSeconds));
        Assert.Equal([90000d, 82800d], buckets.Select(bucket => bucket.CoveredSeconds));
        Assert.All(buckets, bucket => Assert.Equal(("complete", 1d), (bucket.Quality, bucket.Coverage)));
        Assert.Equal(new DateTimeOffset(2026, 10, 24, 21, 0, 0, TimeSpan.Zero), buckets[0].Start);
        Assert.Equal(new DateTimeOffset(2027, 3, 27, 22, 0, 0, TimeSpan.Zero), buckets[1].Start);
    }

    [Fact]
    public void AChangeDayIsPartialAndTheDaysAroundItTakeTheirOwnDevice()
    {
        // The relay was replaced on 10.12 at 09:00 local time.
        var cutover = Utc(2026, 12, 10, 7);
        var owners = new MeasuredDailyHistory.Owner[] { new(1, new(DateTime.UnixEpoch, cutover)), new(2, new(cutover, DateTime.MaxValue)) };
        var measured = new Dictionary<(long, DateOnly), decimal>
        {
            [(1, new DateOnly(2026, 12, 9))] = 10m, [(1, new DateOnly(2026, 12, 10))] = 4m,
            [(2, new DateOnly(2026, 12, 10))] = 6m, [(2, new DateOnly(2026, 12, 11))] = 20m,
        };
        var days = MeasuredDailyHistory.Days(Days(new(2026, 12, 9), new(2026, 12, 11)), owners, measured, Utc(2026, 12, 31));

        Assert.Equal(10000, days[0].Energy.Wh);
        Assert.Equal(("incomplete", (double?)null), (days[1].Energy.Status, days[1].Energy.Wh));
        Assert.Contains("deviceReplaced", days[1].Flags);
        Assert.Equal("incomplete", MeasuredDailyHistory.Bucket(days[1], Utc(2026, 12, 31), 72).Quality);
        Assert.Equal(20000, days[2].Energy.Wh);
        var summary = MeasuredDailyHistory.Summary(days);
        Assert.Equal((30000d, 2, 1), (summary.Wh!.Value, summary.MeasuredDays, summary.MissingDays));
    }

    [Fact]
    public void ADayOnlyPartlyAssignedKeepsNoValueAndAnUnassignedDayHasNoData()
    {
        var owners = new MeasuredDailyHistory.Owner[] { new(1, new(Utc(2026, 12, 5, 10), DateTime.MaxValue)) };
        var measured = new Dictionary<(long, DateOnly), decimal> { [(1, new DateOnly(2026, 12, 4))] = 1m, [(1, new DateOnly(2026, 12, 5))] = 2m };
        var days = MeasuredDailyHistory.Days(Days(new(2026, 12, 4), new(2026, 12, 6)), owners, measured, Utc(2026, 12, 31));

        Assert.Equal(("noData", "unassigned"), (days[0].Energy.Status, days[0].Flags.Single()));
        Assert.Equal(("incomplete", "unassigned"), (days[1].Energy.Status, days[1].Flags.Single()));
        Assert.Equal("noData", days[2].Energy.Status);
        var summary = MeasuredDailyHistory.Summary(days);
        Assert.Equal(((double?)null, 0, 3), (summary.Wh, summary.MeasuredDays, summary.MissingDays));
    }
}
