using System.Text.Json;
using System.Threading.Channels;
using HomeAutomation.Infrastructure.Ewelink;

namespace HomeAutomation.UnitTests;

/// <summary>
/// The <c>hundredDaysKwh</c> probe (prompts 0093, 0094): decoding with the confirmed format, local dates, and the command channel's acknowledgement, data,
/// failure and exclusivity rules. Nothing here contacts a provider; the channel's send is a fixture.
/// </summary>
public sealed class EwelinkEnergyHistoryTests
{
    private const string Key = "fixture-account";
    private const string Device = "fixture-meter";
    private static readonly DateTimeOffset Noon = new(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Sofia = EwelinkEnergyHistory.Zone("Europe/Sofia");

    /// <summary>The live answer of Inverter In on 2026-12-31 (prompt 0094), checked against the eWeLink app export.</summary>
    internal const string LiveRaw = "0a06030e06061102061102000f08001508022300040e05030f01041105071302001a07012c05041100001406041707031601071406051400031201011403051304081509001900011308051d09003309032100001a02042106041904032207071b02000f01090901070c09040b07030807080204020c07040f07060409080407040402070302030408090405000108060000020303040400070501020206060309090a00010903090808090505040709070303030906031809060807000502070104070600070009080a0208060406040303020409020302010705000006000005030804000004000006000908020102000006070008030303000006000005000005000005000005000006000005000005000006000006000005000005050104130405000005000005000005";

    [Fact]
    public void DecodesWholeTenthsAndHundredthsPerGroupNewestFirst()
    {
        // b0 is whole kWh (hexadecimal), b1 and b2 one decimal digit each: 0e0606 = 14 + 0.6 + 0.06.
        var decoded = EwelinkEnergyHistory.Decode("0e0606" + "000000" + "0A0909" + "ff0000");
        Assert.Null(decoded.Error);
        Assert.Equal(["0e0606", "000000", "0A0909", "ff0000"], decoded.Days.Select(day => day.Group));
        Assert.Equal([14.66, 0, 10.99, 255], decoded.Days.Select(day => day.Kwh));
        Assert.Equal(25.65, EwelinkEnergyHistory.Sum(decoded.Days, 3), 6);
    }

    [Fact]
    public void DecodesTheLiveStringAsTheAppExportShowsIt()
    {
        Assert.Equal(600, LiveRaw.Length);
        var decoded = EwelinkEnergyHistory.Decode(LiveRaw);
        Assert.Null(decoded.Error);
        Assert.Equal(100, decoded.Days.Count);
        Assert.Equal(10.63, decoded.Days[0].Kwh, 6);
        Assert.Equal(14.66, decoded.Days[1].Kwh, 6);
        Assert.Equal(17.26, decoded.Days[2].Kwh, 6);
        Assert.Equal(35.04, decoded.Days[6].Kwh, 6);
        Assert.Equal(0.05, decoded.Days[99].Kwh, 6);
        Assert.Equal(1079.74, EwelinkEnergyHistory.Sum(decoded.Days.Skip(1), 99), 6);

        var closed = EwelinkEnergyHistory.ClosedDays(decoded, new DateTimeOffset(2026, 12, 31, 15, 40, 0, TimeSpan.Zero), Sofia);
        Assert.Equal(99, closed.Count);
        Assert.DoesNotContain(closed, day => day.Date == new DateOnly(2026, 12, 31));
        Assert.Equal((new DateOnly(2026, 12, 30), 14.66m), (closed[0].Date, closed[0].Kwh));
        Assert.Equal((new DateOnly(2026, 12, 25), 35.04m), (closed[5].Date, closed[5].Kwh));
        Assert.Equal((new DateOnly(2026, 9, 23), 0.05m), (closed[^1].Date, closed[^1].Kwh));
        Assert.Equal(1079.74m, closed.Sum(day => day.Kwh));
    }

    [Theory]
    [InlineData(null, "empty")]
    [InlineData("", "empty")]
    [InlineData("01020", "incompleteData")]
    [InlineData("0102030405", "incompleteData")]
    [InlineData("01020g", "invalidCharacters")]
    [InlineData("01 203", "invalidCharacters")]
    [InlineData("-10203", "invalidCharacters")]
    [InlineData("010a00", "invalidDigits")]
    [InlineData("01000a", "invalidDigits")]
    [InlineData("000000" + "01ff09", "invalidDigits")]
    public void InvalidDataIsAnErrorWithoutAnException(string? raw, string error)
    {
        var decoded = EwelinkEnergyHistory.Decode(raw);
        Assert.Equal(error, decoded.Error);
        Assert.Empty(decoded.Days);
        Assert.Empty(EwelinkEnergyHistory.ClosedDays(decoded, Noon, Sofia));
    }

    [Fact]
    public void MoreThanAHundredDaysIsAnError() =>
        Assert.Equal("tooLong", EwelinkEnergyHistory.Decode(string.Concat(Enumerable.Repeat("000000", 101))).Error);

    [Theory]
    // 21:59 UTC on 31 December is 23:59 in Sofia; 22:00 UTC is already 1 January.
    [InlineData("2026-12-31T21:59:00Z", "2026-12-31", "2026-12-30")]
    [InlineData("2026-12-31T22:00:00Z", "2027-01-01", "2026-12-31")]
    // Summer time: 21:00 UTC on 30 June is 00:00 on 1 July (UTC+3).
    [InlineData("2026-06-30T20:59:00Z", "2026-06-30", "2026-06-29")]
    [InlineData("2026-06-30T21:00:00Z", "2026-07-01", "2026-06-30")]
    public void IndexZeroIsTodayInThePropertyZoneAroundMidnight(string at, string today, string yesterday)
    {
        var instant = DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture), EwelinkEnergyHistory.DateOf(instant, Sofia, 0));
        Assert.Equal(DateOnly.Parse(yesterday, System.Globalization.CultureInfo.InvariantCulture), EwelinkEnergyHistory.DateOf(instant, Sofia, 1));
    }

    [Fact]
    public void DatesStepByCalendarDayAcrossTheDaylightSavingChanges()
    {
        // 2 November 2026 in Sofia; index 7 crosses the change of 25 October (a 25-hour day), index 99 is in July.
        var at = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 10, 26), EwelinkEnergyHistory.DateOf(at, Sofia, 7));
        Assert.Equal(new DateOnly(2026, 10, 25), EwelinkEnergyHistory.DateOf(at, Sofia, 8));
        Assert.Equal(new DateOnly(2026, 10, 24), EwelinkEnergyHistory.DateOf(at, Sofia, 9));
        Assert.Equal(new DateOnly(2026, 7, 26), EwelinkEnergyHistory.DateOf(at, Sofia, 99));
        // Spring: 28 March 2027 is a 23-hour day.
        var spring = new DateTimeOffset(2027, 3, 30, 0, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2027, 3, 30), EwelinkEnergyHistory.DateOf(spring, Sofia, 0));
        Assert.Equal(new DateOnly(2027, 3, 28), EwelinkEnergyHistory.DateOf(spring, Sofia, 2));
        var closed = EwelinkEnergyHistory.ClosedDays(EwelinkEnergyHistory.Decode(string.Concat(Enumerable.Repeat("010000", 100))), at, Sofia);
        Assert.Equal(99, closed.Select(day => day.Date).Distinct().Count());
    }

    [Fact]
    public void ResultUsesThePropertyZoneAndStatesTheRule()
    {
        var late = new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero);
        var result = EwelinkService.Result(new("ok", 0, "0a06030e0606"), late, 2, Sofia);
        Assert.Equal("ok", result.Status);
        Assert.Equal(["2027-01-01", "2026-12-31"], result.Days.Select(day => day.Date));
        Assert.Equal([0, 1], result.Days.Select(day => day.Index));
        Assert.Equal(12, result.Length);
        Assert.Equal(25.29, result.Last7Kwh);
        Assert.Equal(14.66, result.ClosedKwh);
        Assert.False(result.Archived);
        Assert.Equal(2, result.DeviceTimeZone);
        Assert.Contains("index i is today minus i days", result.DateRule, StringComparison.Ordinal);
        Assert.DoesNotContain("assume", result.DateRule, StringComparison.OrdinalIgnoreCase);

        var invalid = EwelinkService.Result(new("ok", 0, "0102"), late, null, Sofia);
        Assert.Equal("invalidData", invalid.Status);
        Assert.Equal("incompleteData", invalid.DecodeError);
        Assert.Equal("0102", invalid.Raw);
        Assert.Empty(invalid.Days);
        Assert.Null(invalid.Last7Kwh);

        var unavailable = EwelinkService.Result(new("deviceUnavailable", 504), late, null, Sofia);
        Assert.Equal(("deviceUnavailable", 504), (unavailable.Status, unavailable.ProviderCode));
        Assert.Null(unavailable.Raw);
    }

    [Fact]
    public void TheLinkKeepsTheLastSuccessfulProbe()
    {
        var link = new EwelinkSocketLink(TimeProvider.System);
        Assert.Null(link.LastProbe(Device));
        link.ProbeSucceeded(Device, "0e0606", Noon);
        Assert.Equal(("0e0606", Noon), link.LastProbe(Device));
        Assert.Null(link.LastProbe("another-meter"));
    }

    [Fact]
    public void RequestSetsOnlyTheStatisticsParameter()
    {
        using var frame = JsonDocument.Parse(EwelinkSocketProtocol.RequestEnergyHistory(Key, Device, "123"));
        var root = frame.RootElement;
        Assert.Equal("update", root.GetProperty("action").GetString());
        Assert.Equal(Device, root.GetProperty("deviceid").GetString());
        Assert.Equal("app", root.GetProperty("userAgent").GetString());
        Assert.Equal("123", root.GetProperty("sequence").GetString());
        var parameter = Assert.Single(root.GetProperty("params").EnumerateObject());
        Assert.Equal(("hundredDaysKwh", "get"), (parameter.Name, parameter.Value.GetString()));
    }

    [Fact]
    public async Task DataInTheAcknowledgementCompletesTheProbe()
    {
        var fixture = new ChannelFixture(TimeProvider.System);
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        var sequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, apikey = Key, sequence, config = new { hundredDaysKwhData = "010203" } }));
        var reply = await probe.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new EwelinkEnergyHistoryReply("ok", 0, "010203"), reply);
        Assert.False(fixture.Channel.Busy);
    }

    [Fact]
    public async Task DataInALaterMessageForTheSameDeviceCompletesTheProbeAndForeignMessagesAreIgnored()
    {
        var fixture = new ChannelFixture(TimeProvider.System);
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        var sequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        // A foreign sequence, another device's acknowledgement and another device's data change nothing.
        Assert.False(fixture.Receive(new { error = 504, deviceid = Device, sequence = "999" }));
        Assert.False(fixture.Receive(new { error = 504, deviceid = "another-meter", sequence }));
        Assert.False(fixture.Receive(new
        {
            action = "update", userAgent = "device", deviceid = "another-meter", apikey = Key, @params = new { hundredDaysKwhData = "ffffff" }
        }));
        Assert.False(fixture.Receive(new
        {
            action = "update", userAgent = "device", deviceid = Device, apikey = "another-account", @params = new { hundredDaysKwhData = "ffffff" }
        }));
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, apikey = Key, sequence }));
        Assert.False(probe.IsCompleted);
        // A device update is passed on to normal processing (which ignores the field), but its data is kept.
        Assert.False(fixture.Receive(new
        {
            action = "update", userAgent = "device", deviceid = Device, apikey = Key, @params = new { hundredDaysKwhData = "0A0B0C" }
        }));
        Assert.Equal(new EwelinkEnergyHistoryReply("ok", 0, "0A0B0C"), await probe.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ABareDataMessageIsConsumed()
    {
        var fixture = new ChannelFixture(TimeProvider.System);
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        var sequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, sequence }));
        Assert.True(fixture.Receive(new { deviceid = Device, apikey = Key, config = new { hundredDaysKwhData = "000001" } }));
        Assert.Equal("000001", (await probe.WaitAsync(TimeSpan.FromSeconds(5))).Data);
    }

    [Theory]
    [InlineData(504, "deviceUnavailable")]
    [InlineData(400, "rejected")]
    public async Task ProviderCodesEndTheProbeWithoutData(int code, string status)
    {
        var fixture = new ChannelFixture(TimeProvider.System);
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        var sequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        Assert.True(fixture.Receive(new { error = code, deviceid = Device, sequence }));
        Assert.Equal(new EwelinkEnergyHistoryReply(status, code), await probe.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(fixture.Sent);
    }

    [Fact]
    public async Task AMissingAcknowledgementTimesOutAndIsNotRetried()
    {
        var fixture = new ChannelFixture(new FastTimers());
        var reply = await fixture.Channel.RequestEnergyHistoryAsync(Device, default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new EwelinkEnergyHistoryReply("timeout"), reply);
        Assert.Single(fixture.Sent);
        Assert.False(fixture.Channel.Busy);
        // A late acknowledgement after the wait is not taken by anything.
        Assert.False(fixture.Receive(new { error = 0, deviceid = Device, sequence = Sequence(fixture.Sent[0]) }));
    }

    [Fact]
    public async Task AnAcknowledgementWithoutDataEndsAsNoData()
    {
        // Only the data wait (about 10 s) is shortened; the 4 s acknowledgement wait stays real.
        var fixture = new ChannelFixture(new FastTimers { Above = TimeSpan.FromSeconds(5) });
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        var sequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, sequence }));
        Assert.Equal(new EwelinkEnergyHistoryReply("noData", 0), await probe.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(fixture.Sent);
    }

    [Fact]
    public async Task AnActivationIsRefusedWhileAProbeWaitsAndWorksAfterwards()
    {
        var fixture = new ChannelFixture(TimeProvider.System);
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        var sequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        Assert.True(fixture.Channel.Busy);
        await Assert.ThrowsAsync<TimeoutException>(() => fixture.Channel.SendAsync(Device, default));
        Assert.Single(fixture.Sent);
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, sequence, config = new { hundredDaysKwhData = "010203" } }));
        Assert.Equal("ok", (await probe.WaitAsync(TimeSpan.FromSeconds(5))).Status);

        var activation = await fixture.Channel.SendAsync(Device, default);
        var activationSequence = await fixture.NextSequenceAsync("uiActive");
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, sequence = activationSequence }));
        Assert.Equal(0, await activation.WaitAsync(TimeSpan.FromSeconds(5)));
        await WaitUntilAsync(() => !fixture.Channel.Busy);
    }

    [Fact]
    public async Task AProbeWaitsForAnActivationReplyAndNeitherTakesTheOthersReply()
    {
        var fixture = new ChannelFixture(TimeProvider.System);
        var activation = await fixture.Channel.SendAsync(Device, default);
        var activationSequence = await fixture.NextSequenceAsync("uiActive");
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        await Task.Delay(100);
        Assert.Single(fixture.Sent);
        // A data message for the device while only the activation waits is not an activation reply.
        Assert.False(fixture.Receive(new { deviceid = Device, config = new { hundredDaysKwhData = "ffffff" } }));
        Assert.False(activation.IsCompleted);
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, sequence = activationSequence }));
        Assert.Equal(0, await activation.WaitAsync(TimeSpan.FromSeconds(5)));

        var probeSequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        Assert.NotEqual(activationSequence, probeSequence);
        // A repeated activation acknowledgement is not the probe's.
        Assert.False(fixture.Receive(new { error = 504, deviceid = Device, sequence = activationSequence }));
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, sequence = probeSequence, config = new { hundredDaysKwhData = "000102" } }));
        Assert.Equal(new EwelinkEnergyHistoryReply("ok", 0, "000102"), await probe.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task AnActivationWithoutAReplyFreesTheChannelAfterItsWait()
    {
        var clock = new FastTimers();
        var fixture = new ChannelFixture(clock);
        _ = await fixture.Channel.SendAsync(Device, default);
        await fixture.NextSequenceAsync("uiActive");
        await WaitUntilAsync(() => !fixture.Channel.Busy);
        // Only the activation's wait is shortened; the probe keeps its real 4 s acknowledgement wait.
        clock.Fast = false;
        var probe = fixture.Channel.RequestEnergyHistoryAsync(Device, default);
        var sequence = await fixture.NextSequenceAsync("hundredDaysKwh");
        Assert.True(fixture.Receive(new { error = 0, deviceid = Device, sequence, config = new { hundredDaysKwhData = "000000" } }));
        Assert.Equal("ok", (await probe.WaitAsync(TimeSpan.FromSeconds(5))).Status);
    }

    [Fact]
    public void ProbesAreLimitedToOnePerDeviceEveryTenMinutes()
    {
        var clock = new MovableClock(Noon);
        var link = new EwelinkSocketLink(clock);
        Assert.Null(link.ProbeBlockedUntil(Device));
        link.ProbeSent(Device);
        Assert.Equal(Noon.AddMinutes(10), link.ProbeBlockedUntil(Device));
        Assert.Null(link.ProbeBlockedUntil("another-meter"));
        clock.Now = Noon.AddMinutes(9).AddSeconds(59);
        Assert.NotNull(link.ProbeBlockedUntil(Device));
        clock.Now = Noon.AddMinutes(10);
        Assert.Null(link.ProbeBlockedUntil(Device));
    }

    [Fact]
    public void TheLinkForgetsOnlyItsOwnChannel()
    {
        var link = new EwelinkSocketLink(TimeProvider.System);
        var tokens = new EwelinkTokens("eu", "a", "r", Noon.AddHours(1), Noon.AddDays(1), Key);
        var identity = new EwelinkSocketIdentity("owner", [1], tokens);
        var first = new ChannelFixture(TimeProvider.System).Channel;
        var second = new ChannelFixture(TimeProvider.System).Channel;
        link.Attach(identity, first);
        link.Attach(identity, second);
        link.Detach(first);
        Assert.Same(second, link.Current?.Channel);
        link.Detach(second);
        Assert.Null(link.Current);
    }

    private static string Sequence(string frame)
    {
        using var json = JsonDocument.Parse(frame);
        return json.RootElement.GetProperty("sequence").GetString()!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, limit.Token);
    }

    private sealed class ChannelFixture
    {
        private readonly Channel<string> frames = System.Threading.Channels.Channel.CreateUnbounded<string>();
        public List<string> Sent { get; } = [];
        public EwelinkActivationChannel Channel { get; }

        public ChannelFixture(TimeProvider clock) => Channel = new(Key, clock, (text, _) =>
        {
            lock (Sent) Sent.Add(text);
            frames.Writer.TryWrite(text);
            return ValueTask.CompletedTask;
        }, 0);

        public async Task<string> NextSequenceAsync(string parameter)
        {
            var text = await frames.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            using var json = JsonDocument.Parse(text);
            Assert.Equal(parameter, Assert.Single(json.RootElement.GetProperty("params").EnumerateObject()).Name);
            return json.RootElement.GetProperty("sequence").GetString()!;
        }

        public bool Receive(object message)
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(message));
            return Channel.Receive(json.RootElement);
        }
    }

    /// <summary>Real time, with finite waits shortened to 30 ms, so the 4 s and 10 s limits elapse at once.</summary>
    private sealed class FastTimers : TimeProvider
    {
        public bool Fast { get; set; } = true;
        /// <summary>Only waits longer than this are shortened.</summary>
        public TimeSpan Above { get; init; } = TimeSpan.FromMilliseconds(30);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, Fast && dueTime > Above ? TimeSpan.FromMilliseconds(30) : dueTime, period);
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
