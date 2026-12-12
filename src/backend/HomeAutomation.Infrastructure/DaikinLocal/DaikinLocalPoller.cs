using System.Collections.Concurrent;
using HomeAutomation.Domain;
using Microsoft.Extensions.Logging;

namespace HomeAutomation.Infrastructure.DaikinLocal;

public enum DaikinLocalState
{
    /// <summary>Not read yet.</summary>
    Waiting,
    /// <summary>The last read succeeded and its telemetry was stored.</summary>
    Reachable,
    /// <summary>The address did not answer usefully (no VPN, unit off the network, timeout, refused). Not an offline device.</summary>
    Unreachable,
    /// <summary>The address answered with another unit's name; nothing is stored until it matches again.</summary>
    NameMismatch,
    /// <summary>The configured DeviceId is not a current Daikin air conditioner.</summary>
    Unbound,
}

/// <summary>The local source's state for one configured device, shared by the worker and the Daikin page.</summary>
public sealed record DaikinLocalDeviceStatus(long DeviceId, string Host, DaikinLocalState State, DateTimeOffset NextAttemptAt,
    int Failures = 0, DateTimeOffset? LastSuccessAt = null, DaikinLocalReading? Reading = null, string? ExternalId = null,
    string? Problem = null);

/// <summary>In-memory status of every configured local device. Lost on restart, when the first poll rebuilds it.</summary>
public sealed class DaikinLocalStatus
{
    private readonly ConcurrentDictionary<long, DaikinLocalDeviceStatus> devices = new();

    public DaikinLocalDeviceStatus? Get(long deviceId) => devices.GetValueOrDefault(deviceId);
    public DaikinLocalDeviceStatus? ByExternalId(string externalId) =>
        devices.Values.FirstOrDefault(device => string.Equals(device.ExternalId, externalId, StringComparison.Ordinal));
    public IReadOnlyList<DaikinLocalDeviceStatus> All => devices.Values.OrderBy(device => device.DeviceId).ToArray();
    internal void Set(DaikinLocalDeviceStatus status) => devices[status.DeviceId] = status;
}

/// <summary>Where a local reading goes: the existing internal device and its climate endpoint (the one ONECTA writes).</summary>
public sealed record DaikinLocalTarget(long DeviceId, long PropertyId, long EndpointId, string ExternalId, string Name, string? DisplayName);

public interface IDaikinLocalStore
{
    /// <summary>The current, non-retired Daikin air conditioner with this id and its climate endpoint, or null.</summary>
    Task<DaikinLocalTarget?> TargetAsync(long deviceId, CancellationToken ct);

    /// <summary>Stores samples under source <c>daikin-local</c>. Never writes device state, connectivity or inventory.</summary>
    Task SaveAsync(DaikinLocalTarget target, IReadOnlyList<Sample> samples, CancellationToken ct);
}

