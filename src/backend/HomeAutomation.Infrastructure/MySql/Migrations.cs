using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.MySql;

public sealed class Migrations(Database database, ILogger<Migrations>? logger = null)
{
    private static readonly string[] Scripts = typeof(Migrations).Assembly.GetManifestResourceNames()
        .Where(name => name.EndsWith(".sql", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal).ToArray();

    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        // GET_LOCK names are server-wide: scope the lock to this schema (as the rollup lock is), so migrations of different
        // schemas on one server do not wait for each other. One schema still migrates one runner at a time.
        const string lockName = "homeautomation:schema-migrations";
        const string scopedLock = "CONCAT(@Name, ':', LEFT(SHA2(DATABASE(), 256), 24))";
        var args = new { Name = lockName };
        if (await connection.ExecuteScalarAsync<int?>(Query($"SELECT GET_LOCK({scopedLock}, 30)", cancellationToken, args)) != 1)
            throw new InvalidOperationException("Could not acquire the schema migration lock.");

        try
        {
            await connection.ExecuteAsync(Query(
                """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    name VARCHAR(160) NOT NULL PRIMARY KEY,
                    checksum CHAR(64) NOT NULL,
                    applied_at_utc DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
                ) ENGINE=InnoDB
                """, cancellationToken));

            foreach (var name in Scripts)
            {
                using var stream = typeof(Migrations).Assembly.GetManifestResourceStream(name)!;
                using var reader = new StreamReader(stream);
                var sql = (await reader.ReadToEndAsync(cancellationToken)).ReplaceLineEndings("\n");
                var checksum = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sql)));
                var migration = new { Name = name, Checksum = checksum };
                var saved = await connection.QuerySingleOrDefaultAsync<string>(
                    Query("SELECT checksum FROM schema_migrations WHERE name = @Name", cancellationToken, migration));
                if (saved == checksum) continue;
                if (saved is not null)
                    throw new InvalidOperationException($"Checksum mismatch for migration {name}.");

