using HomeAutomation.Domain;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Ewelink;

public sealed partial class EwelinkService
{
    private bool RelayWritesEnabled(EwelinkRow row) =>
        row.RelayWriteEnabled ?? options.RelayWriteDevices.GetValueOrDefault(row.Id);

    private string RelayControlStatus(EwelinkRow row, EwelinkDevice device)
    {
        if (!device.SupportsRelayWrites)
            return device.Model == "PSF-X67" && device.Uiid is null && !device.Shared ? "awaitingDiscovery" : "unsupported";
        if (!options.EnableWrites) return "globalDisabled";
        return RelayWritesEnabled(row) ? "enabled" : "deviceDisabled";
    }

    public async Task SetRelayWritesAsync(string actor, long property, string id, bool enabled, CancellationToken ct)
    {
        if (!options.EnableWrites || !await permissions.CanReadAsync(actor, property, ct))
            throw new EwelinkFailure("forbidden");
        if (!await gate.WaitAsync(0, ct)) throw new EwelinkFailure("commandPending");
        try
        {
            if ((await store.AccountAsync(ct))?.Owner != actor) throw new EwelinkFailure("forbidden");
            var row = (await store.DevicesAsync(actor, ct)).SingleOrDefault(item => item.Id == id && item.PropertyId == property)
                ?? throw new EwelinkFailure("notFound");
            if (!row.Device.SupportsRelayWrites) throw new EwelinkFailure("unsupportedCommand");
            await store.SetRelayWritesAsync(id, actor, property, enabled, ct);
        }
        finally { gate.Release(); }
    }

