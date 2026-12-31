using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Ewelink;

public interface IEwelinkLiveNotifier
{
    Task ChangedAsync(long property, CancellationToken ct, bool electricalTelemetry = false);
}

internal sealed record EwelinkSocketIdentity(string Owner, byte[] Envelope, EwelinkTokens Tokens)
{
    public bool Matches(EwelinkAccount? account, DateTimeOffset now) =>
        account is { Envelope: not null } && account.Owner == Owner && account.Status != "reauthorizationRequired" &&
        Tokens.AccessExpires > now && account.Envelope.AsSpan().SequenceEqual(Envelope);
}

public sealed partial class EwelinkService
{
    internal async Task<(EwelinkSocketIdentity Identity, Uri Address)?> OpenSocketAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (!await SchemaReadyAsync(ct)) return null;
            var account = await store.AccountAsync(ct);
            if (account?.Envelope is null || account.Status == "reauthorizationRequired") return null;
            var now = clock.GetUtcNow();
            if (account.Status is not ("connected" or "partial") && Utc(account.NextSync) > now)
                throw new EwelinkFailure("socketDeferred", Utc(account.NextSync));
            var tokens = vault.Open(account.Owner, options.AppId!, account.Envelope);
            if (tokens.AccessExpires <= now || tokens.AccountKey is null) return null;
            var address = await client.DispatchAsync(tokens, ct);
            return (new(account.Owner, account.Envelope, tokens), address);
        }
        finally { gate.Release(); }
    }

    internal async Task<(long Property, int ElectricalSamples)?> IngestSocketEventAsync(EwelinkSocketIdentity identity,
        string externalId, JsonElement parameters, EwelinkSocketTime time, CancellationToken ct, EwelinkSocketTrace? diagnostics)
    {
        await gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            var trace = diagnostics is not null && EwelinkMapping.HasElectricalFields(parameters) ? diagnostics : null;
            if (time.At < now - EwelinkSocketProtocol.Freshness || time.At > now)
            {
                trace?.Count("reject.expiredBeforeIngest");
                return null;
            }
            if (!identity.Matches(await store.AccountAsync(ct), now))
            {
                trace?.Count("reject.accountChanged");
                return null;
            }
            var row = (await store.DevicesAsync(identity.Owner, ct)).SingleOrDefault(device => device.ExternalId == externalId);
            if (row is null)
            {
                trace?.Count("reject.unknownDevice");
                return null;
            }
            trace?.Count("matchedInventory");
            if (row.PropertyId is not { } property || !await permissions.CanReadAsync(identity.Owner, property, ct))
            {
                trace?.Count("reject.propertyScope");
                return null;
            }
            var device = row.Device;
            if (device.Shared)
            {
                trace?.Count("reject.sharedDevice");
                return null;
            }
            var (snapshot, samples) = EwelinkMapping.MergeEvent(device, parameters, time.At, trace, time.Source);
            if (samples.Count == 0) return null;
            var electricalSamples = samples.Count(sample => EwelinkElectricalReporting.IsElectrical(sample.Metric));
            if (time.Source == EwelinkSocketTimeSource.ServerReceived)
            {
                if (!await store.ReceiveTimeSchemaReadyAsync(ct))
                {
                    trace?.Count("reject.receiveTimeSchemaRequired");
                    return null;
                }
                trace?.Count("acceptedServerReceivedFrames");
            }
            if (electricalSamples > 0) trace?.Count("acceptedElectricalFrames");
            try
            {
                await IngestAsync(property, row.RoomId, snapshot, includeRelay: false, ct, samples);
            }
            catch when (!ct.IsCancellationRequested)
            {
                trace?.Count("failure.telemetryWrite");
                throw;
            }
            if (electricalSamples > 0) trace?.Count("persistedElectricalSamples", electricalSamples);
            try
            {
                await store.SaveAsync(identity.Owner, snapshot, ct);
            }
            catch when (!ct.IsCancellationRequested)
            {
                trace?.Count("failure.cardSnapshotWrite");
                throw;
            }
            if (electricalSamples > 0) trace?.Count("cardSnapshotsSaved");
            return (property, electricalSamples);
        }
        finally { gate.Release(); }
    }
}