                try
                {
                    await connection.ExecuteAsync(Query(sql, cancellationToken));
                    await connection.ExecuteAsync(Query(
                        "INSERT INTO schema_migrations (name, checksum) VALUES (@Name, @Checksum)", cancellationToken, migration));
                    if (name.EndsWith(DeviceDefaultsMigration, StringComparison.Ordinal))
                        await ReportDeviceDefaultsAsync(connection, cancellationToken);
                }
                catch (MySqlException error)
                {
                    throw new InvalidOperationException(
                        $"Migration {name} failed with MySQL error {error.ErrorCode} (SQL state {error.SqlState}).", error);
                }
            }
        }
        finally
        {
            await connection.ExecuteScalarAsync<int?>(Query($"SELECT RELEASE_LOCK({scopedLock})", CancellationToken.None, args));
        }
    }

    private const string DeviceControlMigration = ".022_device_control_settings.sql";
    private const string DeviceDefaultsMigration = ".023_countryside_device_defaults.sql";

    /// <summary>The devices migration 023 targets, by their stable inventory key, with the label used in warnings.</summary>
    internal static readonly (string Label, string InventoryKey)[] DeviceDefaults =
    [
        ("Inverter In", "ewelink:72BD6F11611F81297E7CA3F5E507DCC4B4D0259F09BE2E332F19C1A879BD4048"),
        ("Inverter out", "ewelink:9A50B6D1CAB9BB60B660157C4AC746665D68A4F27B2C4E1784018DC302926F5F"),
        ("Boiler", "ewelink:90F0AD47A72CD97011719462C3EF1438B9560B94611BCBDB4222F6876F622941"),
        ("Heatpump", "ewelink:5C42A7E2E514C5BCAE96D7E07E797A639249976849498AECD62292E9672A08A1"),
        ("Cooker", "ewelink:04D2999A54D12F5DCC076496FFC70458B0B1B3AC64C4ED3F951C1DF1277D8291"),
        ("THR pipe heater", "ewelink:32A2D9E645DC577C2B319EDD335363644F04BAAD59BFFB8E79CF49AE24F9D2F5"),
    ];

    /// <summary>Warns, without failing, about each Countryside House device the one-time data defaults did not find.</summary>
    internal async Task<IReadOnlyList<string>> ReportDeviceDefaultsAsync(MySqlConnection connection, CancellationToken ct)
    {
        var found = (await connection.QueryAsync<string>(Query("""
            SELECT d.inventory_key FROM devices d JOIN properties p ON p.id = d.property_id
            WHERE p.name = 'Countryside House' AND d.retired_at_utc IS NULL AND d.inventory_key IN @keys
            """, ct, new { keys = DeviceDefaults.Select(device => device.InventoryKey).ToArray() }))).ToHashSet(StringComparer.Ordinal);
        var missing = DeviceDefaults.Where(device => !found.Contains(device.InventoryKey)).Select(device => device.Label).ToArray();
        foreach (var label in missing)
            logger?.LogWarning(5230, "Device defaults: the Countryside House eWeLink device {Device} was not found; its settings keep their defaults.", label);
        return missing;
    }

    private const string EwelinkReceiveTimeMigration = ".010_ewelink_receive_time_provenance.sql";
    private static readonly string[] ConfigurationMigrations = Scripts.Where(name =>
        name.EndsWith(".014_configuration_vault.sql", StringComparison.Ordinal) ||
        name.EndsWith(".015_configuration_identifiers.sql", StringComparison.Ordinal) ||
        name.EndsWith(".016_provider_runtime_configuration.sql", StringComparison.Ordinal)).ToArray();
    private static readonly string[] StagingMigrations = ConfigurationMigrations[..^1];
    private const string TelemetryRollupMigration = ".017_telemetry_rollups.sql";
    private const string LogicalDeviceMigration = ".018_logical_devices.sql";
    private const string LogicalManagementMigration = ".019_logical_device_management.sql";
    private const string AlertsMigration = ".021_alerts_and_notifications.sql";
    private const string HeatPumpEnergyMigration = ".024_heatpump_energy.sql";
    private const string DeviceEnergyMigration = ".025_device_energy_days.sql";
    private const string DashboardTilesMigration = ".026_dashboard_tiles.sql";
    private const string AutomationsMigration = ".027_automations.sql";
    private const string AutomationEpisodesMigration = ".028_automation_episodes.sql";
    private const string AutomationEffectMigration = ".029_automation_effect_check.sql";
    private const string EnergyReportMigration = ".030_energy_report.sql";
    private const string WebPushMigration = ".031_web_push.sql";
    private const string MeasuredEnergyMigration = ".032_device_energy_measured_days.sql";
    private volatile bool webPushReady;

    /// <summary>
    /// Web Push needs migration 031 (subscriptions), the configuration vault (014–016) for its signing key, and 021 and 030 for notifications.
    /// Until then its routes answer 503 and the push channel reports deliveries as unsupported; other readiness checks ignore it.
    /// </summary>
    public async Task<bool> VerifyWebPushAsync(CancellationToken ct)
    {
        if (webPushReady) return true;
        webPushReady = await RecordedAsync([".014_configuration_vault.sql", ".015_configuration_identifiers.sql",
            ".016_provider_runtime_configuration.sql", AlertsMigration, EnergyReportMigration, WebPushMigration], ct);
        return webPushReady;
    }
    private volatile bool automationsReady;
    private volatile bool energyReportReady;
    private volatile bool notificationLinksReady;

    /// <summary>
    /// The energy report needs migration 030 (daily totals, settings, notifications without an incident), 017 for history and 021 for
    /// notifications. Until then its routes answer 503 and its worker waits; other readiness checks ignore it.
    /// </summary>
    public async Task<bool> VerifyEnergyReportAsync(CancellationToken ct)
    {
        if (energyReportReady) return true;
        energyReportReady = await RecordedAsync([TelemetryRollupMigration, AlertsMigration, EnergyReportMigration], ct);
        return energyReportReady;
    }

    /// <summary>Whether notifications carry a category and a link (migration 030); before it every notification is an incident's.</summary>
    public async Task<bool> VerifyNotificationLinksAsync(CancellationToken ct)
    {
        if (notificationLinksReady) return true;
        notificationLinksReady = await RecordedAsync([EnergyReportMigration], ct);
        return notificationLinksReady;
    }

    /// <summary>
    /// Automation rules need migrations 027, 028 (episodes) and 029 (effect checks, windows), and 021 for incident triggers and failure incidents. Until both are recorded the automation
    /// routes answer 503 and the engine waits; other readiness checks ignore them.
    /// </summary>
    public async Task<bool> VerifyAutomationsAsync(CancellationToken ct)
    {
        if (automationsReady) return true;
        automationsReady = await RecordedAsync([AlertsMigration, AutomationsMigration, AutomationEpisodesMigration, AutomationEffectMigration], ct);
        return automationsReady;
    }
    private bool deviceEnergyReady;
    private volatile bool dashboardTilesReady;

    /// <summary>
    /// Dashboard tile variants, sizes and extra sensors need migration 026. Without it saved layouts still read and save as small
    /// single-value tiles; other readiness checks ignore it.
    /// </summary>
    public async Task<bool> VerifyDashboardTilesAsync(CancellationToken ct)
    {
        if (dashboardTilesReady) return true;
        dashboardTilesReady = await RecordedAsync([DashboardTilesMigration], ct);
        return dashboardTilesReady;
    }

    /// <summary>Stored daily device energy is optional until migration 025 is applied. Other readiness checks ignore it.</summary>
    public async Task<bool> VerifyDeviceEnergyAsync(CancellationToken ct)
    {
        if (deviceEnergyReady) return true;
        deviceEnergyReady = await RecordedAsync([DeviceEnergyMigration], ct);
        return deviceEnergyReady;
    }
    private volatile bool measuredEnergyReady;

    /// <summary>
    /// Measured daily device energy (migration 032, with 025): the eWeLink energy-history archive and export import. Optional:
    /// without it the archive waits and daily energy stays the estimate; other readiness checks ignore it.
    /// </summary>
    public async Task<bool> VerifyMeasuredEnergyAsync(CancellationToken ct)
    {
        if (measuredEnergyReady) return true;
        measuredEnergyReady = await RecordedAsync([DeviceEnergyMigration, MeasuredEnergyMigration], ct);
        return measuredEnergyReady;
    }
    private bool heatPumpEnergyReady;

    /// <summary>Stored heat-pump energy buckets are optional until migration 024 is applied. Other readiness checks ignore it.</summary>
    public async Task<bool> VerifyHeatPumpEnergyAsync(CancellationToken ct)
    {
        if (heatPumpEnergyReady) return true;
        heatPumpEnergyReady = await RecordedAsync([HeatPumpEnergyMigration], ct);
        return heatPumpEnergyReady;
    }
    private volatile bool receiveTimeReady;
    private volatile bool telemetryHistoryReady;
    private volatile bool logicalDevicesReady;
    private volatile bool alertsReady;

    /// <summary>Event rules, incidents and notifications need migration 021. Other readiness checks ignore it.</summary>
    public async Task<bool> VerifyAlertsAsync(CancellationToken ct)
    {
        if (alertsReady) return true;
        alertsReady = await RecordedAsync([AlertsMigration], ct);
        return alertsReady;
    }

    /// <summary>Historical rollups are optional until migration 017 is applied. Other readiness checks ignore it.</summary>
    public async Task<bool> VerifyTelemetryHistoryAsync(CancellationToken ct)
    {
        if (telemetryHistoryReady) return true;
        telemetryHistoryReady = await RecordedAsync([TelemetryRollupMigration], ct);
        return telemetryHistoryReady;
    }

    /// <summary>Logical devices need migrations 017, 018 and 019. Other readiness checks ignore them.</summary>
    public async Task<bool> VerifyLogicalDevicesAsync(CancellationToken ct)
    {
        if (logicalDevicesReady) return true;
        logicalDevicesReady = await RecordedAsync([TelemetryRollupMigration, LogicalDeviceMigration, LogicalManagementMigration], ct);
        return logicalDevicesReady;
    }

    private async Task<bool> RecordedAsync(string[] suffixes, CancellationToken ct)
    {
        var names = suffixes.Select(suffix => Scripts.Single(script => script.EndsWith(suffix, StringComparison.Ordinal))).ToArray();
        await using var connection = await database.OpenAsync(ct);
        try
        {
            return await connection.ExecuteScalarAsync<int>(Query(
                "SELECT COUNT(*) FROM schema_migrations WHERE name IN @names", ct, new { names })) == names.Length;
        }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
        {
            return false;
        }
    }

    internal async Task<bool> VerifyEwelinkReceiveTimeAsync(CancellationToken ct)
    {
        if (receiveTimeReady) return true;
        var name = Scripts.Single(script => script.EndsWith(EwelinkReceiveTimeMigration, StringComparison.Ordinal));
        await using var connection = await database.OpenAsync(ct);
        receiveTimeReady = await connection.ExecuteScalarAsync<bool>(Query(
            "SELECT EXISTS(SELECT 1 FROM schema_migrations WHERE name=@name)", ct, new { name }));
        return receiveTimeReady;
    }

    public async Task<bool> VerifyAsync(CancellationToken cancellationToken, bool includeDaikin = false, bool includeEwelink = false,
        bool includeTuya = false, bool includePreferences = false, bool includeDashboard = false)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        try
        {
            var applied = await connection.QueryAsync<string>(Query("SELECT name FROM schema_migrations", cancellationToken));
            var installed = applied.ToHashSet(StringComparer.Ordinal);
            var required = Scripts.Where(name => (includeDaikin || !name.EndsWith(".003_daikin_onecta.sql", StringComparison.Ordinal)) &&
                (includeEwelink || !name.EndsWith(".004_ewelink_cloud.sql", StringComparison.Ordinal)) &&
                (includeEwelink || !name.EndsWith(".007_ewelink_sync_budget.sql", StringComparison.Ordinal)) &&
                (includeEwelink || !name.EndsWith(".008_ewelink_relay_commands.sql", StringComparison.Ordinal)) &&
                (includeEwelink || !name.EndsWith(".009_ewelink_relay_preferences.sql", StringComparison.Ordinal)) &&
                // Device control settings (022) and their one-time defaults (023) are read only by the eWeLink paths today.
                (includeEwelink || !name.EndsWith(DeviceControlMigration, StringComparison.Ordinal)) &&
                (includeEwelink || !name.EndsWith(DeviceDefaultsMigration, StringComparison.Ordinal)) &&
                !name.EndsWith(EwelinkReceiveTimeMigration, StringComparison.Ordinal) &&
                !name.EndsWith(TelemetryRollupMigration, StringComparison.Ordinal) &&
                !name.EndsWith(LogicalDeviceMigration, StringComparison.Ordinal) &&
                !name.EndsWith(LogicalManagementMigration, StringComparison.Ordinal) &&
                !name.EndsWith(AlertsMigration, StringComparison.Ordinal) &&
                !name.EndsWith(HeatPumpEnergyMigration, StringComparison.Ordinal) &&
                !name.EndsWith(DeviceEnergyMigration, StringComparison.Ordinal) &&
                !name.EndsWith(DashboardTilesMigration, StringComparison.Ordinal) &&
                !name.EndsWith(AutomationsMigration, StringComparison.Ordinal) &&
                !name.EndsWith(AutomationEpisodesMigration, StringComparison.Ordinal) &&
                !name.EndsWith(AutomationEffectMigration, StringComparison.Ordinal) &&
                !name.EndsWith(EnergyReportMigration, StringComparison.Ordinal) &&
                !name.EndsWith(WebPushMigration, StringComparison.Ordinal) &&
                !name.EndsWith(MeasuredEnergyMigration, StringComparison.Ordinal) &&
                !ConfigurationMigrations.Contains(name, StringComparer.Ordinal) &&
                (includeTuya || !name.EndsWith(".005_tuya_cloud.sql", StringComparison.Ordinal)) &&
                (includeDashboard || !name.EndsWith(".011_monitoring_dashboard.sql", StringComparison.Ordinal)) &&
                (includeDashboard || !name.EndsWith(".012_dashboard_widget_layout.sql", StringComparison.Ordinal)) &&
                (includeDashboard || !name.EndsWith(".013_dashboard_measurement_colors.sql", StringComparison.Ordinal)) &&
                (includePreferences || !name.EndsWith(".006_device_view_preferences.sql", StringComparison.Ordinal)));
            if (!includeDashboard) return required.All(installed.Contains);
            var missing = required.Where(name => !installed.Contains(name)).ToArray();
            if (missing.Length != 0)
                logger?.LogWarning("Dashboard schema migration records are missing: {MissingMigrations}", string.Join(", ", missing));
            return missing.Length == 0;
        }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
        {
            if (includeDashboard)
                logger?.LogWarning("Dashboard schema migration ledger is missing ({ErrorCode}, SQL state {SqlState}).",
                    error.ErrorCode, error.SqlState);
            return false;
        }
    }

    public async Task<bool> VerifyConfigurationAsync(CancellationToken ct)
        => await VerifyConfigurationAsync(StagingMigrations, ct);

    internal async Task<bool> VerifyProviderConfigurationAsync(CancellationToken ct)
        => await VerifyConfigurationAsync(ConfigurationMigrations, ct);

    private async Task<bool> VerifyConfigurationAsync(string[] names, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        try
        {
            var installed = await connection.ExecuteScalarAsync<int>(Query(
                "SELECT COUNT(*) FROM schema_migrations WHERE name IN @names", ct, new { names }));
            return installed == names.Length;
        }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
        {
            return false;
        }
    }
}
