using System.Globalization;
using System.Text.Json;
using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.Tuya;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

internal static class DashboardSources
{
    /// <summary>Physical sources, plus logical sources when migration 018 is applied.</summary>
    public static async Task<DashboardSource[]> ReadAsync(MySqlTransaction tx, long property, TuyaOptions tuya, bool includeSimulator,
        CancellationToken ct, bool logical = false, ILogger? logger = null, TelemetryHoldPolicy? holds = null, DateTimeOffset? now = null)
    {
        var physical = await ReadPhysicalAsync(tx, property, tuya, includeSimulator, ct, logger, holds, now);
        var sources = physical.Select(item => item.Source);
        if (logical) sources = sources.Concat((await LogicalAsync(tx, property, physical, ct)).Select(item => item.Source));
        return sources.ToArray();
    }

    /// <summary>
    /// Logical sources follow the active assignment of a logical channel. A reading is shown only when the active device
    /// observed it at or after its assignment started, so a retired device's reading never appears as current.
    /// </summary>
    internal static async Task<List<(DashboardSource Source, string? PhysicalKey)>> LogicalAsync(MySqlTransaction tx, long property,
        IReadOnlyList<PhysicalSource> physical, CancellationToken ct)
    {
        using var rows = await tx.Connection!.QueryMultipleAsync(Query("""
            SELECT id AS Id,name AS Name,archived_at_utc AS ArchivedAt FROM logical_devices WHERE property_id=@property ORDER BY id;
            SELECT a.logical_device_id AS LogicalDeviceId,a.channel_key AS ChannelKey,a.device_id AS DeviceId,a.endpoint_id AS EndpointId,
                a.valid_from_utc AS ValidFrom,a.valid_to_utc AS ValidTo,COALESCE(d.display_name,d.name) AS DeviceName
            FROM logical_device_assignments a JOIN devices d ON d.id=a.device_id AND d.property_id=a.property_id
            WHERE a.property_id=@property ORDER BY a.valid_from_utc,a.id;
            """, ct, new { property }, tx));
        var devices = (await rows.ReadAsync<LogicalRow>()).ToList();
        var assignments = (await rows.ReadAsync<LogicalAssignment>()).ToLookup(row => (row.LogicalDeviceId, row.ChannelKey));
        var sources = new List<(DashboardSource Source, string? PhysicalKey)>();
        var prefix = "/properties/" + property.ToString(CultureInfo.InvariantCulture);
        foreach (var device in devices)
        foreach (var channel in assignments.Where(group => group.Key.LogicalDeviceId == device.Id))
        {
            var history = channel.ToList();
            var active = device.ArchivedAt is null ? history.FirstOrDefault(item => item.ValidTo is null) : null;
            var metrics = history.SelectMany(item => Matching(physical, item.DeviceId, item.EndpointId).Select(source => source.Source.Metric))
                .Distinct().Order();
            foreach (var metric in metrics)
            {
                var candidates = active is null ? [] : Matching(physical, active.DeviceId, active.EndpointId)
                    .Where(source => source.Source.Metric == metric).ToList();
                var status = device.ArchivedAt is not null ? "archived" : active is null ? "unassigned"
                    : candidates.Count == 0 ? "unsupported" : candidates.Count > 1 ? "ambiguous" : null;
                var current = status is null ? candidates[0].Source : null;
                var reading = current?.Reading is { } value && value.ObservedAt.UtcDateTime >= DateTime.SpecifyKind(active!.ValidFrom, DateTimeKind.Utc)
                    ? value : null;
                var deviceName = active?.DeviceName;
                sources.Add((new($"logical:{device.Id.ToString(CultureInfo.InvariantCulture)}:{channel.Key.ChannelKey}:{metric}", "logical",
                    device.Id.ToString(CultureInfo.InvariantCulture), device.Name,
                    channel.Key.ChannelKey == LogicalDeviceRules.DefaultChannel ? deviceName : $"{channel.Key.ChannelKey} · {deviceName ?? "unassigned"}",
                    metric, Telemetry.Unit(metric), current?.Route ?? $"{prefix}/devices", reading, status, current?.Provider,
                    current?.Availability, current?.OfflineSince), current?.Key));
            }
        }
        return sources;
    }

    internal static IEnumerable<PhysicalSource> Matching(IEnumerable<PhysicalSource> physical, long device, long? endpoint) =>
        physical.Where(source => source.DeviceId == device && (endpoint is null || source.EndpointId == endpoint));

