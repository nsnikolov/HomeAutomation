using System.Text.Json;
using Dapper;
using HomeAutomation.Infrastructure.MySql;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Ewelink;

internal sealed record EwelinkAccount(string Owner, byte[]? Envelope, string Status, DateTime? LastSuccess, DateTime? NextSync,
    DateTime? LastAttempt);
/// <param name="DeviceId">The provider-neutral device row in the assigned property, when telemetry has registered it.</param>
/// <param name="RequireConfirmation">That row's confirmation setting; null (no row yet) is treated as required.</param>
/// <param name="Icon">That row's presentation kind, or null to derive it from the model.</param>
internal sealed record EwelinkRow(string Id, string ExternalId, long? PropertyId, long? RoomId, string Snapshot,
    bool? RelayWriteEnabled = null, long? DeviceId = null, bool? RequireConfirmation = null, string? Icon = null)
{
    public EwelinkDevice Device => JsonSerializer.Deserialize<EwelinkDevice>(Snapshot)!;
    public bool ConfirmationRequired => RequireConfirmation ?? true;
}

internal interface IEwelinkStore
{
    Task<bool> SchemaReadyAsync(CancellationToken ct);
    Task<bool> ReceiveTimeSchemaReadyAsync(CancellationToken ct);
    Task<EwelinkAccount?> AccountAsync(CancellationToken ct);
    Task SaveTokensAsync(string owner, byte[]? envelope, CancellationToken ct);
    Task ReportAsync(string owner, string status, DateTimeOffset? success, DateTimeOffset next, CancellationToken ct,
        DateTimeOffset? attempt = null);
    Task ReserveRequestAsync(string region, DateTimeOffset now, CancellationToken ct, bool electrical = false);
    Task<IReadOnlyList<EwelinkRow>> DevicesAsync(string owner, CancellationToken ct);
    Task SaveAsync(string owner, EwelinkDevice device, CancellationToken ct);
    Task AssignAsync(EwelinkRow row, string owner, long property, long? room, CancellationToken ct);
    Task SetRelayWritesAsync(string id, string owner, long property, bool enabled, CancellationToken ct);
}

internal sealed class EwelinkStore(Database database, Migrations migrations) : IEwelinkStore
{
    public Task<bool> SchemaReadyAsync(CancellationToken ct) => migrations.VerifyAsync(ct, includeEwelink: true);
    public Task<bool> ReceiveTimeSchemaReadyAsync(CancellationToken ct) => migrations.VerifyEwelinkReceiveTimeAsync(ct);

    public async Task<EwelinkAccount?> AccountAsync(CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<EwelinkAccount>(Query("""
            SELECT owner_id AS Owner,token_envelope AS Envelope,status AS Status,last_success_utc AS LastSuccess,next_sync_utc AS NextSync,
                   last_attempt_utc AS LastAttempt
            FROM ewelink_account WHERE id=1
            """, ct));
    }

    public async Task SaveTokensAsync(string owner, byte[]? envelope, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var status = envelope is null ? "disconnected" : "connected";
        await db.ExecuteAsync(Query("""
            INSERT INTO ewelink_account(id,owner_id,token_envelope,status) VALUES(1,@owner,@envelope,@status) AS incoming
            ON DUPLICATE KEY UPDATE
                token_envelope=IF(ewelink_account.owner_id=@owner,incoming.token_envelope,ewelink_account.token_envelope),
                status=IF(ewelink_account.owner_id=@owner,incoming.status,ewelink_account.status)
            """, ct, new { owner, envelope, status }));
    }

    public async Task ReportAsync(string owner, string status, DateTimeOffset? success, DateTimeOffset next, CancellationToken ct,
        DateTimeOffset? attempt = null)
    {
        await using var db = await database.OpenAsync(ct);
        await db.ExecuteAsync(Query("""
            UPDATE ewelink_account SET status=@status,last_success_utc=COALESCE(@success,last_success_utc),next_sync_utc=@next,
                last_attempt_utc=COALESCE(@attempt,last_attempt_utc)
            WHERE id=1 AND owner_id=@owner
            """, ct, new { owner, status, success = success?.UtcDateTime, next = next.UtcDateTime, attempt = attempt?.UtcDateTime }));
    }