internal sealed class EwelinkSocketWorker(IServiceScopeFactory scopes, EwelinkOptions options, TimeProvider clock,
    EwelinkElectricalReporting electrical, EwelinkCollectionStats stats, EwelinkSocketLink link, ILogger<EwelinkSocketWorker> logger)
    : BackgroundService
{
    private bool Activates => options.LiveElectricalConfigured || options.ElectricalCollectionConfigured;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.IsConfigured) return;
        if (options.ContinuousElectricalCollection && !options.ElectricalCollectionConfigured)
            logger.LogWarning("eWeLink continuous electrical collection is disabled: it requires EnableWebSocket and ElectricalCollectionSeconds from 300 to 3600.");
        if (!options.EnableWebSocket) return;
        logger.LogInformation("eWeLink electrical collection mode {Mode}, requested interval {IntervalSeconds}s, live viewing {LiveViewing}.",
            options.ElectricalCollectionConfigured ? "backgroundWindows" : options.LiveElectricalConfigured ? "viewerOnly" : "passive",
            options.ElectricalCollectionConfigured ? options.ElectricalCollectionSeconds : null, options.LiveElectricalConfigured);
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            var started = clock.GetTimestamp();
            var delay = TimeSpan.FromMinutes(1);
            try
            {
                (EwelinkSocketIdentity Identity, Uri Address)? connection;
                await using (var scope = scopes.CreateAsyncScope())
                    connection = await scope.ServiceProvider.GetRequiredService<EwelinkService>().OpenSocketAsync(ct);
                if (connection is { } active)
                {
                    var trace = options.WebSocketDiagnostics ? new EwelinkSocketTrace() : null;
                    using var socket = new ClientWebSocket();
                    socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                    socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15), clock))
                    using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token))
                        await socket.ConnectAsync(active.Address, transport, connect.Token);
                    await EwelinkSocketSession.RunAsync(socket, active.Identity.Tokens, options.AppId!, clock,
                        () => logger.LogInformation("eWeLink WebSocket authenticated."),
                        (id, parameters, at, token) => ReceiveAsync(active.Identity, id, parameters, at, token, trace),
                        token => CheckIdentityAsync(active.Identity, token), ct,
                        (channel, token) => RunChannelAsync(active.Identity, channel, token, trace),
                        trace, logger);
                    failures = 0;
                    delay = EwelinkSocketProtocol.ReconnectDelay(1);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                if (clock.GetElapsedTime(started) >= TimeSpan.FromMinutes(5)) failures = 0;
                failures = Math.Min(failures + 1, 7);
                delay = EwelinkSocketProtocol.ReconnectDelay(failures);
                if (error is EwelinkFailure failure)
                {
                    if (failure.RetryAt - clock.GetUtcNow() is { } wait && wait > delay) delay = wait;
                    logger.LogWarning("eWeLink WebSocket deferred with {Status}, HTTP {HttpStatus}, provider code {ProviderCode}.",
                        failure.Status, failure.HttpStatus, failure.ProviderCode);
                }
                else
                    logger.LogWarning("eWeLink WebSocket deferred with {ErrorType}.", error.GetType().Name);
            }
            await Task.Delay(delay, clock, ct);
        }
    }

    /// <summary>
    /// Publishes the session's command channel for the manual energy-history probe while the socket is authenticated, and
    /// runs the activation loop when electrical reporting is configured.
    /// </summary>
    private async Task RunChannelAsync(EwelinkSocketIdentity identity, EwelinkActivationChannel channel, CancellationToken ct,
        EwelinkSocketTrace? trace)
    {
        link.Attach(identity, channel);
        try
        {
            if (Activates) await ActivateAsync(identity, channel, ct, trace);
            else await Task.Delay(Timeout.InfiniteTimeSpan, clock, ct);
        }
        finally { link.Detach(channel); }
    }

    private Task ActivateAsync(EwelinkSocketIdentity identity, EwelinkActivationChannel channel, CancellationToken ct,
        EwelinkSocketTrace? trace) =>
        new EwelinkElectricalCollector(electrical, stats, clock, logger)
            .RunAsync(identity.Owner, new ScopedActivationHost(scopes, identity, stats), channel, ct, trace);

    private sealed class ScopedActivationHost(IServiceScopeFactory scopes, EwelinkSocketIdentity identity, EwelinkCollectionStats stats)
        : IEwelinkActivationHost
    {
        public async Task<IReadOnlyList<EwelinkRow>> TargetsAsync(CancellationToken ct)
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<EwelinkService>().ElectricalTargetsAsync(identity, ct, stats);
        }

        public async Task<Task<int>?> SendAsync(EwelinkRow target, EwelinkActivationChannel channel, CancellationToken ct)
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<EwelinkService>()
                .SendElectricalActivationAsync(identity, target, channel, ct);
        }

        public async Task NotifyAsync(long property, CancellationToken ct)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IEwelinkLiveNotifier>().ChangedAsync(property, ct);
        }
    }

    private async Task<bool> CheckIdentityAsync(EwelinkSocketIdentity identity, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var account = await scope.ServiceProvider.GetRequiredService<IEwelinkStore>().AccountAsync(ct);
        return identity.Matches(account, clock.GetUtcNow());
    }

    private async Task ReceiveAsync(EwelinkSocketIdentity identity, string id, JsonElement parameters, EwelinkSocketTime time,
        CancellationToken ct, EwelinkSocketTrace? trace)
    {
        await using var scope = scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<EwelinkService>();
        var result = await service.IngestSocketEventAsync(identity, id, parameters, time, ct, trace);
        if (result is { } assigned)
        {
            if (assigned.ElectricalSamples > 0) stats.Persisted(id, assigned.ElectricalSamples);
            var notifier = scope.ServiceProvider.GetRequiredService<IEwelinkLiveNotifier>();
            try
            {
                await notifier.ChangedAsync(assigned.Property, ct, assigned.ElectricalSamples > 0);
                if (assigned.ElectricalSamples > 0) trace?.Count("signalRSent");
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                // History is already persisted; a browser notification failure must not end the collection session.
                if (assigned.ElectricalSamples > 0) trace?.Count("failure.signalRSend");
                stats.Count("failure.signalRSend");
                logger.LogWarning("eWeLink live notification failed with {ErrorType}; telemetry was already stored.", error.GetType().Name);
            }
        }
    }
}

