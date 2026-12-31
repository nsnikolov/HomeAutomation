using System.Globalization;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;

namespace HomeAutomation.Api;

internal sealed class EwelinkExportImportArgumentException(string message) : Exception(message);

/// <summary>
/// <c>--import-ewelink-export=&lt;xlsx&gt; --device=&lt;device id&gt; --exported-on=yyyy-MM-dd [--dry-run]</c>: stores the days of an
/// eWeLink app energy export in <c>device_energy_measured_days</c> with source <c>export</c>. Only the relay's own window
/// (exported-on − 99 … exported-on − 1) and only days not already stored; a device value is never replaced. Prompt 0094.
/// </summary>
internal static class EwelinkExportImportCommand
{
    private const string Prefix = "--import-ewelink-export=";
    private const string DevicePrefix = "--device=";
    private const string ExportedPrefix = "--exported-on=";
    private const string DryRun = "--dry-run";

    internal sealed record Options(string Path, long Device, DateOnly ExportedOn, bool DryRun);

    public static bool IsCommand(string arg) => arg.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Its own arguments; <c>--dry-run</c> only counts when the command is given (it is shared with other commands).</summary>
    public static bool IsArgument(string arg) =>
        IsCommand(arg) || arg.StartsWith(DevicePrefix, StringComparison.Ordinal) || arg.StartsWith(ExportedPrefix, StringComparison.Ordinal);

    public static Options? Parse(string[] args)
    {
        var commands = args.Where(IsCommand).ToArray();
        var devices = args.Where(arg => arg.StartsWith(DevicePrefix, StringComparison.Ordinal)).ToArray();
        var exported = args.Where(arg => arg.StartsWith(ExportedPrefix, StringComparison.Ordinal)).ToArray();
        if (commands.Length == 0)
        {
            if (devices.Length > 0 || exported.Length > 0)
                throw new EwelinkExportImportArgumentException($"Use {DevicePrefix} and {ExportedPrefix} only with {Prefix}<file>.");
            return null;
        }
        if (commands.Length != 1 || devices.Length != 1 || exported.Length != 1)
            throw new EwelinkExportImportArgumentException($"Use {Prefix}<file> {DevicePrefix}<device id> {ExportedPrefix}yyyy-MM-dd once each, with an optional {DryRun}.");
        var path = commands[0][Prefix.Length..];
        if (path.Length == 0) throw new EwelinkExportImportArgumentException($"{Prefix} needs the path of the .xlsx export.");
        if (!long.TryParse(devices[0][DevicePrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var device) || device <= 0)
            throw new EwelinkExportImportArgumentException($"{DevicePrefix} needs the positive device id (devices.id).");
        if (!DateOnly.TryParseExact(exported[0][ExportedPrefix.Length..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on))
            throw new EwelinkExportImportArgumentException($"{ExportedPrefix} needs the export date as yyyy-MM-dd.");
        return new(path, device, on, args.Contains(DryRun, StringComparer.Ordinal));
    }

    public static async Task<int> RunAsync(WebApplication app, Options options)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var logger = app.Logger;
        IReadOnlyList<EwelinkMeasuredDay> days;
        try { days = EwelinkExportReader.Read(options.Path); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            logger.LogError("The eWeLink export could not be read: {Error}.", error.Message);
            return 1;
        }
        var archive = new EwelinkEnergyArchive(app.Services.GetRequiredService<Database>(), app.Services.GetRequiredService<Migrations>());
        try
        {
            if (!await archive.ReadyAsync(timeout.Token))
            {
                logger.LogError("Migration 032 (device_energy_measured_days) is not applied. Run --migrate first.");
                return 1;
            }
            var result = await archive.ImportExportAsync(options.Device, days, options.ExportedOn, options.DryRun, TimeProvider.System.GetUtcNow(),
                timeout.Token);
            logger.LogInformation(
                "eWeLink export import ({Mode}) for device {DeviceId} in property {PropertyId}: {InFile} days in the file, {InWindow} in the window {WindowStart}…{WindowEnd}, {Inserted} {Verb} ({InsertedKwh} kWh), {AlreadyStored} already stored and kept.",
                options.DryRun ? "dry run" : "execute", options.Device, result.PropertyId, result.InFile, result.InWindow,
                result.WindowStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), result.WindowEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                result.Inserted, options.DryRun ? "would be inserted" : "inserted", result.InsertedKwh, result.AlreadyStored);
            if (options.DryRun) logger.LogInformation("Dry run complete. Nothing was written. Omit {DryRun} to import.", DryRun);
            return 0;
        }
        catch (InvalidOperationException error)
        {
            logger.LogError("eWeLink export import refused: {Error}", error.Message);
            return 1;
        }
        catch (MySqlException error)
        {
            logger.LogError("eWeLink export import failed with MySQL error {ErrorCode} and SQL state {SqlState}. The transaction was rolled back.",
                error.ErrorCode, error.SqlState);
            return 1;
        }
        catch (OperationCanceledException)
        {
            logger.LogError("eWeLink export import timed out. The transaction was rolled back.");
            return 1;
        }
    }
}
