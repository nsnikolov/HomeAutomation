using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.DaikinLocal;

/// <summary>
/// Writes local readings into the existing telemetry store: the device's own climate endpoint, source <c>daikin-local</c>,
/// <c>timestamp_source = serverReceived</c>. ONECTA keeps its <c>daikin</c> series; device state, connectivity, faults and inventory
/// are never written from here, so an unreachable LAN cannot make a device look offline.
/// </summary>
public sealed class DaikinLocalStore(Database database, TimeProvider clock, IAlertTrigger? alerts = null,
    IMonitoringDashboardNotifier? dashboard = null) : IDaikinLocalStore
{
    public async Task<DaikinLocalTarget?> TargetAsync(long deviceId, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<DaikinLocalTarget>(Query("""
            SELECT d.id AS DeviceId, d.property_id AS PropertyId, e.id AS EndpointId, b.external_id AS ExternalId,
                   d.name AS Name, d.display_name AS DisplayName
            FROM devices d
            JOIN provider_bindings b ON b.device_id = d.id AND b.property_id = d.property_id
            JOIN integration_connections c ON c.id = b.connection_id AND c.property_id = b.property_id AND c.provider_code = 'daikin'
            JOIN provider_endpoint_bindings pe ON pe.binding_id = b.id AND pe.device_id = d.id
            JOIN device_endpoints e ON e.id = pe.endpoint_id AND e.device_id = d.id AND e.endpoint_key = 'climate'
            WHERE d.id = @deviceId AND d.retired_at_utc IS NULL AND d.kind = 'AirConditioner'
            ORDER BY b.id LIMIT 1
            """, ct, new { deviceId }));
    }

    public async Task SaveAsync(DaikinLocalTarget target, IReadOnlyList<Sample> samples, CancellationToken ct)
    {
        if (samples.Count == 0) return;
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var received = clock.GetUtcNow().UtcDateTime;
        foreach (var sample in samples)
        {
            await db.ExecuteAsync(Query("""
                INSERT INTO telemetry_series (property_id, endpoint_id, installation_id, source_key, metric)
                VALUES (@PropertyId, @EndpointId, NULL, @Source, @Metric)
                ON DUPLICATE KEY UPDATE id = LAST_INSERT_ID(id)
                """, ct, new { target.PropertyId, target.EndpointId, Source = SourceSelection.DaikinLocal, Metric = sample.Metric.ToString() }, tx));
            var series = await db.ExecuteScalarAsync<long>(Query("SELECT LAST_INSERT_ID()", ct, transaction: tx));
            var observed = sample.ObservedAt.UtcDateTime;
            var values = new { Series = series, Observed = observed, Received = sample.ServerReceivedTimestamp ? observed : received,
                sample.Number, sample.Flag, sample.Code };
            await db.ExecuteAsync(Query("""
                INSERT INTO telemetry_samples (series_id, observed_at_utc, received_at_utc, numeric_value, boolean_value, status_value, timestamp_source)
                VALUES (@Series, @Observed, @Received, @Number, @Flag, @Code, 'serverReceived')
                ON DUPLICATE KEY UPDATE series_id = telemetry_samples.series_id
                """, ct, values, tx));
            await db.ExecuteAsync(Query("""
                INSERT INTO latest_readings (series_id, observed_at_utc, received_at_utc, numeric_value, boolean_value, status_value)
                VALUES (@Series, @Observed, @Received, @Number, @Flag, @Code) AS incoming
                ON DUPLICATE KEY UPDATE
                    numeric_value = IF(incoming.observed_at_utc > latest_readings.observed_at_utc, incoming.numeric_value, latest_readings.numeric_value),
                    boolean_value = IF(incoming.observed_at_utc > latest_readings.observed_at_utc, incoming.boolean_value, latest_readings.boolean_value),
                    status_value = IF(incoming.observed_at_utc > latest_readings.observed_at_utc, incoming.status_value, latest_readings.status_value),
                    received_at_utc = IF(incoming.observed_at_utc > latest_readings.observed_at_utc, incoming.received_at_utc, latest_readings.received_at_utc),
                    observed_at_utc = GREATEST(incoming.observed_at_utc, latest_readings.observed_at_utc)
                """, ct, values, tx));
        }
        await tx.CommitAsync(ct);
        alerts?.PropertyChanged(target.PropertyId);
        if (dashboard is not null) await dashboard.ChangedAsync(target.PropertyId, ct);
    }
}