internal static class EwelinkSocketSession
{
    private sealed record Report(string Device, JsonElement Parameters, EwelinkSocketTime Time);

    public static async Task RunAsync(WebSocket socket, EwelinkTokens tokens, string appId, TimeProvider clock, Action authenticated,
        Func<string, JsonElement, EwelinkSocketTime, CancellationToken, Task> observed,
        Func<CancellationToken, Task<bool>> checkIdentity, CancellationToken ct,
        Func<EwelinkActivationChannel, CancellationToken, Task>? activate = null,
        EwelinkSocketTrace? trace = null, ILogger? traceLogger = null)
    {
        var now = clock.GetUtcNow();
        var sequence = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        TimeSpan? heartbeat;
        var buffer = new byte[64 * 1024];
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15), clock))
        using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct))
        {
            await SendAsync(socket, EwelinkSocketProtocol.Handshake(tokens, appId, now, sequence), handshake.Token);
            using var reply = JsonDocument.Parse(await ReadAsync(socket, buffer, handshake.Token));
            heartbeat = EwelinkSocketProtocol.Heartbeat(reply.RootElement, sequence, tokens.AccountKey!, clock.GetUtcNow());
        }
        authenticated();
        trace?.Count("authenticated");
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var sendGate = new SemaphoreSlim(1, 1);
        async ValueTask Send(string text, CancellationToken token)
        {
            await sendGate.WaitAsync(token);
            try { await SendAsync(socket, text, token); }
            finally { sendGate.Release(); }
        }
        var channel = activate is null ? null : new EwelinkActivationChannel(tokens.AccountKey!, clock, Send, now.ToUnixTimeMilliseconds());
        // Keep ACK handling independent from database ingestion, which can wait behind HTTP reconciliation.
        var reports = Channel.CreateBounded<Report>(new BoundedChannelOptions(128)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
        }, dropped =>
        {
            if (trace is not null && EwelinkMapping.HasElectricalFields(dropped.Parameters)) trace.Count("reject.queueOverflow");
        });
        var read = ReceiveAsync(socket, tokens.AccountKey!, buffer, clock, reports.Writer, channel, session.Token, trace);
        var process = ProcessAsync();
        var ping = HeartbeatAsync(Send, heartbeat, clock, session.Token);
        var identity = WatchIdentityAsync(tokens.AccessExpires, clock, checkIdentity, session.Token);
        var activation = channel is null ? Task.Delay(Timeout.InfiniteTimeSpan, clock, session.Token)
            : activate!(channel, session.Token);
        var tasks = new[] { read, process, ping, identity, activation,
            trace is not null && traceLogger is not null ? trace.ReportAsync(traceLogger, clock, session.Token)
                : Task.Delay(Timeout.InfiniteTimeSpan, clock, session.Token) };
        var first = await Task.WhenAny(tasks);
        await session.CancelAsync();
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        finally { if (traceLogger is not null) trace?.Flush(traceLogger); }
        await first;

        async Task ProcessAsync()
        {
            await foreach (var report in reports.Reader.ReadAllAsync(session.Token))
                await observed(report.Device, report.Parameters, report.Time, session.Token);
        }
    }

    private static async Task ReceiveAsync(WebSocket socket, string key, byte[] buffer, TimeProvider clock,
        ChannelWriter<Report> reports, EwelinkActivationChannel? channel,
        CancellationToken ct, EwelinkSocketTrace? trace)
    {
        while (!ct.IsCancellationRequested)
        {
            var message = await ReadAsync(socket, buffer, ct);
            var receivedAt = clock.GetUtcNow();
            trace?.Count("frames");
            if (message.Span.SequenceEqual("pong"u8)) continue;
            JsonDocument json;
            try { json = JsonDocument.Parse(message); }
            catch (JsonException) { trace?.Count("reject.invalidJson"); continue; }
            using (json)
            {
                var data = json.RootElement;
                if (channel?.Receive(data) == true) continue;
                var parameters = EwelinkMapping.Node(data, "params");
                var electrical = trace is not null && EwelinkMapping.HasElectricalFields(parameters) ? trace : null;
                electrical?.Shape(data, parameters);
                if (trace is not null && EwelinkMapping.Text(data, "action", 16) == "update")
                    trace.Count($"updateFrames.params.{parameters.ValueKind}");
                if (EwelinkSocketProtocol.DeviceEventTime(data, receivedAt, electrical) is not { } time) continue;
                if (EwelinkMapping.Text(data, "apikey", 256) != key)
                {
                    electrical?.Count("reject.accountKey");
                    continue;
                }
                if (EwelinkMapping.Id(data, "deviceid") is not { } id)
                {
                    electrical?.Count("reject.deviceId");
                    continue;
                }
                if (parameters.ValueKind != JsonValueKind.Object) continue;
                electrical?.Count("queuedElectricalFrames");
                reports.TryWrite(new(id, parameters.Clone(), time));
            }
        }
    }

    private static async Task HeartbeatAsync(Func<string, CancellationToken, ValueTask> send, TimeSpan? interval,
        TimeProvider clock, CancellationToken ct)
    {
        if (interval is null) await Task.Delay(Timeout.InfiniteTimeSpan, clock, ct);
        else
        {
            using var timer = new PeriodicTimer(interval.Value, clock);
            while (await timer.WaitForNextTickAsync(ct)) await send("ping", ct);
        }
    }

    private static async Task WatchIdentityAsync(DateTimeOffset expires, TimeProvider clock,
        Func<CancellationToken, Task<bool>> check, CancellationToken ct)
    {
        while (await check(ct))
        {
            var remaining = expires - clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero) break;
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, remaining.TotalSeconds)), clock, ct);
        }
    }

    private static ValueTask SendAsync(WebSocket socket, string text, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text).AsMemory(), WebSocketMessageType.Text, true, ct);

    private static async Task<ReadOnlyMemory<byte>> ReadAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        var length = 0;
        while (length < buffer.Length)
        {
            var fragment = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
            if (fragment.MessageType == WebSocketMessageType.Close) throw new EwelinkFailure("socketClosed");
            if (fragment.MessageType != WebSocketMessageType.Text) break;
            length += fragment.Count;
            if (fragment.EndOfMessage) return buffer.AsMemory(0, length);
        }
        throw new EwelinkFailure("invalidSocketFrame");
    }
}

