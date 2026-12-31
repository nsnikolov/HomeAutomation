using System.Text.Json;
using System.Threading.Channels;
using HomeAutomation.Infrastructure.Ewelink;

namespace HomeAutomation.UnitTests;

/// <summary>
/// The manual <c>hundredDaysKwh</c> probe (prompt 0093): decoding, and the command channel's acknowledgement, data,
/// failure and exclusivity rules. Nothing here contacts a provider; the channel's send is a fixture.
/// </summary>
public sealed class EwelinkEnergyHistoryTests
{
    private const string Key = "fixture-account";
    private const string Device = "fixture-meter";
    private static readonly DateTimeOffset Noon = new(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DecodesSixHexCharactersPerDayNewestFirst()
    {
        // 0x01 + 0x23/100, 0, 0x0a + 0xbc/100, 0xff + 0xff/100.
        var decoded = EwelinkEnergyHistory.Decode("010203" + "000000" + "0A0B0C" + "ffffff");
        Assert.Null(decoded.Error);
        Assert.Equal(["010203", "000000", "0A0B0C", "ffffff"], decoded.Days.Select(day => day.Group));
        Assert.Equal([1.35, 0, 11.88, 257.55], decoded.Days.Select(day => day.Kwh));
        Assert.Equal(13.23, EwelinkEnergyHistory.Sum(decoded.Days, 3), 6);
    }

    [Fact]
    public void DecodesAFullHundredDayString()
    {
        var raw = string.Concat(Enumerable.Range(0, 100).Select(day => $"{day % 16:x2}0{day % 10}0{day % 10}"));
        Assert.Equal(600, raw.Length);
        var decoded = EwelinkEnergyHistory.Decode(raw);
        Assert.Null(decoded.Error);
        Assert.Equal(100, decoded.Days.Count);
        Assert.Equal(0, decoded.Days[0].Kwh);
        Assert.Equal(15 + 0x55 / 100d, decoded.Days[15].Kwh, 6);
        Assert.Equal(Math.Round(decoded.Days.Take(7).Sum(day => day.Kwh), 2), EwelinkEnergyHistory.Sum(decoded.Days, 7));
        Assert.Equal(Math.Round(decoded.Days.Sum(day => day.Kwh), 2), EwelinkEnergyHistory.Sum(decoded.Days, 100));
    }

    [Theory]
    [InlineData(null, "empty")]
    [InlineData("", "empty")]
    [InlineData("01020", "incompleteData")]
    [InlineData("0102030405", "incompleteData")]
    [InlineData("01020g", "invalidCharacters")]
    [InlineData("01 203", "invalidCharacters")]
    [InlineData("-10203", "invalidCharacters")]
    public void InvalidDataIsAnErrorWithoutAnException(string? raw, string error)
    {
        var decoded = EwelinkEnergyHistory.Decode(raw);
        Assert.Equal(error, decoded.Error);
        Assert.Empty(decoded.Days);
    }

    [Fact]
    public void MoreThanAHundredDaysIsAnError() =>
        Assert.Equal("tooLong", EwelinkEnergyHistory.Decode(string.Concat(Enumerable.Repeat("000000", 101))).Error);

    [Fact]
    public void ResultAssumesIndexZeroIsTodayInSofiaAndMarksIt()
    {
        // 23:30 UTC on 31 December is already 1 January in Sofia (UTC+2).
        var late = new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero);
        var result = EwelinkService.Result(new("ok", 0, "010203000000"), late, 2);
        Assert.Equal("ok", result.Status);
        Assert.Equal(["2027-01-01", "2026-12-31"], result.Days.Select(day => day.Date));
        Assert.Equal([0, 1], result.Days.Select(day => day.Index));
        Assert.Equal(12, result.Length);
        Assert.Equal(1.35, result.Last7Kwh);
        Assert.Equal(2, result.DeviceTimeZone);
        Assert.Contains("assume", result.DateAssumption, StringComparison.Ordinal);

        var invalid = EwelinkService.Result(new("ok", 0, "0102"), late, null);
        Assert.Equal("invalidData", invalid.Status);
        Assert.Equal("incompleteData", invalid.DecodeError);
        Assert.Equal("0102", invalid.Raw);
        Assert.Empty(invalid.Days);
        Assert.Null(invalid.Last7Kwh);

        var unavailable = EwelinkService.Result(new("deviceUnavailable", 504), late, null);
        Assert.Equal(("deviceUnavailable", 504), (unavailable.Status, unavailable.ProviderCode));
        Assert.Null(unavailable.Raw);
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
