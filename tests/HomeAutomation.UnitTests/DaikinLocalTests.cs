using System.Net;
using System.Reflection;
using System.Text;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.DaikinLocal;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.Extensions.Logging;

namespace HomeAutomation.UnitTests;

/// <summary>
/// The read-only local Daikin adapter: parsing of the answers seen on the Sturgel units (firmware 4_2_303), the request guard,
/// the poller's name check, back-off and logging, and the choice between the local reading and ONECTA. No real request is sent.
/// </summary>
public sealed class DaikinLocalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private const string Basic = "ret=OK,type=aircon,reg=eu,dst=1,ver=4_2_303,rev=E8F1A7A,pow=1,err=0,location=0,name=Sturgel%20Kitchen,icon=0," +
        "method=home only,port=30050,id=,pw=,lpw_flag=0,adp_kind=3,pv=3.20,cpv=3,cpv_minor=20,led=1,en_setzone=1,mac=000000000000," +
        "adp_mode=run,en_hol=0,ssid1=hidden,radio1=-48,ssid=hidden,grp_name=,en_grp=0";
    private const string Heating = "ret=OK,pow=1,mode=4,adv=,stemp=22.0,shum=0,dt1=25.0,dt2=M,dt3=25.0,dt4=22.0,dt5=22.0,dt7=25.0," +
        "dh1=AUTO,dh2=50,dh3=0,dh4=0,dh5=0,dh7=AUTO,dhh=50,b_mode=4,b_stemp=22.0,b_shum=0,alert=255,f_rate=A,f_dir=0,b_f_rate=A,b_f_dir=0";
    private const string Sensor = "ret=OK,htemp=21.5,hhum=-,otemp=-,err=0,cmpfreq=999";

    [Fact]
    public void ParsesTheProbedAnswersAndKeepsMissingValuesMissing()
    {
        var basic = DaikinLocalParser.Parse(Basic);
        Assert.Equal("Sturgel Kitchen", DaikinLocalParser.Name(basic));
        Assert.Equal("4_2_303", basic["ver"]);

        var reading = DaikinLocalReading.From(DaikinLocalParser.Parse(Heating), DaikinLocalParser.Parse(Sensor), Now);
        Assert.Equal(new DaikinLocalReading(Now, true, "heating", 22.0m, 21.5m, null, null, "auto", null, "A", 0, null), reading);

        // Dry mode has no target (M), quiet fan; fan-only mode has "--" and a fixed rate; 999 means no compressor value.
        var dry = DaikinLocalReading.From(DaikinLocalParser.Parse("ret=OK,pow=1,mode=2,stemp=M,shum=50,f_rate=B,f_dir=3"),
            DaikinLocalParser.Parse("ret=OK,htemp=23.0,hhum=45,otemp=4.5,err=0,cmpfreq=32"), Now);
        Assert.Equal(("dry", (decimal?)null, "quiet", (decimal?)null, 45m, 4.5m, 32m),
            (dry.Mode, dry.Target, dry.FanMode, dry.Fan, dry.Humidity, dry.Outdoor, dry.CompressorHz));
        var fan = DaikinLocalReading.From(DaikinLocalParser.Parse("ret=OK,pow=0,mode=6,stemp=--,f_rate=5"),
            DaikinLocalParser.Parse("ret=OK,htemp=-,hhum=-,otemp=--,err=0,cmpfreq=999"), Now);
        Assert.Equal((false, "fanOnly", (decimal?)null, "fixed", (decimal?)3, (decimal?)null), (fan.On, fan.Mode, fan.Target, fan.FanMode, fan.Fan, fan.Indoor));
        Assert.Equal(["auto", "auto", "auto", "cooling", null], new[] { "0", "1", "7", "3", "5" }.Select(DaikinLocalReading.ModeOf));

        // Unknown or invalid values are missing, never zero; a malformed pair is dropped; a duplicate key or ret other than OK rejects.
        var odd = DaikinLocalReading.From(DaikinLocalParser.Parse("ret=OK,pow=2,mode=9,stemp=99,f_rate=Z,junk,BAD=1"),
            DaikinLocalParser.Parse("ret=OK,htemp=abc,hhum=150,otemp=,err=x"), Now);
        Assert.Equal(new DaikinLocalReading(Now, null, null, null, null, null, null, null, null, null, null, null), odd);
        Assert.Equal("invalidResponse", Assert.Throws<DaikinLocalFailure>(() => DaikinLocalParser.Parse("ret=OK,pow=1,pow=0")).Status);
        Assert.Equal("refused", Assert.Throws<DaikinLocalFailure>(() => DaikinLocalParser.Parse("ret=PARAM NG,msg=404 Not Found")).Status);
        Assert.Equal("invalidResponse", Assert.Throws<DaikinLocalFailure>(() => DaikinLocalParser.Parse("<html>")).Status);
    }

    [Fact]
    public void TelemetryUsesReceiptTimeAndOnlyReportedValues()
    {
        var reading = DaikinLocalReading.From(DaikinLocalParser.Parse(Heating), DaikinLocalParser.Parse(Sensor), Now);
        var samples = reading.Samples();
        Assert.Equal([Metric.SwitchOn, Metric.OperatingMode, Metric.TargetTemperature, Metric.Temperature], samples.Select(sample => sample.Metric));
        Assert.All(samples, sample => Assert.True(sample.ServerReceivedTimestamp && sample.ObservedAt == Now));
        var fixedFan = DaikinLocalReading.From(DaikinLocalParser.Parse("ret=OK,pow=1,mode=3,stemp=24,f_rate=7"),
            DaikinLocalParser.Parse("ret=OK,htemp=26,hhum=40,otemp=31"), Now).Samples();
        Assert.Equal(5, fixedFan.Single(sample => sample.Metric == Metric.FanSpeed).Number);
        Assert.Equal(31, fixedFan.Single(sample => sample.Metric == Metric.OutdoorTemperature).Number);
        Assert.Equal(40, fixedFan.Single(sample => sample.Metric == Metric.Humidity).Number);
    }

    [Theory]
    [InlineData("192.168.0.110", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("3232235630", false)]
    [InlineData("192.168.0.110:80", false)]
    [InlineData("kitchen.local", false)]
    [InlineData("fd00::1", false)]
    [InlineData(null, false)]
    public void OnlyPrivateIpv4LiteralsAreAccepted(string? host, bool allowed) =>
        Assert.Equal(allowed, DaikinLocalOptions.TryPrivateAddress(host, out _));

    [Fact]
    public void OptionsDefaultOffAndValidateBounds()
    {
        var defaults = new DaikinLocalOptions();
        Assert.False(defaults.Enabled);
        Assert.Equal(60, defaults.PollSeconds);
        Assert.Equal(TimeSpan.FromSeconds(150), defaults.Freshness);
        Assert.Equal(TimeSpan.FromSeconds(150), new TelemetryHoldPolicy(new(), new(), new(), new(), new(), defaults).Hold(SourceSelection.DaikinLocal, Metric.Temperature));
        var valid = new DaikinLocalOptions { Enabled = true, Devices = [new() { Host = "192.168.0.110", DeviceId = 7 }, new() { Host = "192.168.0.121", DeviceId = 8 }] };
        Assert.Empty(valid.Problems());
        Assert.NotEmpty(new DaikinLocalOptions { Enabled = true, PollSeconds = 10, Devices = valid.Devices }.Problems());
        Assert.NotEmpty(new DaikinLocalOptions { Enabled = true, PollSeconds = 901, Devices = valid.Devices }.Problems());
        Assert.NotEmpty(new DaikinLocalOptions { Enabled = true, Devices = [new() { Host = "8.8.8.8", DeviceId = 7 }] }.Problems());
        Assert.NotEmpty(new DaikinLocalOptions { Enabled = true, Devices = [new() { Host = "192.168.0.110", DeviceId = 7 }, new() { Host = "192.168.0.110", DeviceId = 8 }] }.Problems());
        Assert.NotEmpty(new DaikinLocalOptions { Enabled = true }.Problems());
    }

    [Fact]
    public async Task TheClientSendsOnlyGetsToTheFourReadPaths()
    {
        var handler = new Handler((_, _) => Text("ret=OK,pow=1"));
        var client = Client(handler);
        foreach (var path in DaikinLocalClient.Paths) Assert.Equal("1", (await client.GetAsync("192.168.0.110", path, default))["pow"]);
        foreach (var path in new[] { "aircon/set_control_info", "common/set_name", "aircon/get_control_info?pow=1", "aircon/../aircon/set_control_info",
                     "/aircon/get_control_info", "AIRCON/GET_CONTROL_INFO", "" })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetAsync("192.168.0.110", path, default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync("93.184.216.34", DaikinLocalClient.ControlInfo, default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync("localhost", DaikinLocalClient.ControlInfo, default));

        Assert.Equal(4, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal("192.168.0.110", request.RequestUri!.Host);
            Assert.Equal("", request.RequestUri.Query);
        });
        Assert.Equal(DaikinLocalClient.Paths.Select(path => "/" + path), handler.Requests.Select(request => request.RequestUri!.AbsolutePath));
        Assert.DoesNotContain(handler.Requests, request => request.RequestUri!.AbsolutePath.Contains("set_", StringComparison.Ordinal));

        // No public way to choose a method, a body or another path.
        var methods = typeof(DaikinLocalClient).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        var method = Assert.Single(methods);
        Assert.Equal(nameof(DaikinLocalClient.GetAsync), method.Name);
        Assert.Equal([typeof(string), typeof(string), typeof(CancellationToken)], method.GetParameters().Select(parameter => parameter.ParameterType));
        Assert.False(DaikinLocalClient.Handler().AllowAutoRedirect);
    }

    [Fact]
    public async Task RedirectsLargeAnswersFailuresAndTimeoutsAreRefused()
    {
        async Task<string> Status(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
            (await Assert.ThrowsAsync<DaikinLocalFailure>(() => Client(new Handler(send)).GetAsync("192.168.0.110", DaikinLocalClient.BasicInfo, default))).Status;

        Assert.Equal("redirect", await Status((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
            { Headers = { Location = new Uri("http://8.8.8.8/") } })));
        Assert.Equal("notSupported", await Status((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        Assert.Equal("http500", await Status((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))));
        var large = "ret=OK," + new string('x', DaikinLocalClient.MaximumBytes);
        Assert.Equal("tooLarge", await Status((_, _) => Text(large)));
        Assert.Equal("tooLarge", await Status((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new MemoryStream(Encoding.ASCII.GetBytes(large))) })));
        Assert.Equal("unreachable", await Status((_, _) => throw new HttpRequestException("No route to host")));
        Assert.Equal("timeout", await Status(async (_, ct) => { await Task.Delay(TimeSpan.FromSeconds(30), ct); return new HttpResponseMessage(); }));
        Assert.Equal(TimeSpan.FromSeconds(3), DaikinLocalClient.Timeout);
    }

    [Fact]
    public async Task ANameMismatchStoresNothingAndWarnsOnce()
    {
        var name = "Sturgel Big Room";
        var handler = new Handler((request, _) => Text(request.RequestUri!.AbsolutePath switch
        {
            "/common/basic_info" => Basic.Replace("Sturgel%20Kitchen", Uri.EscapeDataString(name), StringComparison.Ordinal),
            "/aircon/get_control_info" => Heating,
            _ => Sensor,
        }));
        var (poller, store, status, log, clock) = Poller(handler, Device("192.168.0.110", 7));

        await poller.RunDueAsync(default);
        clock.Now += TimeSpan.FromMinutes(1);
        await poller.RunDueAsync(default);
        Assert.Empty(store.Saved);
        Assert.Equal(DaikinLocalState.NameMismatch, status.Get(7)!.State);
        Assert.Single(log.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.All(handler.Requests, request => Assert.Equal("/common/basic_info", request.RequestUri!.AbsolutePath));

        name = " sturgel  KITCHEN ";
        clock.Now += TimeSpan.FromMinutes(1);
        await poller.RunDueAsync(default);
        var saved = Assert.Single(store.Saved);
        Assert.Equal(7, saved.Target.DeviceId);
        Assert.Equal(DaikinLocalState.Reachable, status.Get(7)!.State);
        Assert.Equal("gw:climate", status.Get(7)!.ExternalId);
        Assert.Single(log.Entries, entry => entry.Level == LogLevel.Information);
        // A custom display name also matches.
        Assert.True(DaikinLocalPoller.NameMatches("Кухня", new(7, 1, 3, "gw:climate", "Sturgel Kitchen", "Кухня")));
        Assert.False(DaikinLocalPoller.NameMatches(null, new(7, 1, 3, "gw:climate", "Sturgel Kitchen", null)));
    }

    [Fact]
    public async Task AnUnreachableAddressBacksOffAloneAndLogsOnlyStateChanges()
    {
        var kitchenDown = true;
        var handler = new Handler((request, _) =>
        {
            if (request.RequestUri!.Host == "192.168.0.110" && kitchenDown) throw new HttpRequestException("No route to host");
            var path = request.RequestUri.AbsolutePath;
            return Text(path == "/common/basic_info"
                ? Basic.Replace("Sturgel%20Kitchen", request.RequestUri.Host == "192.168.0.110" ? "Sturgel%20Kitchen" : "Sturgel%20Room%201", StringComparison.Ordinal)
                : path == "/aircon/get_control_info" ? Heating : Sensor);
        });
        var (poller, store, status, log, clock) = Poller(handler, Device("192.168.0.110", 7), Device("192.168.0.121", 8));

        var waits = new List<TimeSpan>();
        for (var pass = 0; pass < 12; pass++)
        {
            await poller.RunDueAsync(default);
            waits.Add(status.Get(7)!.NextAttemptAt - clock.Now);
            clock.Now += TimeSpan.FromSeconds(60);
        }
        // Room 1 kept its 60-second cadence; the kitchen backed off 120, 240, then 300 seconds at most.
        Assert.Equal(12, store.Saved.Count(item => item.Target.DeviceId == 8));
        Assert.DoesNotContain(store.Saved, item => item.Target.DeviceId == 7);
        Assert.Equal(TimeSpan.FromSeconds(120), waits[0]);
        Assert.True(status.Get(7)!.Failures >= 4);
        Assert.Equal(TimeSpan.FromSeconds(300), new DaikinLocalPoller(new() { PollSeconds = 60 }, Client(handler), store, status, clock,
            new ListLogger<DaikinLocalPoller>()).Backoff(9));
        Assert.Equal(DaikinLocalState.Unreachable, status.Get(7)!.State);
        Assert.Equal("unreachable", status.Get(7)!.Problem);
        var kitchen = log.Entries.Where(entry => entry.Message.Contains("device 7", StringComparison.Ordinal)).ToList();
        Assert.Single(kitchen);
        Assert.Equal(LogLevel.Information, kitchen[0].Level);
        Assert.Contains("normal without the LAN or VPN", kitchen[0].Message, StringComparison.Ordinal);

        kitchenDown = false;
        clock.Now += TimeSpan.FromMinutes(5);
        await poller.RunDueAsync(default);
        await poller.RunDueAsync(default);
        Assert.Equal(DaikinLocalState.Reachable, status.Get(7)!.State);
        Assert.Equal(2, log.Entries.Count(entry => entry.Message.Contains("device 7", StringComparison.Ordinal)));
        Assert.Single(store.Saved, item => item.Target.DeviceId == 7);
    }

    [Fact]
    public async Task AnUnknownDeviceIdIsNeverRead()
    {
        var handler = new Handler((_, _) => Text(Basic));
        var (poller, store, status, log, _) = Poller(handler, Device("192.168.0.110", 99));
        await poller.RunDueAsync(default);
        Assert.Empty(handler.Requests);
        Assert.Empty(store.Saved);
        Assert.Equal(DaikinLocalState.Unbound, status.Get(99)!.State);
        Assert.Single(log.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void TheSharedRulePrefersFreshThenNewestThenLocal()
    {
        var hold = TimeSpan.FromMinutes(5);
        (string Source, DateTimeOffset? At) Cloud(int minutes) => ("daikin", Now.AddMinutes(-minutes));
        (string Source, DateTimeOffset? At) Local(int minutes) => (SourceSelection.DaikinLocal, Now.AddMinutes(-minutes));
        string Pick(params (string Source, DateTimeOffset? At)[] items) => SourceSelection.Pick(items.Select(item => Tuple.Create(item.Source, item.At)),
            item => item.Item2, item => item.Item1, item => item.Item1 == "daikin" ? TimeSpan.FromMinutes(35) : hold, Now)!.Item1;

        Assert.Equal(SourceSelection.DaikinLocal, Pick(Cloud(10), Local(1)));          // local fresh and newer
        Assert.Equal("daikin", Pick(Cloud(10), Local(8)));                              // local stale: ONECTA
        Assert.Equal("daikin", Pick(Cloud(1), Local(3)));                               // both fresh: the newest
        Assert.Equal(SourceSelection.DaikinLocal, Pick(Cloud(2), Local(2)));            // tie: local
        Assert.Equal(SourceSelection.DaikinLocal, Pick(Cloud(50), Local(40)));          // nothing fresh: the newest
        Assert.Equal(1, TelemetryHistoryReader.SourcePriority("daikin"));
        Assert.True(TelemetryHistoryReader.SourcePriority(SourceSelection.DaikinLocal) > TelemetryHistoryReader.SourcePriority("daikin"));
    }

    [Fact]
    public void TheCardFallsBackToOnectaWithAReasonAndUnreachableIsNotOffline()
    {
        var cloud = View(Now.AddMinutes(-6));
        var reading = new DaikinLocalReading(Now.AddSeconds(-20), false, "cooling", 24m, 25.5m, 30m, null, "fixed", 2m, "4", 0, null);
        var freshness = TimeSpan.FromSeconds(150);

        var local = DaikinLocalView.Merge(cloud, Status(DaikinLocalState.Reachable, reading), Now, freshness);
        Assert.Equal((DaikinReadingSources.Local, Now.AddSeconds(-20)), (local.ReadingSource, local.ReadingAt));
        Assert.Equal(("off", "cooling", 24m, 25.5m, 30m, "fixed", 2m), (local.Power, local.Mode, local.Target, local.Indoor, local.Outdoor, local.FanMode, local.Fan));
        Assert.Equal(48m, local.Humidity);                         // the unit reports none locally ('-'): ONECTA's value stays
        Assert.Same(cloud.Controls, local.Controls);               // controls and commands stay ONECTA's

        // Unreachable (no VPN): ONECTA values, a reason, and the device keeps its cloud connectivity.
        var unreachable = DaikinLocalView.Merge(cloud, Status(DaikinLocalState.Unreachable, reading with { ReceivedAt = Now.AddMinutes(-20) }), Now, freshness);
        Assert.Equal((DaikinReadingSources.Cloud, Now.AddMinutes(-6), "Локалната връзка не е достъпна."),
            (unreachable.ReadingSource, unreachable.ReadingAt, unreachable.ReadingNote));
        Assert.Equal(("on", "heating", 21m, Connectivity.Online, ReadingQuality.Fresh),
            (unreachable.Power, unreachable.Mode, unreachable.Target, unreachable.Connectivity, unreachable.Quality));

        var stale = DaikinLocalView.Merge(cloud, Status(DaikinLocalState.Reachable, reading with { ReceivedAt = Now.AddMinutes(-4) }), Now, freshness);
        Assert.Equal((DaikinReadingSources.Cloud, "Локалните данни са стари."), (stale.ReadingSource, stale.ReadingNote));
        var newerCloud = DaikinLocalView.Merge(View(Now.AddSeconds(-5)), Status(DaikinLocalState.Reachable, reading), Now, freshness);
        Assert.Equal(DaikinReadingSources.Cloud, newerCloud.ReadingSource);
        Assert.Equal("Облачните данни са по-нови от локалните.", newerCloud.ReadingNote);
        Assert.Equal("Климатикът на локалния адрес има друго име; локалните данни не се ползват.",
            DaikinLocalView.Merge(cloud, Status(DaikinLocalState.NameMismatch, null), Now, freshness).ReadingNote);
        var none = DaikinLocalView.Merge(cloud, null, Now, freshness);
        Assert.Equal((DaikinReadingSources.Cloud, (string?)null), (none.ReadingSource, none.ReadingNote));

        // A stale ONECTA snapshot with a fresh local reading reads fresh and online; a local error code is shown.
        var old = DaikinLocalView.Merge(View(Now.AddHours(-2)) with { Quality = ReadingQuality.Stale, Connectivity = Connectivity.Unknown },
            Status(DaikinLocalState.Reachable, reading with { Error = 5 }), Now, freshness);
        Assert.Equal((ReadingQuality.Fresh, Connectivity.Online, "LAN-5"), (old.Quality, old.Connectivity, old.Fault));
    }

    [Fact]
    public void TheDashboardTileFollowsTheSameChoice()
    {
        var device = new DaikinDevice("gw", "climate", "Sturgel Kitchen", "dx4", Connectivity.Online, Now.AddMinutes(-6), Now.AddMinutes(-6),
            "on", "heating", 21m, null, 22m, null, null, "auto", DaikinMapping.ReadOnlyControls, null, DaikinEquipment.AirConditioner, Available: true,
            ProviderReceivedAt: Now.AddMinutes(-5));
        DashboardSources.LocalReading Local(string metric, int seconds, double? number = null, bool? flag = null, string? code = null) =>
            new("id", metric, Now.AddSeconds(-seconds).UtcDateTime, number, flag, code);

        var fresh = DashboardSources.ProjectDaikin("id", device, 1,
            [Local("Temperature", 20, 23.5), Local("SwitchOn", 20, flag: false), Local("Humidity", 20, 44)], TelemetryHoldPolicy.Defaults(), Now)
            .ToDictionary(source => source.Metric);
        Assert.Equal(23.5, fresh[Metric.Temperature].Reading!.Number);
        Assert.Equal("serverReceived", fresh[Metric.Temperature].Reading!.Provenance);
        Assert.False(fresh[Metric.SwitchOn].Reading!.Flag);
        Assert.Equal(44, fresh[Metric.Humidity].Reading!.Number);        // a local-only metric
        Assert.Equal(22, fresh[Metric.TargetTemperature].Reading!.Number); // ONECTA-only metric unchanged
        Assert.Equal("daikin:id:Temperature", fresh[Metric.Temperature].Key);

        var stale = DashboardSources.ProjectDaikin("id", device, 1, [Local("Temperature", 400, 23.5)], TelemetryHoldPolicy.Defaults(), Now)
            .ToDictionary(source => source.Metric);
        Assert.Equal(21, stale[Metric.Temperature].Reading!.Number);
    }

    private static DaikinDeviceView View(DateTimeOffset observed) => new("id", "Sturgel Kitchen", "dx4", null, Connectivity.Online, observed, observed,
        ReadingQuality.Fresh, "on", "heating", 21m, 5m, 21m, 48m, null, "auto", null, new([], [], null, null), null, DaikinEquipment.AirConditioner,
        null, observed, [], ReadingAt: observed);

    private static DaikinLocalDeviceStatus Status(DaikinLocalState state, DaikinLocalReading? reading) =>
        new(7, "192.168.0.110", state, Now, Reading: reading, ExternalId: "gw:climate");

    private static DaikinLocalDeviceOptions Device(string host, long id) => new() { Host = host, DeviceId = id };

    private static (DaikinLocalPoller, FakeStore, DaikinLocalStatus, ListLogger<DaikinLocalPoller>, SettableClock) Poller(Handler handler,
        params DaikinLocalDeviceOptions[] devices)
    {
        var options = new DaikinLocalOptions { Enabled = true, Devices = [.. devices] };
        var store = new FakeStore();
        var status = new DaikinLocalStatus();
        var log = new ListLogger<DaikinLocalPoller>();
        var clock = new SettableClock(Now);
        return (new DaikinLocalPoller(options, Client(handler), store, status, clock, log), store, status, log, clock);
    }

    private static DaikinLocalClient Client(Handler handler)
    {
        var http = new HttpClient(handler);
        DaikinLocalClient.Configure(http);
        return new DaikinLocalClient(http);
    }

    private static Task<HttpResponseMessage> Text(string body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.ASCII, "text/plain") });

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return send(request, cancellationToken);
        }
    }

    private sealed class FakeStore : IDaikinLocalStore
    {
        public List<(DaikinLocalTarget Target, IReadOnlyList<Sample> Samples)> Saved { get; } = [];

        public Task<DaikinLocalTarget?> TargetAsync(long deviceId, CancellationToken ct) => Task.FromResult(deviceId switch
        {
            7 => new DaikinLocalTarget(7, 1, 3, "gw:climate", "Sturgel Kitchen", null),
            8 => new DaikinLocalTarget(8, 1, 4, "gw8:climate", "Sturgel Room 1", null),
            _ => (DaikinLocalTarget?)null,
        });

        public Task SaveAsync(DaikinLocalTarget target, IReadOnlyList<Sample> samples, CancellationToken ct)
        {
            Saved.Add((target, samples));
            return Task.CompletedTask;
        }
    }

    private sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
