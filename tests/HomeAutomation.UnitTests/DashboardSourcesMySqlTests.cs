using System.Text.Json;
using Dapper;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.MySql;
using HomeAutomation.Infrastructure.Tuya;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>
/// Regression for the 2026-11-30 dashboard 500: reading eWeLink sources threw because the dashboard materialized the eWeLink
/// store's EwelinkRow, whose constructor gained columns. The dashboard now uses its own row type and skips an unreadable device.
/// </summary>
public sealed class DashboardSourcesMySqlTests
{
    private const string Variable = "HOMEAUTOMATION_DASHBOARD_SOURCES_TEST_MYSQL";

    [DashboardSourcesMySqlFact]
    public async Task EwelinkDevicesLoadAndOneUnreadableSnapshotIsSkippedInsteadOfFailingTheDashboard()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)!);
        Assert.Equal("homeautomation_dashboard_sources_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        await new Migrations(database).ApplyAsync(default);
        await using var db = await database.OpenAsync(default);
        var property = await db.ExecuteScalarAsync<long>("SELECT id FROM properties WHERE name='Countryside House'");
        var now = DateTimeOffset.UtcNow;
        var good = new EwelinkDevice("relay-good", "Boiler", "PSF-X67", "", false, Connectivity.Online, now, true, true, now,
            new Dictionary<Metric, EwelinkMeasurement> { [Metric.ActivePower] = new(500, now) }, Uiid: 32);
        await db.ExecuteAsync("""
            INSERT INTO ewelink_account(id,owner_id,status) VALUES(1,'owner','connected');
            INSERT INTO ewelink_devices(public_id,owner_id,external_id,property_id,snapshot,relay_write_enabled)
            VALUES('0000000000000000000000000000good','owner','relay-good',@property,@good,TRUE),
                  ('00000000000000000000000000000bad','owner','relay-bad',@property,'{"Name":5,"Connectivity":"nonsense"}',NULL);
            """, new { property, good = JsonSerializer.Serialize(good) });

        var log = new ListLogger();
        await using var tx = await db.BeginTransactionAsync();
        var sources = await DashboardSources.ReadAsync(tx, property, new TuyaOptions(), false, default, logical: false, log);

        Assert.Contains(sources, source => source.Key == "ewelink:0000000000000000000000000000good:ActivePower" && source.Reading?.Number == 500);
        Assert.Contains(sources, source => source.Key == "ewelink:0000000000000000000000000000good:SwitchOn");
        Assert.DoesNotContain(sources, source => source.DeviceId == "00000000000000000000000000000bad");
        var warning = Assert.Single(log.Warnings);
        Assert.Contains("ewelink device 00000000000000000000000000000bad", warning, StringComparison.Ordinal);

        // The store the endpoint uses returns the same sources rather than failing.
        await tx.CommitAsync();
        await db.ExecuteAsync("""
            INSERT INTO identity_users(id,email,normalized_email,password_hash,security_stamp,concurrency_stamp)
            VALUES('owner','owner@example.test','OWNER@EXAMPLE.TEST','fixture','fixture','fixture');
            INSERT INTO property_memberships(property_id,user_id,role_code) VALUES(@property,'owner','owner');
            """, new { property });
        var store = new MonitoringDashboardStore(database, new Migrations(database), new TuyaOptions());
        var catalog = Assert.IsAssignableFrom<IReadOnlyList<HomeAutomation.Application.DashboardSource>>(await store.CatalogAsync(property, "owner", default));
        Assert.Contains(catalog, source => source.Key.StartsWith("ewelink:0000000000000000000000000000good:", StringComparison.Ordinal));
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    private sealed class DashboardSourcesMySqlFact : FactAttribute
    {
        public DashboardSourcesMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for an empty disposable homeautomation_dashboard_sources_test schema.";
        }
    }
}