/// <summary>
/// One pass over the configured devices: each due device gets one sequential read (basic_info, then control and sensor info), so an
/// address never sees parallel requests. A failure backs off that device exponentially up to 5 minutes and never affects the others.
/// State changes (reachable ↔ unreachable, name mismatch) are logged once, not on every request.
/// </summary>
public sealed class DaikinLocalPoller(DaikinLocalOptions options, DaikinLocalClient client, IDaikinLocalStore store, DaikinLocalStatus status,
    TimeProvider clock, ILogger<DaikinLocalPoller> logger)
{
    private TimeSpan Poll => TimeSpan.FromSeconds(options.PollSeconds);

    /// <summary>Polls every due device and returns the time until the next one is due.</summary>
    public async Task<TimeSpan> RunDueAsync(CancellationToken ct)
    {
        var devices = options.Devices;
        foreach (var device in devices)
        {
            var known = status.Get(device.DeviceId);
            // A changed address starts over: the old state, back-off and reading belong to the previous address.
            var current = known is not null && known.Host == device.Host ? known
                : new(device.DeviceId, device.Host!, DaikinLocalState.Waiting, clock.GetUtcNow());
            if (current.NextAttemptAt > clock.GetUtcNow()) continue;
            status.Set(await PollAsync(current, ct));
        }
        var next = status.All.Where(item => devices.Any(device => device.DeviceId == item.DeviceId))
            .Select(item => item.NextAttemptAt).DefaultIfEmpty(clock.GetUtcNow() + Poll).Min() - clock.GetUtcNow();
        return next < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : next;
    }

    internal async Task<DaikinLocalDeviceStatus> PollAsync(DaikinLocalDeviceStatus current, CancellationToken ct)
    {
        DaikinLocalTarget? target;
        try { target = await store.TargetAsync(current.DeviceId, ct); }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(6310, "Local Daikin device {DeviceId} was not read: the database lookup failed ({Error}).", current.DeviceId,
                error.GetType().Name);
            return current with { NextAttemptAt = clock.GetUtcNow() + Poll };
        }
        if (target is null)
        {
            if (current.State != DaikinLocalState.Unbound)
                logger.LogWarning(6311, "DaikinLocal DeviceId {DeviceId} is not a current Daikin air conditioner; its address {Host} is not read.",
                    current.DeviceId, current.Host);
            return current with { State = DaikinLocalState.Unbound, NextAttemptAt = clock.GetUtcNow() + DaikinLocalOptions.MaximumBackoff,
                ExternalId = null, Reading = null, Problem = "unbound" };
        }

        try
        {
            var basic = await client.GetAsync(current.Host, DaikinLocalClient.BasicInfo, ct);
            var name = DaikinLocalParser.Name(basic);
            if (!NameMatches(name, target))
            {
                if (current.State != DaikinLocalState.NameMismatch)
                    logger.LogWarning(6312,
                        "The unit at {Host} reports the name {ReportedName}, not {DeviceName} (device {DeviceId}); its readings are ignored until the names match. Check the router's DHCP reservation.",
                        current.Host, name ?? "(none)", target.Name, target.DeviceId);
                return current with { State = DaikinLocalState.NameMismatch, Failures = 0, NextAttemptAt = clock.GetUtcNow() + Poll,
                    ExternalId = target.ExternalId, Reading = null, Problem = "nameMismatch" };
            }
            var control = await client.GetAsync(current.Host, DaikinLocalClient.ControlInfo, ct);
            var sensor = await client.GetAsync(current.Host, DaikinLocalClient.SensorInfo, ct);
            var reading = DaikinLocalReading.From(control, sensor, clock.GetUtcNow());
            await store.SaveAsync(target, reading.Samples(), ct);
            if (current.State != DaikinLocalState.Reachable)
                logger.LogInformation(6313, "Local Daikin source for device {DeviceId} at {Host} is reachable.", target.DeviceId, current.Host);
            return current with { State = DaikinLocalState.Reachable, Failures = 0, NextAttemptAt = clock.GetUtcNow() + Poll,
                LastSuccessAt = reading.ReceivedAt, Reading = reading, ExternalId = target.ExternalId, Problem = null };
        }
        catch (DaikinLocalFailure failure)
        {
            var failures = Math.Min(current.Failures + 1, 16);
            if (current.State != DaikinLocalState.Unreachable)
                logger.LogInformation(6314,
                    "Local Daikin source for device {DeviceId} at {Host} is unavailable ({Status}); ONECTA remains the source. This is normal without the LAN or VPN.",
                    current.DeviceId, current.Host, failure.Status);
            return current with { State = DaikinLocalState.Unreachable, Failures = failures,
                NextAttemptAt = clock.GetUtcNow() + Backoff(failures), ExternalId = target.ExternalId, Problem = failure.Status };
        }
    }

    /// <summary>Poll interval doubled per consecutive failure, capped at 5 minutes (or the poll interval when that is longer).</summary>
    internal TimeSpan Backoff(int failures)
    {
        var cap = Poll > DaikinLocalOptions.MaximumBackoff ? Poll : DaikinLocalOptions.MaximumBackoff;
        var seconds = options.PollSeconds * Math.Pow(2, Math.Min(failures, 10));
        return TimeSpan.FromSeconds(Math.Min(seconds, cap.TotalSeconds));
    }

    /// <summary>The unit's own name must equal the device's provider name or its custom display name (case and spacing ignored).</summary>
    internal static bool NameMatches(string? reported, DaikinLocalTarget target) =>
        reported is not null && (Same(reported, target.Name) || target.DisplayName is { } display && Same(reported, display));

    private static bool Same(string left, string right) =>
        string.Equals(string.Join(' ', left.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            string.Join(' ', right.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.OrdinalIgnoreCase);
}