    public async Task ReserveRequestAsync(string region, DateTimeOffset now, CancellationToken ct, bool electrical = false)
    {
        await using var db = await database.OpenAsync(ct);
        const string lockName = "homeautomation:ewelink:requests";
        var args = new { LockName = lockName, Region = region, Day = now.UtcDateTime.Date, Cutoff = now.UtcDateTime.Date.AddDays(-31) };
        if (await db.ExecuteScalarAsync<int?>(Query("SELECT GET_LOCK(@LockName, 3)", ct, args)) != 1)
            throw new EwelinkFailure("syncDeferred", now.AddMinutes(1));

        try
        {
            var count = await db.ExecuteScalarAsync<long>(Query("""
                SELECT COALESCE(SUM(requests),0) FROM ewelink_request_days WHERE region=@Region AND day_utc>=@Cutoff
                """, ct, args));
            // Leave the final 5,000 calls in the shared budget available for HTTP reconciliation and other existing operations.
            if (count >= (electrical ? EwelinkCollectionBudget.ElectricalCeiling : EwelinkCollectionBudget.MonthlyQuota))
            {
                var oldest = await db.ExecuteScalarAsync<DateTime>(Query("""
                    SELECT MIN(day_utc) FROM ewelink_request_days WHERE region=@Region AND day_utc>=@Cutoff
                    """, ct, args));
                throw new EwelinkFailure("quotaExceeded", new DateTimeOffset(oldest, TimeSpan.Zero).AddDays(32));
            }
            // Electrical activations also stop for the rest of the UTC day once that day's bucket reaches an even share
            // of the electrical ceiling, so viewers or a large meter count cannot spend the rolling budget in a few days.
            if (electrical && await db.ExecuteScalarAsync<long>(Query("""
                    SELECT COALESCE(SUM(requests),0) FROM ewelink_request_days WHERE region=@Region AND day_utc=@Day
                    """, ct, args)) >= EwelinkCollectionBudget.DailyElectricalShare)
                throw new EwelinkFailure("quotaExceeded", new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero));
            await db.ExecuteAsync(Query("""
                INSERT INTO ewelink_request_days(region,day_utc,requests) VALUES(@Region,@Day,1)
                ON DUPLICATE KEY UPDATE requests=ewelink_request_days.requests+1
                """, ct, args));
        }
        finally
        {
            await db.ExecuteScalarAsync<int?>(Query("SELECT RELEASE_LOCK(@LockName)", CancellationToken.None, args));
        }
    }

    public async Task<IReadOnlyList<EwelinkRow>> DevicesAsync(string owner, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        // The device row's inventory key is "ewelink:" + upper-case SHA-256 hex of the eWeLink id (TelemetryWriter).
        return (await db.QueryAsync<EwelinkRow>(Query("""
            SELECT e.public_id AS Id,e.external_id AS ExternalId,e.property_id AS PropertyId,e.room_id AS RoomId,e.snapshot AS Snapshot,
                   e.relay_write_enabled AS RelayWriteEnabled,d.id AS DeviceId,d.require_confirmation AS RequireConfirmation,d.icon AS Icon
            FROM ewelink_devices e
            LEFT JOIN devices d ON d.property_id=e.property_id AND d.retired_at_utc IS NULL
                AND d.inventory_key=CONCAT('ewelink:',UPPER(SHA2(e.external_id,256)))
            WHERE e.owner_id=@owner ORDER BY e.public_id
            """, ct, new { owner }))).AsList();
    }

    public async Task SetRelayWritesAsync(string id, string owner, long property, bool enabled, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (await db.ExecuteAsync(Query("""
            UPDATE ewelink_devices SET relay_write_enabled=@enabled
            WHERE public_id=@id AND owner_id=@owner AND property_id=@property
            """, ct, new { id, owner, property, enabled })) != 1)
            throw new EwelinkFailure("notFound");
    }

    public async Task SaveAsync(string owner, EwelinkDevice device, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        await db.ExecuteAsync(Query("""
            INSERT INTO ewelink_devices(public_id,owner_id,external_id,snapshot) VALUES(@id,@owner,@external,@snapshot) AS incoming
            ON DUPLICATE KEY UPDATE snapshot=incoming.snapshot
            """, ct, new { id = Guid.NewGuid().ToString("N"), owner, external = device.ExternalId, snapshot = JsonSerializer.Serialize(device) }));
    }

    public async Task AssignAsync(EwelinkRow row, string owner, long property, long? room, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        if (room is not null && await db.ExecuteScalarAsync<int>(Query("""
            SELECT EXISTS(SELECT 1 FROM rooms WHERE id=@room AND property_id=@property)
            """, ct, new { room, property })) != 1)
            throw new EwelinkFailure("invalidRoom");
        await db.ExecuteAsync(Query("""
            UPDATE ewelink_devices SET property_id=@property,room_id=@room
            WHERE public_id=@device AND owner_id=@owner AND (property_id IS NULL OR property_id=@property)
              AND EXISTS(SELECT 1 FROM properties p WHERE p.id=@property AND p.deleted_at_utc IS NULL)
            """, ct, new { device = row.Id, owner, property, room }));
    }
}