    /// <summary>Provider sources annotated with the core device and endpoint they report for.</summary>
    /// <param name="includeSimulator">Simulated series are listed only while the opt-in simulator is enabled.</param>
    /// <remarks>
    /// Provider rows use the dashboard's own <see cref="ProviderRow"/>, never a provider store record, so a change to a provider's
    /// storage row cannot break the dashboard. A device whose snapshot cannot be read or projected is logged and skipped: its
    /// tiles show that the source is unavailable while every other tile still loads.
    /// </remarks>
    /// <param name="holds">Freshness per stream, for choosing between ONECTA and the local Daikin adapter.</param>
    internal static async Task<List<PhysicalSource>> ReadPhysicalAsync(MySqlTransaction tx, long property, TuyaOptions tuya, bool includeSimulator,
        CancellationToken ct, ILogger? logger = null, TelemetryHoldPolicy? holds = null, DateTimeOffset? now = null)
    {
        holds ??= TelemetryHoldPolicy.Defaults();
        var at = now ?? DateTimeOffset.UtcNow;
        using var rows = await tx.Connection!.QueryMultipleAsync(Query("""
            SELECT s.id AS Id,s.source_key AS Provider,d.id AS DeviceId,COALESCE(d.display_name,d.name) AS DeviceName,e.name AS Channel,
                s.metric AS Metric,l.observed_at_utc AS ObservedAt,l.numeric_value AS Number,
                l.boolean_value AS Flag,l.status_value AS Code,e.id AS EndpointId
            FROM telemetry_series s
            JOIN device_endpoints e ON e.id=s.endpoint_id AND e.property_id=s.property_id
            JOIN devices d ON d.id=e.device_id AND d.property_id=e.property_id AND d.retired_at_utc IS NULL
            LEFT JOIN latest_readings l ON l.series_id=s.id
            WHERE s.property_id=@property AND s.source_key IN ('growatt',@simulator)
              AND EXISTS (
                  SELECT 1 FROM provider_bindings b JOIN integration_connections c
                    ON c.id=b.connection_id AND c.property_id=b.property_id
                  WHERE b.device_id=d.id AND b.property_id=@property AND c.provider_code=s.source_key
              );
            SELECT d.public_id AS Id,d.external_id AS ExternalId,d.property_id AS PropertyId,d.room_id AS RoomId,
                d.snapshot AS Snapshot
            FROM daikin_devices d JOIN daikin_account a ON a.id=1 AND a.owner_id=d.owner_id
            WHERE d.property_id=@property AND d.snapshot IS NOT NULL;
            SELECT d.public_id AS Id,d.external_id AS ExternalId,d.property_id AS PropertyId,d.room_id AS RoomId,
                d.snapshot AS Snapshot
            FROM ewelink_devices d JOIN ewelink_account a ON a.id=1 AND a.owner_id=d.owner_id
            WHERE d.property_id=@property;
            SELECT public_id AS Id,external_id AS ExternalId,property_id AS PropertyId,room_id AS RoomId,snapshot AS Snapshot
            FROM tuya_devices WHERE property_id=@property AND project_scope=@scope;
            SELECT d.public_id AS DeviceId,e.endpoint_key AS Point,s.metric AS Metric,l.observed_at_utc AS ObservedAt,l.numeric_value AS Number
            FROM tuya_devices d
            JOIN integration_connections c ON c.property_id=d.property_id AND c.provider_code='tuya'
            JOIN provider_bindings b ON b.property_id=c.property_id AND b.connection_id=c.id AND b.external_id=d.external_id
            JOIN device_endpoints e ON e.device_id=b.device_id AND e.property_id=b.property_id
            JOIN telemetry_series s ON s.endpoint_id=e.id AND s.property_id=e.property_id AND s.source_key='tuya-sensor-report'
            JOIN latest_readings l ON l.series_id=s.id
            WHERE d.property_id=@property AND d.project_scope=@scope AND s.metric IN ('Temperature','Humidity');
            SELECT d.public_id AS DeviceId,s.metric AS Metric,l.observed_at_utc AS ObservedAt,l.numeric_value AS Number,
                l.boolean_value AS Flag,l.status_value AS Code
            FROM daikin_devices d
            JOIN integration_connections c ON c.property_id=d.property_id AND c.provider_code='daikin'
            JOIN provider_bindings b ON b.property_id=c.property_id AND b.connection_id=c.id AND b.external_id=d.external_id
            JOIN devices core ON core.id=b.device_id AND core.property_id=b.property_id AND core.retired_at_utc IS NULL
            JOIN device_endpoints e ON e.device_id=b.device_id AND e.property_id=b.property_id
            JOIN telemetry_series s ON s.endpoint_id=e.id AND s.property_id=e.property_id AND s.source_key='daikin-local'
            JOIN latest_readings l ON l.series_id=s.id
            WHERE d.property_id=@property;
            SELECT c.provider_code AS Provider,b.external_id AS ExternalId,b.device_id AS DeviceId,e.id AS EndpointId,e.endpoint_key AS EndpointKey,
                d.display_name AS DisplayName
            FROM provider_bindings b
            JOIN integration_connections c ON c.id=b.connection_id AND c.property_id=b.property_id
            JOIN provider_endpoint_bindings pe ON pe.binding_id=b.id AND pe.device_id=b.device_id
            JOIN device_endpoints e ON e.id=pe.endpoint_id AND e.device_id=b.device_id
            JOIN devices d ON d.id=b.device_id AND d.property_id=b.property_id AND d.retired_at_utc IS NULL
            WHERE b.property_id=@property;
            SELECT s.device_id AS DeviceId,s.connectivity AS Connectivity,s.observed_at_utc AS Observed,s.last_contact_utc AS LastContact
            FROM device_state s JOIN devices d ON d.id=s.device_id
            WHERE d.property_id=@property AND d.retired_at_utc IS NULL;
            """, ct, new { property, scope = tuya.IsConfigured ? tuya.Scope : null, simulator = includeSimulator ? "simulator" : "growatt" }, tx));

        var canonical = await rows.ReadAsync<SeriesRow>();
        var daikin = await rows.ReadAsync<ProviderRow>();
        var ewelink = await rows.ReadAsync<ProviderRow>();
        var tuyaDevices = await rows.ReadAsync<ProviderRow>();
        var reports = (await rows.ReadAsync<TuyaReport>()).ToLookup(report => (report.DeviceId, report.Point, report.Metric));
        var local = (await rows.ReadAsync<LocalReading>()).ToLookup(reading => reading.DeviceId, StringComparer.Ordinal);
        var bindings = (await rows.ReadAsync<BindingRow>()).ToLookup(row => (row.Provider, row.ExternalId));
        var states = (await rows.ReadAsync<DeviceStateRow>()).ToDictionary(row => row.DeviceId);
        var list = canonical.SelectMany(ProjectSeries)
            .Concat(daikin.SelectMany(row => Guard("daikin", row, () =>
                JsonSerializer.Deserialize<DaikinDevice>(row.Snapshot!) is { Available: not false } device
                    ? Annotate("daikin", row.ExternalId, ProjectDaikin(row.Id, device, property, local[row.Id], holds, at)) : [])))
            .Concat(ewelink.SelectMany(row => Guard("ewelink", row, () =>
                Annotate("ewelink", row.ExternalId, ProjectEwelink(row.Id, JsonSerializer.Deserialize<EwelinkDevice>(row.Snapshot!)!, property)))))
            .Concat(tuyaDevices.SelectMany(row => Guard("tuya", row, () => Annotate("tuya", row.ExternalId,
                ProjectTuya(new TuyaRow(row.Id, row.ExternalId, row.PropertyId, row.RoomId, row.Snapshot!), reports, property)))))
            .OrderBy(source => source.Source.Provider, StringComparer.Ordinal)
            .ThenBy(source => source.Source.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(source => source.Source.Metric)
            .ThenBy(source => source.Source.Key, StringComparer.Ordinal).ToList();
        return WithAvailability(list, states, holds, at);

        // One device's unreadable or unexpected snapshot must never fail the whole dashboard.
        List<PhysicalSource> Guard(string provider, ProviderRow row, Func<IEnumerable<PhysicalSource>> project)
        {
            try { return project().ToList(); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger?.LogWarning(7210, "Dashboard skipped {Provider} device {DeviceId}: its snapshot could not be read ({Error}).",
                    provider, row.Id, error.GetType().Name);
                return [];
            }
        }

        IEnumerable<PhysicalSource> ProjectSeries(SeriesRow row)
        {
            if (!Enum.TryParse<Metric>(row.Metric, out var metric) || !Enum.IsDefined(metric)) yield break;
            var device = row.DeviceId.ToString(CultureInfo.InvariantCulture);
            yield return new(Source(row.Provider, device, row.DeviceName, row.Id.ToString(CultureInfo.InvariantCulture),
                row.Channel, metric, property, Reading(Utc(row.ObservedAt), row.Number, row.Flag, row.Code,
                    row.Provider == "simulator" ? "simulated" : "provider")), row.DeviceId, row.EndpointId);
        }

        // Daikin and eWeLink report one endpoint per device. Tuya reports one endpoint per data point, keyed by its code.
        IEnumerable<PhysicalSource> Annotate(string provider, string externalId, IEnumerable<DashboardSource> sources)
        {
            var bound = bindings[(provider, externalId)].ToList();
            var device = bound.Select(item => (long?)item.DeviceId).Distinct().SingleOrDefault();
            foreach (var source in sources)
            {
                var endpoint = provider == "tuya"
                    ? bound.FirstOrDefault(item => item.EndpointKey == source.Channel)?.EndpointId
                    : bound.Count == 1 ? bound[0].EndpointId : null;
                // A custom device name replaces the provider-reported name; provider identifiers and keys are unchanged.
                var label = bound.Select(item => item.DisplayName).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
                yield return new(label is null ? source : source with { DeviceName = label }, device, endpoint);
            }
        }
    }

    /// <summary>
    /// A Daikin device's values. When the local LAN adapter also reports a metric, the shared rule (<see cref="SourceSelection"/>)
    /// chooses between the ONECTA snapshot and the local reading, so the tile shows the same value as the Daikin page and the alerts.
    /// The source key stays <c>daikin:{id}:{metric}</c>, so existing tiles follow whichever stream is current.
    /// </summary>
    internal static IEnumerable<DashboardSource> ProjectDaikin(string id, DaikinDevice device, long property,
        IEnumerable<LocalReading>? local = null, TelemetryHoldPolicy? holds = null, DateTimeOffset? now = null)
    {
        var (_, batch) = DaikinService.TelemetryFor(device);
        var providerAt = device.InvalidSourceTime ? null : device.SourceAt;
        var at = providerAt ?? (!device.CachedResponse && !device.InvalidSourceTime ? device.ProviderReceivedAt : null);
        var cloud = batch.Devices.Single().Endpoints.Single().Samples
            .Select(sample => new Candidate("daikin", sample.Metric, Reading(at, sample.Number, sample.Flag, sample.Code,
                providerAt is null ? "serverReceived" : "provider")));
        var nearby = (local ?? []).Where(reading => Enum.TryParse<Metric>(reading.Metric, out var metric) && Enum.IsDefined(metric))
            .Select(reading => new Candidate(SourceSelection.DaikinLocal, Enum.Parse<Metric>(reading.Metric),
                Reading(Utc(reading.ObservedAt), reading.Number, reading.Flag, reading.Code, "serverReceived")));
        var policy = holds ?? TelemetryHoldPolicy.Defaults();
        var time = now ?? DateTimeOffset.UtcNow;
        return cloud.Concat(nearby).GroupBy(candidate => candidate.Metric).OrderBy(group => group.Key).Select(group =>
        {
            var chosen = SourceSelection.Pick(group, candidate => candidate.Reading?.ObservedAt, candidate => candidate.Source,
                candidate => policy.Hold(candidate.Source, candidate.Metric), time)!;
            // A cloud metric without a value stays listed (as before); a local-only metric appears only with a value.
            if (chosen.Reading is null) chosen = group.FirstOrDefault(candidate => candidate.Reading is not null) ?? chosen;
            return Source("daikin", id, device.Name, group.Key.ToString(), null, group.Key, property, chosen.Reading);
        });
    }

    private sealed record Candidate(string Source, Metric Metric, DashboardReading? Reading);

    /// <summary>
    /// Marks every source of an Offline device (the same <see cref="DeviceAvailability"/> rule as the property state and alerts) with
    /// its availability and last contact, so a tile can show it muted with a red dot and “Офлайн от …” whatever its reading's age.
    /// </summary>
    internal static List<PhysicalSource> WithAvailability(List<PhysicalSource> sources, IReadOnlyDictionary<long, DeviceStateRow> states,
        TelemetryHoldPolicy holds, DateTimeOffset now)
    {
        var offline = sources.Where(item => item.DeviceId is not null).GroupBy(item => item.DeviceId!.Value).Select(group =>
        {
            if (!states.TryGetValue(group.Key, out var state) || !Enum.TryParse<Connectivity>(state.Connectivity, out var reported))
                return (Device: group.Key, Since: (DateTimeOffset?)null, Offline: false);
            var provider = group.First().Source.Provider;
            var latest = group.Select(item => item.Source.Reading?.ObservedAt).Max();
            var result = DeviceAvailability.Evaluate(reported, Utc(state.Observed), latest, now, holds.AvailabilityWindow(provider),
                DeviceAvailability.CachesValuesWhenOffline(provider));
            return (Device: group.Key, Since: state.LastContact is { } contact ? Utc(contact) : (DateTimeOffset?)null,
                Offline: result.State == Availability.Offline);
        }).Where(item => item.Offline).ToDictionary(item => item.Device, item => item.Since);
        return sources.Select(item => item.DeviceId is { } device && offline.TryGetValue(device, out var since)
            ? item with { Source = item.Source with { Availability = nameof(Availability.Offline), OfflineSince = since } }
            : item).ToList();
    }

    internal sealed record DeviceStateRow(long DeviceId, string Connectivity, DateTime Observed, DateTime? LastContact);

    internal static IEnumerable<DashboardSource> ProjectEwelink(string id, EwelinkDevice device, long property)
    {
        if (device.HasRelay)
        {
            var socket = device.SocketRelayAt is { } at && (device.RelayAt is null || at > device.RelayAt);
            yield return Source("ewelink", id, device.Name, nameof(Metric.SwitchOn), null, Metric.SwitchOn, property,
                Reading(socket ? device.SocketRelayAt : device.RelayAt, flag: socket ? device.SocketRelay : device.Relay,
                    provenance: socket ? "provider" : "serverReceived"));
        }
        foreach (var metric in device.SupportedMetrics())
        {
            var measurement = device.Measurements?.GetValueOrDefault(metric);
            yield return Source("ewelink", id, device.Name, metric.ToString(), null, metric, property,
                Reading(measurement?.ReceivedAt, measurement?.Value,
                    provenance: measurement is { FromSocket: true, ServerReceived: false } ? "provider" : "serverReceived"));
        }
    }

    private static IEnumerable<DashboardSource> ProjectTuya(TuyaRow row, ILookup<(string, string, string), TuyaReport> reports, long property)
    {
        var device = row.Device;
        if (!device.Present) yield break;
        var readings = device.Readings.ToLookup(reading => reading.Code, StringComparer.Ordinal);
        foreach (var point in device.Points)
        {
            var reading = readings[point.Code].FirstOrDefault();
            var report = reports[(row.Id, point.Code, point.Metric.ToString())].MaxBy(item => item.ObservedAt);
            var projection = report is not null && (reading?.At is not { } at || Utc(report.ObservedAt) >= at)
                ? Reading(Utc(report.ObservedAt), report.Number)
                : Reading(reading?.At, reading?.Number, reading?.Flag);
            yield return Source("tuya", row.Id, device.Name, point.Code, point.Code, point.Metric, property, projection);
        }
    }

    private static DashboardSource Source(string provider, string id, string name, string channelKey, string? channel,
        Metric metric, long property, DashboardReading? reading)
    {
        var prefix = "/properties/" + property.ToString(CultureInfo.InvariantCulture);
        var route = provider == "simulator" ? $"{prefix}/devices/{id}" : $"{prefix}/{provider}";
        return new($"{provider}:{id}:{channelKey}", provider, id, name, channel, metric, Telemetry.Unit(metric), route, reading);
    }

    private static DashboardReading? Reading(DateTimeOffset? at, double? number = null, bool? flag = null,
        string? code = null, string provenance = "provider") =>
        at is { } observed && observed != default &&
        (number is { } scalar ? double.IsFinite(scalar) : flag.HasValue || !string.IsNullOrWhiteSpace(code))
            ? new(number, flag, code, observed, provenance) : null;

    private sealed record SeriesRow(long Id, string Provider, long DeviceId, string DeviceName, string Channel, string Metric,
        DateTime? ObservedAt, double? Number, bool? Flag, string? Code, long EndpointId);
    /// <summary>The dashboard's own provider device row (Daikin, eWeLink, Tuya); independent of the provider stores' records.</summary>
    private sealed record ProviderRow(string Id, string ExternalId, long? PropertyId, long? RoomId, string? Snapshot);
    private sealed record TuyaReport(string DeviceId, string Point, string Metric, DateTime ObservedAt, double? Number);
    internal sealed record LocalReading(string DeviceId, string Metric, DateTime ObservedAt, double? Number, bool? Flag, string? Code);
    private sealed record BindingRow(string Provider, string ExternalId, long DeviceId, long EndpointId, string EndpointKey, string? DisplayName);
    private sealed record LogicalRow(long Id, string Name, DateTime? ArchivedAt);
    private sealed record LogicalAssignment(long LogicalDeviceId, string ChannelKey, long DeviceId, long? EndpointId, DateTime ValidFrom,
        DateTime? ValidTo, string DeviceName);
}

/// <summary>A provider source and the core device and endpoint it reports for, when that mapping is known.</summary>
internal sealed record PhysicalSource(DashboardSource Source, long? DeviceId, long? EndpointId);
