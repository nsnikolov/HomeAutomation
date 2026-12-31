using System.IO.Compression;
using System.Text;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeAutomation.UnitTests;

/// <summary>
/// The daily eWeLink energy-history archive (prompt 0094): the export reader on the real app exports, the schedule with a
/// fake clock and a fake source (nothing reaches a relay), and measured days in daily energy.
/// </summary>
public sealed class EwelinkEnergyArchiveTests
{
    private static readonly TimeZoneInfo Sofia = EwelinkEnergyHistory.Zone("Europe/Sofia");

    private static string Export(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "data", "ewelink-exports", name);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException(name);
    }

    [Fact]
    public void ReadsTheInverterInExportAsTheRelayReportsIt()
    {
        var days = EwelinkExportReader.Read(Export("2026-12-31-inverter-in.xlsx"));
        Assert.Equal(days.OrderBy(day => day.Date), days);
        Assert.Equal(days.Count, days.Select(day => day.Date).Distinct().Count());
        // The relay's window for an export taken on 31 December: 99 closed days, 23.09–30.12.
        var window = days.Where(day => day.Date >= new DateOnly(2026, 9, 23) && day.Date <= new DateOnly(2026, 12, 30)).ToArray();
        Assert.Equal(99, window.Length);
        Assert.Equal(1079.74m, window.Sum(day => day.Kwh));
        Assert.Equal(14.66m, window.Single(day => day.Date == new DateOnly(2026, 12, 30)).Kwh);
        Assert.Equal(35.04m, window.Single(day => day.Date == new DateOnly(2026, 12, 25)).Kwh);
        Assert.Equal(0.05m, window.Single(day => day.Date == new DateOnly(2026, 9, 23)).Kwh);

        // Every closed day equals the live hundredDaysKwh answer of the same relay on the same day.
        var live = EwelinkEnergyHistory.ClosedDays(EwelinkEnergyHistory.Decode(EwelinkEnergyHistoryTests.LiveRaw),
            new DateTimeOffset(2026, 12, 31, 15, 40, 0, TimeSpan.Zero), Sofia);
        Assert.Equal(live.OrderBy(day => day.Date), window);
    }

    [Theory]
    [InlineData("2026-12-31-inverter-out.xlsx")]
    [InlineData("2026-12-31-boiler.xlsx")]
    [InlineData("2026-12-31-cooker.xlsx")]
    public void ReadsTheOtherExports(string name)
    {
        var days = EwelinkExportReader.Read(Export(name));
        Assert.Equal(99, days.Count(day => day.Date >= new DateOnly(2026, 9, 23) && day.Date <= new DateOnly(2026, 12, 30)));
        Assert.All(days, day => Assert.InRange(day.Kwh, 0, 1000));
    }

    [Fact]
    public void ReadsSharedAndNumericCellsAndRefusesDuplicates()
    {
        var days = EwelinkExportReader.Read(Workbook(
            """<row r="1"><c r="A1" t="s"><v>0</v></c></row>""" +
            """<row r="2"><c r="A2" t="s"><v>1</v></c><c r="B2" t="s"><v>2</v></c></row>""" +
            """<row r="3"><c r="A3" t="s"><v>3</v></c><c r="B3"><v>1.5</v></c><c r="C3"><v>0.3</v></c></row>""" +
            """<row r="4"><c r="A4" t="inlineStr"><is><t>2026.12.02</t></is></c><c r="B4" t="str"><v>0.25</v></c></row>""" +
            """<row r="5"><c r="A5" t="str"><v>total</v></c><c r="B5"><v>1.75</v></c></row>""",
            ["Dec.2026", "date", "consumption（kWh）", "2026.12.01"]));
        Assert.Equal([new(new(2026, 12, 1), 1.5m), new EwelinkMeasuredDay(new(2026, 12, 2), 0.25m)], days);

        Assert.Throws<InvalidDataException>(() => EwelinkExportReader.Read(Workbook(
            """<row r="1"><c r="A1" t="str"><v>2026.12.01</v></c><c r="B1" t="str"><v>1</v></c></row>""" +
            """<row r="2"><c r="A2" t="str"><v>2026.12.01</v></c><c r="B2" t="str"><v>2</v></c></row>""", [])));
        Assert.Throws<InvalidDataException>(() => EwelinkExportReader.Read(Workbook(
            """<row r="1"><c r="A1" t="str"><v>2026.12.01</v></c><c r="B1" t="str"><v>-1</v></c></row>""", [])));
    }

    private static MemoryStream Workbook(string rows, IReadOnlyList<string> shared)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            Entry("xl/worksheets/sheet1.xml", $"""<?xml version="1.0"?><worksheet xmlns="{ns}"><sheetData>{rows}</sheetData></worksheet>""");
            if (shared.Count > 0)
                Entry("xl/sharedStrings.xml", $"""<?xml version="1.0"?><sst xmlns="{ns}">{string.Concat(shared.Select(text => $"<si><t>{text}</t></si>"))}</sst>""");
        }
        stream.Position = 0;
        return stream;
    }

    // --- Schedule ---

    [Theory]
    [InlineData(23, 49, false)]
    [InlineData(23, 50, true)]
    [InlineData(0, 0, true)]
    [InlineData(0, 29, true)]
    [InlineData(0, 30, false)]
    [InlineData(12, 0, false)]
    public void NoFetchBetween2350And0030(int hour, int minute, bool quiet) =>
        Assert.Equal(quiet, EwelinkEnergyArchiveSchedule.Quiet(new TimeOnly(hour, minute)));

    [Fact]
    public async Task FetchesEachMeterOncePerLocalDayWithThirtySecondsBetweenRequests()
    {
        // 31 December 2026, 08:00 in Sofia.
        var clock = new Clock(new DateTimeOffset(2026, 12, 31, 6, 0, 0, TimeSpan.Zero));
        var source = new FakeSource(clock, Candidate(1), Candidate(2), Candidate(3));
        var waits = new List<TimeSpan>();
        var schedule = new EwelinkEnergyArchiveSchedule(clock, NullLogger.Instance, (delay, _) =>
        {
            waits.Add(delay);
            clock.Now += delay;
            return Task.CompletedTask;
        });

        Assert.Equal(3, await schedule.RunAsync(source, default));
        Assert.Equal([1L, 2L, 3L], source.Requests.Select(request => request.Device));
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)], waits);
        Assert.True(source.Requests.Zip(source.Requests.Skip(1)).All(pair => pair.Second.At - pair.First.At >= TimeSpan.FromSeconds(30)));

        // Later the same day nothing is due; the next local day after 00:30 everything is.
        clock.Now = new DateTimeOffset(2026, 12, 31, 21, 0, 0, TimeSpan.Zero);
        Assert.Equal(0, await schedule.RunAsync(source, default));
        clock.Now = new DateTimeOffset(2026, 12, 31, 22, 10, 0, TimeSpan.Zero); // 00:10 on 1 January: quiet
        Assert.Equal(0, await schedule.RunAsync(source, default));
        clock.Now = new DateTimeOffset(2026, 12, 31, 22, 31, 0, TimeSpan.Zero); // 00:31
        Assert.Equal(3, await schedule.RunAsync(source, default));
        Assert.Equal(6, source.Requests.Count);
    }

    [Fact]
    public async Task CatchesUpAMeterWithoutAFetchTodayAndSkipsOfflineMetersQuietly()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero));
        var logger = new ListLogger();
        var source = new FakeSource(clock,
            Candidate(1, lastFetched: new DateTimeOffset(2026, 12, 31, 7, 0, 0, TimeSpan.Zero)), // today already
            Candidate(2, lastFetched: new DateTimeOffset(2026, 12, 27, 7, 0, 0, TimeSpan.Zero)), // days behind
            Candidate(3),                                                                        // never
            Candidate(4, online: false));                                                        // dismantled Heatpump
        var schedule = new EwelinkEnergyArchiveSchedule(clock, logger, (_, _) => Task.CompletedTask);
        Assert.Equal(2, await schedule.RunAsync(source, default));
        Assert.Equal([2L, 3L], source.Requests.Select(request => request.Device));
        var offline = Assert.Single(logger.Entries, entry => entry.Message.Contains("offline", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, offline.Level);

        // The offline meter is logged once per day and never asked.
        clock.Now += TimeSpan.FromHours(1);
        await schedule.RunAsync(source, default);
        Assert.Single(logger.Entries, entry => entry.Message.Contains("offline", StringComparison.Ordinal));
        Assert.DoesNotContain(source.Requests, request => request.Device == 4);
    }

    [Theory]
    [InlineData("deviceUnavailable")]
    [InlineData("timeout")]
    [InlineData("noData")]
    [InlineData("invalidData")]
    public async Task AFailureIsRetriedAfterAnHourAtMostThreeTimesADay(string failure)
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 31, 6, 0, 0, TimeSpan.Zero));
        var source = new FakeSource(clock, Candidate(1)) { Outcome = _ => new(failure, true) };
        var schedule = new EwelinkEnergyArchiveSchedule(clock, NullLogger.Instance, (_, _) => Task.CompletedTask);
        Assert.Equal(1, await schedule.RunAsync(source, default));
        clock.Now += TimeSpan.FromMinutes(59);
        Assert.Equal(0, await schedule.RunAsync(source, default));
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(1, await schedule.RunAsync(source, default));
        clock.Now += TimeSpan.FromHours(1);
        Assert.Equal(1, await schedule.RunAsync(source, default));
        for (var hour = 0; hour < 10; hour++)
        {
            clock.Now += TimeSpan.FromHours(1);
            Assert.Equal(0, await schedule.RunAsync(source, default));
        }
        Assert.Equal(3, source.Requests.Count);

        // A new local day allows three more.
        clock.Now = new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero); // 01:00 on 1 January
        Assert.Equal(1, await schedule.RunAsync(source, default));
    }

    [Fact]
    public async Task ARefusalBeforeSendingIsNotATryAndASocketOutageEndsThePass()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 31, 6, 0, 0, TimeSpan.Zero));
        var source = new FakeSource(clock, Candidate(1), Candidate(2)) { Outcome = _ => new("socketUnavailable", false) };
        var schedule = new EwelinkEnergyArchiveSchedule(clock, NullLogger.Instance, (_, _) => Task.CompletedTask);
        for (var pass = 0; pass < 5; pass++)
        {
            Assert.Equal(0, await schedule.RunAsync(source, default));
            clock.Now += TimeSpan.FromHours(1);
        }
        // One attempt per pass for the first meter only; it stays due.
        Assert.Equal(5, source.Asked.Count);
        Assert.All(source.Asked, device => Assert.Equal(1, device));
        source.Outcome = _ => new("ok", true);
        Assert.Equal(2, await schedule.RunAsync(source, default));
    }

    [Fact]
    public void TheNextPassIsAtMostAnHourAwayAndJustAfter0030()
    {
        Assert.Equal(TimeSpan.FromHours(1), EwelinkEnergyArchiveSchedule.NextDelay(new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero), Sofia));
        // 00:00 in Sofia: the next pass at 00:30:05.
        Assert.Equal(TimeSpan.FromMinutes(30).Add(TimeSpan.FromSeconds(5)),
            EwelinkEnergyArchiveSchedule.NextDelay(new DateTimeOffset(2026, 12, 31, 22, 0, 0, TimeSpan.Zero), Sofia));
    }

    [Fact]
    public async Task TheWorkerDoesNothingWhenDisabled()
    {
        var worker = new EwelinkEnergyArchiveWorker(null!, new EwelinkEnergyHistoryOptions(), new EwelinkOptions { AppId = "a", EnableWebSocket = true },
            TimeProvider.System, NullLogger<EwelinkEnergyArchiveWorker>.Instance);
        await worker.StartAsync(default);
        // It returns at once without touching its (null) scope factory.
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
        await worker.StopAsync(default);
        Assert.False(new EwelinkEnergyHistoryOptions().Enabled);
    }

    // --- Daily energy ---

    [Fact]
    public void AClosedDayPrefersTheMeasuredValueAndTodayStaysAnEstimate()
    {
        var date = new DateOnly(2026, 12, 30);
        var day = CalendarDays.Day(date, Sofia);
        var power = new HistoryBucket(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, 86400, "complete", 0.6, 51840, 10, null, null,
            null, null, null, null, null, null, null, new("incomplete", "powerIntegration", null, 9100, 0), true, []);
        var after = new DateTimeOffset(day.End, TimeSpan.Zero).AddMinutes(40);

        var measured = DeviceEnergyDays.Summarize(5, date, day, null, power, after, 14.66m);
        Assert.Equal(("measured", 14.66m, "measured", 1.0), (measured.Source, measured.Kwh, measured.Status, measured.Coverage));
        Assert.Equal(86400, measured.CoveredSeconds);
        Assert.Equal(86400, measured.ElapsedSeconds);

        // Without a measured value, the estimate with its coverage.
        var estimated = DeviceEnergyDays.Summarize(5, date, day, null, power, after);
        Assert.Equal(("estimated", 9.1m, 0.6), (estimated.Source, estimated.Kwh, estimated.Coverage));

        // An open day never takes a measured value.
        var open = DeviceEnergyDays.Summarize(5, date, day, null, power, new DateTimeOffset(day.Start, TimeSpan.Zero).AddHours(12), 14.66m);
        Assert.Equal("estimated", open.Source);
    }

    private static EwelinkArchiveCandidate Candidate(long device, bool online = true, DateTimeOffset? lastFetched = null) =>
        new("owner", $"row-{device}", $"meter-{device}", $"Meter {device}", device, 1, online, Sofia, lastFetched);

    private sealed class FakeSource(Clock clock, params EwelinkArchiveCandidate[] meters) : IEwelinkEnergyArchiveSource
    {
        private readonly Dictionary<long, DateTimeOffset> fetched = meters.Where(meter => meter.LastFetched is not null)
            .ToDictionary(meter => meter.DeviceId, meter => meter.LastFetched!.Value);
        public List<(long Device, DateTimeOffset At)> Requests { get; } = [];
        public List<long> Asked { get; } = [];
        public Func<EwelinkArchiveCandidate, EwelinkArchiveOutcome> Outcome { get; set; } = _ => new("ok", true);

        public Task<IReadOnlyList<EwelinkArchiveCandidate>> CandidatesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EwelinkArchiveCandidate>>(meters.Select(meter =>
                meter with { LastFetched = fetched.TryGetValue(meter.DeviceId, out var at) ? at : null }).ToArray());

        public Task<EwelinkArchiveOutcome> ArchiveAsync(EwelinkArchiveCandidate candidate, CancellationToken ct)
        {
            Asked.Add(candidate.DeviceId);
            var outcome = Outcome(candidate);
            if (outcome.Sent) Requests.Add((candidate.DeviceId, clock.Now));
            if (outcome.Status == "ok") fetched[candidate.DeviceId] = clock.Now;
            return Task.FromResult(outcome);
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
