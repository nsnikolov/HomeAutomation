using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Ewelink;

/// <summary>
/// Automatic ON/OFF of eWeLink relays that support writes (PSF-X67). Facts come from stored snapshots; execution goes through the relay
/// pipeline with readback and the command audit, which names the rule. THR320D and other read-only models are never offered.
/// </summary>
public sealed class EwelinkAutomationControl(Database database, EwelinkOptions options, EwelinkService service) : IAutomationDeviceControl
{
    public string Provider => "ewelink";

    public async Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct)
    {
        var rows = await service.AutomationRowsAsync(property, ct);
        if (rows.Count == 0) return [];
        await using var db = await database.OpenAsync(ct);
        var ids = rows.Select(item => item.Row.Id).ToArray();
        var manual = (await db.QueryAsync<(string Device, DateTime At)>(Query("""
            SELECT device_id, MAX(requested_at_utc) FROM ewelink_relay_commands WHERE device_id IN @ids AND automation_rule_id IS NULL GROUP BY device_id
            """, ct, new { ids }))).ToDictionary(item => item.Device, item => item.At, StringComparer.Ordinal);
        var lifetime = options.PollMinutes * 2 + 5;
        return rows.Where(item => item.Row.DeviceId is not null).Select(item =>
        {
            var device = item.Row.Device;
            return new ProviderTargetFacts(item.Row.DeviceId!.Value, item.Row.Id, device.Connectivity == Connectivity.Online, item.WritesEnabled,
                [new AutomationCapability(AutomationOperations.Power, ["on", "off"])],
                new AutomationDeviceState(device.Relay is { } on ? on ? "on" : "off" : null, ObservedAt: device.RelayAt),
                manual.TryGetValue(item.Row.Id, out var at) ? Utc(at) : null, lifetime);
        }).ToArray();
    }

    public async Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct)
    {
        if (target.PublicId is not { } publicId || action.Operation != AutomationOperations.Power)
            return new(AutomationResult.Failed, null, AutomationSkip.UnsupportedOperation);
        try
        {
            var outcome = await service.CommandRelayForAutomationAsync(property, publicId, action.Value == "on", ruleId, ct);
            return outcome.Status switch
            {
                "confirmed" => new(AutomationResult.Confirmed, outcome.Id),
                "failed" => new(AutomationResult.Failed, outcome.Id, AutomationSkip.DispatchFailed, "failed"),
                _ => new(AutomationResult.Sent, outcome.Id),
            };
        }
        catch (EwelinkFailure error) { return new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, error.Status); }
    }

    public async Task<string> CommandStatusAsync(string commandId, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var row = await db.QuerySingleOrDefaultAsync<(string Status, DateTime? Resolved)?>(Query(
            "SELECT status, resolved_at_utc FROM ewelink_relay_commands WHERE id=@commandId", ct, new { commandId }));
        return row is not { } entry ? "failed" : entry.Resolved is null ? "pending" : entry.Status == "confirmed" ? "confirmed" : "failed";
    }
}