/// <summary>The outcome of one <c>hundredDaysKwh</c> request on the account socket (prompt 0093).</summary>
internal sealed record EwelinkEnergyHistoryReply(string Status, int? ProviderCode = null, string? Data = null);

/// <summary>
/// The command channel of one authenticated account socket. It carries <c>uiActive</c> activations and the manual
/// <c>hundredDaysKwh</c> probe, one at a time: a request holds the channel from its send until its reply arrives or its
/// wait ends, so a probe and an activation never wait for replies at the same moment and never take each other's reply.
/// </summary>
internal sealed class EwelinkActivationChannel(string key, TimeProvider clock, Func<string, CancellationToken, ValueTask> send,
    long handshakeSequence)
{
    internal static readonly TimeSpan ActivationReplyTimeout = TimeSpan.FromSeconds(4);
    internal static readonly TimeSpan ProbeAcknowledgementTimeout = TimeSpan.FromSeconds(4);
    internal static readonly TimeSpan ProbeDataTimeout = TimeSpan.FromSeconds(10);
    /// <summary>How long a probe waits for an activation already waiting for its reply (at most four seconds).</summary>
    internal static readonly TimeSpan ProbeChannelWait = TimeSpan.FromSeconds(6);
    internal const int MaximumEnergyHistoryLength = 2048;
    private sealed record Request(string Device, string Sequence, TaskCompletionSource<int> Reply,
        TaskCompletionSource<string>? Data = null);
    private readonly SemaphoreSlim exclusive = new(1, 1);
    private readonly object sequenceSync = new();
    private Request? pending;
    private long lastSequence = handshakeSequence;

    /// <summary>True while a request waits for its reply.</summary>
    public bool Busy => exclusive.CurrentCount == 0;

    /// <summary>
    /// Sends <c>uiActive</c> and returns the acknowledgement code. The channel is held until the reply or for
    /// <see cref="ActivationReplyTimeout"/>. A channel held by a probe throws <see cref="TimeoutException"/>, which the
    /// collector treats like a lost acknowledgement (a short per-meter back-off).
    /// </summary>
    public async Task<Task<int>> SendAsync(string device, CancellationToken ct)
    {
        if (!exclusive.Wait(0, CancellationToken.None)) throw new TimeoutException("The eWeLink command channel is busy.");
        var request = new Request(device, NextSequence(), new(TaskCreationOptions.RunContinuationsAsynchronously));
        Volatile.Write(ref pending, request);
        try { await send(EwelinkSocketProtocol.ActivateElectricalReporting(key, device, request.Sequence), ct); }
        catch
        {
            Finish(request);
            throw;
        }
        _ = ReleaseAfterReplyAsync(request);
        return request.Reply.Task;
    }

    /// <summary>
    /// Sends <c>{"hundredDaysKwh":"get"}</c> to one device and waits for the acknowledgement (4 s) and the data (10 s in
    /// all). The data may come in the acknowledgement's <c>config</c> or in a later message for the same device. No retry.
    /// </summary>
    public async Task<EwelinkEnergyHistoryReply> RequestEnergyHistoryAsync(string device, CancellationToken ct)
    {
        if (!await exclusive.WaitAsync(ProbeChannelWait, ct)) return new("busy");
        var request = new Request(device, NextSequence(), new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously));
        Volatile.Write(ref pending, request);
        try
        {
            var started = clock.GetTimestamp();
            await send(EwelinkSocketProtocol.RequestEnergyHistory(key, device, request.Sequence), ct);
            int code;
            try { code = await request.Reply.Task.WaitAsync(ProbeAcknowledgementTimeout, clock, ct); }
            catch (TimeoutException)
            {
                return request.Data!.Task.IsCompletedSuccessfully ? new("ok", null, request.Data.Task.Result) : new("timeout");
            }
            if (code == 504) return new("deviceUnavailable", code);
            if (code != 0) return new("rejected", code);
            var remaining = ProbeDataTimeout - clock.GetElapsedTime(started);
            try
            {
                var data = await request.Data!.Task.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, clock, ct);
                return new("ok", 0, data);
            }
            catch (TimeoutException) { return new("noData", 0); }
        }
        finally { Finish(request); }
    }

    public bool Receive(JsonElement data)
    {
        var request = Volatile.Read(ref pending);
        if (request is null) return false;
        if (IsReply(data, request) is { } code)
        {
            if (request.Data is not null && EnergyHistory(EwelinkMapping.Node(data, "config")) is { } inReply)
                request.Data.TrySetResult(inReply);
            request.Reply.TrySetResult(code);
            return true;
        }
        if (request.Data is null || EwelinkMapping.Id(data, "deviceid") != request.Device ||
            (EwelinkMapping.Node(data, "apikey").ValueKind != JsonValueKind.Undefined && EwelinkMapping.Text(data, "apikey", 256) != key))
            return false;
        var parameters = EwelinkMapping.Node(data, "params");
        if ((EnergyHistory(parameters) ?? EnergyHistory(EwelinkMapping.Node(data, "config"))) is not { } separate) return false;
        request.Data.TrySetResult(separate);
        // A device update still goes on to normal processing, which ignores this field; a bare data message ends here.
        return parameters.ValueKind == JsonValueKind.Undefined;
    }

    private int? IsReply(JsonElement data, Request request) =>
        EwelinkMapping.Text(data, "sequence", 32) != request.Sequence ||
        EwelinkMapping.Node(data, "params").ValueKind != JsonValueKind.Undefined ||
        EwelinkMapping.Text(data, "userAgent", 16) == "device" ||
        EwelinkMapping.Integer(data, "error") is not { } code ||
        (EwelinkMapping.Node(data, "deviceid").ValueKind != JsonValueKind.Undefined &&
            EwelinkMapping.Id(data, "deviceid") != request.Device) ||
        (EwelinkMapping.Node(data, "apikey").ValueKind != JsonValueKind.Undefined &&
            EwelinkMapping.Text(data, "apikey", 256) != key)
            ? null : code;

    private static string? EnergyHistory(JsonElement node) =>
        EwelinkMapping.Text(node, "hundredDaysKwhData", MaximumEnergyHistoryLength);

    private string NextSequence()
    {
        lock (sequenceSync)
        {
            lastSequence = Math.Max(lastSequence + 1, clock.GetUtcNow().ToUnixTimeMilliseconds());
            return lastSequence.ToString(CultureInfo.InvariantCulture);
        }
    }

    private async Task ReleaseAfterReplyAsync(Request request)
    {
        try { await request.Reply.Task.WaitAsync(ActivationReplyTimeout, clock); }
        catch (TimeoutException) { }
        finally { Finish(request); }
    }

    private void Finish(Request request)
    {
        if (Interlocked.CompareExchange(ref pending, null, request) == request) exclusive.Release();
    }
}

