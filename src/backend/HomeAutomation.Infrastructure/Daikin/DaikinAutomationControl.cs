using System.Globalization;
using System.Text.Json;
using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Daikin;

/// <summary>
/// Automatic control of Daikin air conditioners. Facts come from stored ONECTA snapshots (no provider call). Execution goes through
/// <see cref="DaikinService.CommandAsync"/> as the connected account's owner, with the same write flag, budget, freshness, unresolved-command
/// and readback rules as a manual command; the audit row names the rule. Altherma heat pumps are never offered.
/// </summary>
public sealed class DaikinAutomationControl(Database database, DaikinOptions options, DaikinService service) : IAutomationDeviceControl
{
    public string Provider => "daikin";

    public async Task<IReadOnlyList<ProviderTargetFacts>> TargetsAsync(long property, CancellationToken ct)
    {
        if (!options.IsConfigured) return [];
        await using var db = await database.OpenAsync(ct);
        var account = await db.QuerySingleOrDefaultAsync<(string Owner, string Status, bool HasEnvelope)?>(Query(
            "SELECT owner_id, status, token_envelope IS NOT NULL FROM daikin_account WHERE id=1", ct));
        var writes = options.EnableWrites && account is { Status: "connected", HasEnvelope: true };
        var rows = await db.QueryAsync<Row>(Query("""
            SELECT dd.public_id AS PublicId, dd.snapshot AS Snapshot, d.id AS DeviceId,
                   (SELECT MAX(c.requested_utc) FROM daikin_commands c WHERE c.device_key = dd.public_id AND c.automation_rule_id IS NULL) AS LastManual
            FROM daikin_devices dd
            JOIN devices d ON d.property_id = dd.property_id AND d.retired_at_utc IS NULL
                AND d.inventory_key = CONCAT('daikin:', UPPER(SHA2(dd.external_id, 256)))
            WHERE dd.property_id = @property AND dd.snapshot IS NOT NULL
            """, ct, new { property }));
        var facts = new List<ProviderTargetFacts>();
        foreach (var row in rows)
        {
            if (Read(row.Snapshot) is not { Equipment: DaikinEquipment.AirConditioner } device) continue;
            facts.Add(new ProviderTargetFacts(row.DeviceId, row.PublicId, device.Available != false && device.Connectivity == Connectivity.Online,
                writes, Capabilities(device), State(device), Utc(row.LastManual), options.FreshMinutes));
        }
        return facts;
    }

    public async Task<AutomationDispatch> ExecuteAsync(long property, AutomationTarget target, AutomationAction action, long ruleId, CancellationToken ct)
    {
        if (target.PublicId is not { } publicId) return new(AutomationResult.Failed, null, AutomationSkip.DeviceMissing);
        await using (var db = await database.OpenAsync(ct))
        {
            var owner = await db.ExecuteScalarAsync<string?>(Query("SELECT owner_id FROM daikin_account WHERE id=1", ct));
            if (owner is null) return new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, "disconnected");
            try
            {
                var outcome = await service.CommandAsync(owner, property, publicId, Command(action, target.State.Mode), ct, ruleId);
                return outcome.Status switch
                {
                    "alreadyApplied" or DaikinCommandStatus.Confirmed => new(AutomationResult.Confirmed, outcome.Id),
                    DaikinCommandStatus.Awaiting or DaikinCommandStatus.Uncertain => new(AutomationResult.Sent, outcome.Id),
                    _ => new(AutomationResult.Failed, outcome.Id, AutomationSkip.DispatchFailed, outcome.Status),
                };
            }
            catch (DaikinFailure error) { return new(AutomationResult.Failed, null, AutomationSkip.DispatchFailed, error.Status); }
        }
    }

    public async Task<string> CommandStatusAsync(string commandId, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var status = await db.ExecuteScalarAsync<string?>(Query("SELECT status FROM daikin_commands WHERE id=@commandId", ct, new { commandId }));
        return status switch
        {
            DaikinCommandStatus.Confirmed or "alreadyApplied" => "confirmed",
            "failed" or null => "failed",
            _ => "pending",
        };
    }

    /// <summary>fan takes auto or quiet (a fan mode) or a fixed speed; target and fan are scoped to the mode the state was read in.</summary>
    internal static DaikinCommand Command(AutomationAction action, string? mode) => action.Operation switch
    {
        AutomationOperations.Power => new("power", action.Value),
        AutomationOperations.Mode => new("mode", action.Value),
        AutomationOperations.Target => new("temperature", action.Value, mode),
        _ when AutomationRules.ParseNumber(action.Value) is not null => new("fan", action.Value, mode),
        _ => new("fanMode", action.Value, mode),
    };

    internal static IReadOnlyList<AutomationCapability> Capabilities(DaikinDevice device)
    {
        var list = new List<AutomationCapability>();
        if (device.Controls.Power.Length > 0) list.Add(new(AutomationOperations.Power, device.Controls.Power));
        if (device.Controls.Modes.Length > 0) list.Add(new(AutomationOperations.Mode, device.Controls.Modes));
        if (device.Controls.Temperature is { } temperature)
            list.Add(new(AutomationOperations.Target, [], new AutomationRange(temperature.Min, temperature.Max, temperature.Step)));
        var fanModes = (device.Controls.FanModes ?? []).Where(mode => mode is "auto" or "quiet").ToArray();
        if (fanModes.Length > 0 || device.Controls.Fan is not null)
            list.Add(new(AutomationOperations.Fan, fanModes,
                device.Controls.Fan is { } fan ? new AutomationRange(fan.Min, fan.Max, fan.Step) : null));
        return list;
    }

    internal static AutomationDeviceState State(DaikinDevice device) => new(device.Power, device.Mode, device.Target,
        device.FanMode == "fixed" ? (device.FixedFan ?? device.Fan)?.ToString(CultureInfo.InvariantCulture) : device.FanMode,
        device.ProviderReceivedAt ?? device.ObservedAt);

    private static DaikinDevice? Read(string snapshot)
    {
        try { return JsonSerializer.Deserialize<DaikinDevice>(snapshot); }
        catch (JsonException) { return null; }
    }

    private sealed record Row(string PublicId, string Snapshot, long DeviceId, DateTime? LastManual);
}
