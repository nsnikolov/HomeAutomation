using Dapper;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>Migrations 022 (per-device confirmation and icon) and 023 (one-time Countryside House defaults) on a disposable schema.</summary>
public sealed class DeviceSettingsMySqlTests
{
    private const string Variable = "HOMEAUTOMATION_DEVICE_SETTINGS_TEST_MYSQL";
    private const string Defaults = "HomeAutomation.Infrastructure.023_countryside_device_defaults.sql";

    [DeviceSettingsMySqlFact]
    public async Task ConfirmationDefaultsToRequiredAndTheBoilerDefaultIsAppliedOnceByItsStableKey()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)!);
        Assert.Equal("homeautomation_device_settings_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var log = new ListLogger();
        var migrations = new Migrations(database, log);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;

        // A fresh schema: 023 finds none of its devices, warns for each and still records itself.
        await migrations.ApplyAsync(ct);
        Assert.Equal(Migrations.DeviceDefaults.Length, log.Warnings.Count);
        Assert.Contains(log.Warnings, message => message.Contains("Boiler", StringComparison.Ordinal));
        await using var db = await database.OpenAsync(ct);
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM schema_migrations WHERE name=@Defaults", new { Defaults }));

        // The devices as telemetry registers them, plus a same-named impostor and the boiler's key in another property.
        var countryside = await db.ExecuteScalarAsync<long>("SELECT id FROM properties WHERE name='Countryside House'");
        var other = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES('other-fixture','Lake House','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """);
        foreach (var (label, key) in Migrations.DeviceDefaults)
            await db.ExecuteAsync("""
                INSERT INTO devices(property_id,inventory_key,name,kind,manufacturer,model) VALUES(@countryside,@key,@label,'SmartSwitch','','PSF-X67')
                """, new { countryside, key, label });
        await db.ExecuteAsync("""
            INSERT INTO devices(property_id,inventory_key,name,kind,manufacturer,model)
            VALUES(@countryside,'ewelink:FFFF','Boiler','SmartSwitch','','PSF-X67'),
                  (@other,@boiler,'Boiler','SmartSwitch','','PSF-X67')
            """, new { countryside, other, boiler = Key("Boiler") });
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM devices WHERE require_confirmation=FALSE"));
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM devices WHERE icon IS NOT NULL"));

        // Running 023 against these devices (its ledger entry removed, as on a database that had them at deployment).
        await db.ExecuteAsync("DELETE FROM schema_migrations WHERE name=@Defaults", new { Defaults });
        log.Warnings.Clear();
        await migrations.ApplyAsync(ct);
        Assert.Empty(log.Warnings);
        Assert.False(await Required(countryside, Key("Boiler")));
        foreach (var (label, key) in Migrations.DeviceDefaults.Where(device => device.Label != "Boiler"))
            Assert.True(await Required(countryside, key), label);
        Assert.True(await Required(countryside, "ewelink:FFFF"));
        Assert.True(await Required(other, Key("Boiler")));
        Assert.Equal(["boiler", "cooker", "heatPump", "inverterIn", "inverterOut", "pipeHeater"],
            (await db.QueryAsync<string>("SELECT icon FROM devices WHERE property_id=@countryside AND icon IS NOT NULL ORDER BY icon",
                new { countryside })).ToArray());

        // A second run changes nothing, even after the Owner turned the boiler's confirmation back on.
        await db.ExecuteAsync("UPDATE devices SET require_confirmation=TRUE, icon='relay' WHERE inventory_key=@boiler AND property_id=@countryside",
            new { countryside, boiler = Key("Boiler") });
        await migrations.ApplyAsync(ct);
        Assert.True(await Required(countryside, Key("Boiler")));
        Assert.Equal("relay", await db.ExecuteScalarAsync<string>(
            "SELECT icon FROM devices WHERE inventory_key=@boiler AND property_id=@countryside", new { countryside, boiler = Key("Boiler") }));

        // The audit accepts the new action, and existing rows keep the other actions.
        await db.ExecuteAsync("""
            INSERT INTO management_audit(property_id,occurred_at_utc,actor,action,detail)
            VALUES(@countryside,UTC_TIMESTAMP(6),'fixture','deviceConfirmationChanged','Confirmation not required')
            """, new { countryside });

        Task<bool> Required(long property, string key) => db.ExecuteScalarAsync<bool>(
            "SELECT require_confirmation FROM devices WHERE property_id=@property AND inventory_key=@key", new { property, key });
    }

    private static string Key(string label) => Migrations.DeviceDefaults.Single(device => device.Label == label).InventoryKey;

    private sealed class ListLogger : ILogger<Migrations>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    private sealed class DeviceSettingsMySqlFact : FactAttribute
    {
        public DeviceSettingsMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for an empty disposable homeautomation_device_settings_test schema.";
        }
    }
}