/// <summary>
/// The currently authenticated account socket and its command channel, so a browser request can reach it, plus the
/// manual probe limit (one <c>hundredDaysKwh</c> request per device per ten minutes, in memory).
/// </summary>
internal sealed class EwelinkSocketLink(TimeProvider clock)
{
    internal static readonly TimeSpan ProbeInterval = TimeSpan.FromMinutes(10);
    private readonly object sync = new();
    private readonly Dictionary<string, DateTimeOffset> probes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Data, DateTimeOffset At)> results = new(StringComparer.Ordinal);
    private (EwelinkSocketIdentity Identity, EwelinkActivationChannel Channel)? current;

    public (EwelinkSocketIdentity Identity, EwelinkActivationChannel Channel)? Current { get { lock (sync) return current; } }

    public void Attach(EwelinkSocketIdentity identity, EwelinkActivationChannel channel) { lock (sync) current = (identity, channel); }

    public void Detach(EwelinkActivationChannel channel)
    {
        lock (sync) if (current?.Channel == channel) current = null;
    }

    /// <summary>When the device may be probed again, or null when it may be probed now.</summary>
    public DateTimeOffset? ProbeBlockedUntil(string device)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            return probes.TryGetValue(device, out var last) && last + ProbeInterval > now ? last + ProbeInterval : null;
        }
    }

    public void ProbeSent(string device)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            foreach (var old in probes.Where(item => item.Value + ProbeInterval <= now).Select(item => item.Key).ToArray())
                probes.Remove(old);
            probes[device] = now;
        }
    }

    /// <summary>Keeps the data of a successful probe so the daily archive can reuse it on the same local day.</summary>
    public void ProbeSucceeded(string device, string data, DateTimeOffset at) { lock (sync) results[device] = (data, at); }

    public (string Data, DateTimeOffset At)? LastProbe(string device)
    {
        lock (sync) return results.TryGetValue(device, out var result) ? result : null;
    }
}