    public async Task<EwelinkRelayOutcome> CommandRelayAsync(string actor, long property, string id,
        EwelinkRelayCommand command, CancellationToken ct)
    {
        if (!options.EnableWrites || !await permissions.CanReadAsync(actor, property, ct)) throw new EwelinkFailure("forbidden");
        if (command.On is not { } on) throw new EwelinkFailure("invalidCommand");
        if (!await gate.WaitAsync(0, ct)) throw new EwelinkFailure("commandPending");

        try
        {
            var account = await store.AccountAsync(ct);
            if (account?.Owner != actor) throw new EwelinkFailure("forbidden");
            if (account.Envelope is null || account.Status == "reauthorizationRequired")
                throw new EwelinkFailure("relayUnavailable");
            var now = clock.GetUtcNow();
            if (account.Status is not ("connected" or "partial"))
                throw new EwelinkFailure(account.Status is "rateLimited" or "quotaExceeded" or "accessOrQuotaLimited"
                    ? account.Status : "relayUnavailable", Utc(account.NextSync));

            var row = (await store.DevicesAsync(actor, ct)).SingleOrDefault(item => item.Id == id && item.PropertyId == property)
                ?? throw new EwelinkFailure("notFound");
            if (!RelayWritesEnabled(row)) throw new EwelinkFailure("forbidden");
            var device = row.Device;
            // The device row decides whether a confirmation is needed; writes enablement was checked above and is independent.
            var required = row.ConfirmationRequired;
            CheckRelayCommand(device, on, required, command.IsConfirmed, now, TimeSpan.FromMinutes(options.PollMinutes * 2 + 5));
            var tokens = vault.Open(actor, options.AppId!, account.Envelope);
            if (tokens.AccessExpires <= now.AddSeconds(30))
                throw new EwelinkFailure("relayUnavailable");

            var audit = await relayAudit.BeginAsync(actor, id, property, on, now, ct, required, command.IsConfirmed);
            return await DispatchRelayAsync(actor, property, row, device, tokens, on, audit);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// The account's relay devices in a property with whether writes are enabled now (global flag, per-device enablement and a usable
    /// account). Reads stored snapshots only; never calls eWeLink.
    /// </summary>
    internal async Task<IReadOnlyList<(EwelinkRow Row, bool WritesEnabled)>> AutomationRowsAsync(long property, CancellationToken ct)
    {
        if (!options.IsConfigured || !await SchemaReadyAsync(ct)) return [];
        var account = await store.AccountAsync(ct);
        if (account?.Owner is not { } owner) return [];
        var usable = options.EnableWrites && account.Envelope is not null && account.Status is "connected" or "partial";
        return (await store.DevicesAsync(owner, ct)).Where(row => row.PropertyId == property && row.Device.SupportsRelayWrites)
            .Select(row => (row, usable && RelayWritesEnabled(row))).ToArray();
    }

    /// <summary>
    /// Automatic ON/OFF from an automation rule. The same pipeline as <see cref="CommandRelayAsync"/>: global and per-device write
    /// enablement, account state, freshness and reachability, readback and the command audit, which names the rule. The manual
    /// confirmation dialog is not asked for: the device's allowAutomation setting, checked by the automation engine, replaces it.
    /// </summary>
    internal async Task<EwelinkRelayOutcome> CommandRelayForAutomationAsync(long property, string id, bool on, long rule, CancellationToken ct)
    {
        if (!options.EnableWrites) throw new EwelinkFailure("forbidden");
        if (!await gate.WaitAsync(0, ct)) throw new EwelinkFailure("commandPending");
        try
        {
            var account = await store.AccountAsync(ct);
            if (account?.Owner is not { } actor || !await permissions.CanReadAsync(actor, property, ct)) throw new EwelinkFailure("forbidden");
            if (account.Envelope is null || account.Status == "reauthorizationRequired") throw new EwelinkFailure("relayUnavailable");
            var now = clock.GetUtcNow();
            if (account.Status is not ("connected" or "partial"))
                throw new EwelinkFailure(account.Status is "rateLimited" or "quotaExceeded" or "accessOrQuotaLimited"
                    ? account.Status : "relayUnavailable", Utc(account.NextSync));
            var row = (await store.DevicesAsync(actor, ct)).SingleOrDefault(item => item.Id == id && item.PropertyId == property)
                ?? throw new EwelinkFailure("notFound");
            if (!RelayWritesEnabled(row)) throw new EwelinkFailure("forbidden");
            var device = row.Device;
            CheckRelayCommand(device, on, required: false, confirmed: false, now, TimeSpan.FromMinutes(options.PollMinutes * 2 + 5));
            var tokens = vault.Open(actor, options.AppId!, account.Envelope);
            if (tokens.AccessExpires <= now.AddSeconds(30)) throw new EwelinkFailure("relayUnavailable");
            var audit = await relayAudit.BeginAsync(actor, id, property, on, now, ct, row.ConfirmationRequired, confirmed: false, automationRule: rule);
            return await DispatchRelayAsync(actor, property, row, device, tokens, on, audit);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Rejects a relay command before dispatch. <paramref name="required"/> is the device setting; a request for such a device must
    /// carry an explicit <paramref name="confirmed"/>, otherwise it fails with <c>relayConfirmationRequired</c>.
    /// </summary>
    internal static void CheckRelayCommand(EwelinkDevice device, bool on, bool required, bool confirmed, DateTimeOffset now,
        TimeSpan freshness)
    {
        if (!device.SupportsRelayWrites) throw new EwelinkFailure("unsupportedCommand");
        if (required && !confirmed) throw new EwelinkFailure("relayConfirmationRequired");
        if (device.Connectivity != Connectivity.Online || device.Relay is null || device.RelayAt < device.SeenAt ||
            Telemetry.Quality(device.SeenAt, now, freshness) != ReadingQuality.Fresh ||
            Telemetry.Quality(device.RelayAt, now, freshness) != ReadingQuality.Fresh ||
            device.SocketRelayAt > device.RelayAt && device.SocketRelay != device.Relay)
            throw new EwelinkFailure("relayUnavailable");
        if (device.Relay == on) throw new EwelinkFailure("relayAlreadyInState");
    }

    private async Task<EwelinkRelayOutcome> DispatchRelayAsync(string actor, long property, EwelinkRow row, EwelinkDevice device,
        EwelinkTokens tokens, bool on, string audit)
    {
        var status = "unverified";
        var accepted = false;
        try
        {
            using var dispatch = new CancellationTokenSource(TimeSpan.FromSeconds(12), clock);
            await client.WriteRelayAsync(tokens, row.ExternalId, on, dispatch.Token);
            accepted = true;
            using var verification = new CancellationTokenSource(TimeSpan.FromSeconds(12), clock);
            if (await client.ReadRelayAsync(tokens, row.ExternalId, verification.Token) is { } actual)
            {
                var observed = device with { Relay = actual, RelayAt = clock.GetUtcNow() };
                await IngestAsync(property, row.RoomId, observed, includeRelay: true, CancellationToken.None);
                await store.SaveAsync(actor, observed, CancellationToken.None);
                if (actual == on) status = "confirmed";
            }
        }
        catch (EwelinkFailure error)
        {
            if (!accepted && error.Status is not ("unavailable" or "invalidResponse") &&
                error.HttpStatus is not (408 or (>= 300 and < 400)) && error.ProviderCode != 408)
                status = "failed";
            if (error.RetryAt is not null || error.Status is "reauthorizationRequired" or "unavailable")
                await ReportFailureAsync(actor, error, CancellationToken.None);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            await ReportFailureAsync(actor, new EwelinkFailure("unavailable"), CancellationToken.None);
        }
        finally
        {
            await relayAudit.FinishAsync(audit, status, status == "unverified" ? null : clock.GetUtcNow(), CancellationToken.None);
        }
        return new(audit, status, status == "unverified");
    }
}
