using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Api;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.MySql;
using HomeAutomation.Infrastructure.Tuya;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace HomeAutomation.IntegrationTests;

public sealed class ApiTests : IClassFixture<ApiTests.Host>
{
    private readonly Host host;
    public ApiTests(Host host) => this.host = host;

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public void DaikinWritesDefaultOnlyInDevelopmentAndAcceptAnOverride(string environment, bool defaultWrites)
    {
        var root = host.Services.GetRequiredService<IHostEnvironment>().ContentRootPath;
        var config = new ConfigurationBuilder().SetBasePath(root).AddJsonFile("appsettings.json")
            .AddJsonFile($"appsettings.{environment}.json", optional: true);
        Assert.Equal(defaultWrites, config.Build().GetValue<bool>("Daikin:EnableWrites"));
        config.AddInMemoryCollection(new Dictionary<string, string?> { ["Daikin:EnableWrites"] = (!defaultWrites).ToString() });
        Assert.Equal(!defaultWrites, config.Build().GetValue<bool>("Daikin:EnableWrites"));
    }

    [Fact]
    public async Task PublicLivenessAndAnonymousPropertyRequestsReturnExpectedStatuses()
    {
        using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/properties")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/hubs/monitoring/negotiate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/v1/session/login", new { email = "viewer@example.test", password = "invalid" })).StatusCode);
    }

    [Fact]
    public async Task DashboardRequiresPropertyMembershipEditorPermissionsAndCsrf()
    {
        const string path = "/api/v1/properties/1/dashboard";
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        using var viewer = AuthenticatedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/v1/properties/2/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(path + "/sources")).StatusCode);
        var empty = await viewer.GetFromJsonAsync<DashboardSnapshot>(path);
        Assert.NotNull(empty);
        Assert.False(empty.CanEdit);
        Assert.Empty(empty.Groups);
        var viewerCsrf = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/session/csrf");
        viewer.DefaultRequestHeaders.Add("X-CSRF-TOKEN", viewerCsrf.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync(path, new DashboardUpdate(empty.Revision, []))).StatusCode);

        using var editor = host.CreateClient();
        editor.DefaultRequestHeaders.Add("X-Test-User", "dashboard-editor");
        var editable = await editor.GetFromJsonAsync<DashboardSnapshot>(path);
        Assert.True(editable!.CanEdit);
        var csrf = await editor.GetFromJsonAsync<JsonElement>("/api/v1/session/csrf");
        var token = csrf.GetProperty("token").GetString();
        var dashboard = new DashboardUpdate(editable.Revision, []);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PutAsJsonAsync(path, dashboard)).StatusCode);
        editor.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PutAsJsonAsync(path, dashboard)).StatusCode);

        var value = new DashboardValue(Guid.NewGuid().ToString("D"), "ewelink:fixture:SwitchOn", null);
        var widget = new DashboardWidget(Guid.NewGuid().ToString("D"), "Fixture", "compact", "https://example.test/", [value]);
        var group = new DashboardGroup(Guid.NewGuid().ToString("D"), "Fixture group", false, true, [widget]);
        var invalid = await editor.PutAsJsonAsync(path, dashboard with { Groups = [group] });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("navigation destination", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);

        foreach (var (tile, message) in new (DashboardValue, string)[]
        {
            (value with { Variant = "gauge" }, "value, sum, value with target or status"),
            (value with { Size = "huge" }, "small, wide or large"),
            (value with { Variant = "sum", Parts = [new("ewelink:fixture:SwitchOn", "M")] }, "2 to 8 sensors"),
            (value with { Variant = "sum", Parts = [new("a:b:C", "M"), new("a:b:C", "S")] }, "added once"),
            (value with { Variant = "valueTarget", Parts = [] }, "exactly one target"),
            (value with { Parts = [new("a:b:C", null)] }, "Only sum and value-with-target"),
            (value with { Variant = "sum", Parts = [new("a:b:C", "a label that is far too long"), new("a:b:D", "S")] }, "1 to 24 characters"),
        })
        {
            var tiled = widget with { NavigationSource = null, Values = [tile] };
            var response = await editor.PutAsJsonAsync(path, dashboard with { Groups = [group with { Widgets = [tiled] }] });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(message, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SavedDashboardNotifiesOtherBrowsersAndRefusedSavesDoNot()
    {
        const string path = "/api/v1/properties/1/dashboard";
        var notifier = new RecordingDashboardNotifier();
        using var notifying = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMonitoringDashboardNotifier>();
            services.AddSingleton<IMonitoringDashboardNotifier>(notifier);
        }));
        async Task<HttpClient> Client(string user)
        {
            var client = notifying.CreateClient();
            client.DefaultRequestHeaders.Add("X-Test-User", user);
            var csrf = await client.GetFromJsonAsync<JsonElement>("/api/v1/session/csrf");
            client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
            return client;
        }
        using var viewer = await Client("viewer");
        using var editor = await Client("dashboard-editor");
        var revision = (await editor.GetFromJsonAsync<DashboardSnapshot>(path))!.Revision;

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync(path, new DashboardUpdate(revision, []))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PutAsJsonAsync(path, new DashboardUpdate("invalid", []))).StatusCode);
        Assert.Empty(notifier.Properties);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PutAsJsonAsync(path, new DashboardUpdate(revision, []))).StatusCode);
        Assert.Equal([1L], notifier.Properties);
    }

    private sealed class RecordingDashboardNotifier : IMonitoringDashboardNotifier
    {
        public List<long> Properties { get; } = [];
        public Task ChangedAsync(long property, CancellationToken ct)
        {
            lock (Properties) Properties.Add(property);
            return Task.CompletedTask;
        }
    }

    /// <summary>The account a connection authenticated as, quoted for GRANT and REVOKE.</summary>
    private static async Task<string> MySqlAccountAsync(Database database)
    {
        await using var connection = await database.OpenAsync(default);
        var current = await connection.ExecuteScalarAsync<string>("SELECT CURRENT_USER()");
        var at = current!.LastIndexOf('@');
        return $"'{current[..at]}'@'{current[(at + 1)..]}'";
    }

    [DashboardSaveMySqlFact]
    public async Task DashboardSaveUsesTheScopedRuntimeGrantForBulgarianMultiProviderWidgets()
    {
        const string path = "/api/v1/properties/1/dashboard";
        const string schema = "homeautomation_dashboard_save_test";
        var adminConnection = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HOMEAUTOMATION_DASHBOARD_SAVE_TEST_MYSQL")!);
        var runtimeConnection = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HOMEAUTOMATION_DASHBOARD_SAVE_TEST_RUNTIME")!);
        foreach (var connection in new[] { adminConnection, runtimeConnection })
        {
            Assert.Equal(schema, connection.Database);
            Assert.Contains(connection.Server, new[] { "127.0.0.1", "localhost" });
        }
        Assert.Equal(adminConnection.Port, runtimeConnection.Port);
        Assert.Equal("dashboard_save_runtime", runtimeConnection.UserID);
        var admin = new Database(adminConnection.ConnectionString);
        await new Migrations(admin).ApplyAsync(default);
        await using var db = await admin.OpenAsync(default);
        await db.ExecuteAsync("""
            INSERT INTO identity_users(id,email,normalized_email,password_hash,security_stamp,concurrency_stamp)
            VALUES('dashboard-editor','editor@example.test','EDITOR@EXAMPLE.TEST','fixture','fixture','fixture');
            INSERT INTO property_memberships(property_id,user_id,role_code) VALUES(1,'dashboard-editor','Owner');
            """);
        var at = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        var daikin = new DaikinStore(admin, TimeProvider.System, new DaikinOptions());
        var kitchen = new DaikinDevice("fixture", "kitchen", "Kitchen AC", "dx4", Connectivity.Online, at, at,
            null, null, 22, null, null, null, null, null, DaikinMapping.ReadOnlyControls, null);
        await daikin.ClaimAsync("dashboard-editor", default);
        await daikin.SaveSnapshotAsync("dashboard-editor", kitchen, default);
        var daikinRow = Assert.Single(await daikin.DevicesAsync("dashboard-editor", default));
        Assert.True(await daikin.AssignAsync("dashboard-editor", daikinRow.Id, 1, null, default));

        var tuyaOptions = new TuyaOptions
        {
            DataCenter = "central-europe", AccessId = "fixture-project", AccessSecret = "fixture-secret",
            UserId = "fixture-user", OperatorEmail = "editor@example.test"
        };
        var tuya = new TuyaStore(admin, tuyaOptions);
        await tuya.SaveAsync(new TuyaDevice("fixture-sensor", "Kitchen thermometer", "fixture", "Fixture", Connectivity.Online,
            at, at, at, true, [new("temp", Metric.Temperature, Capability.TemperatureMeasurement, "C", 0, null, null)],
            [new("temp", 21, null, at, true)]), default);
        var tuyaRow = Assert.Single(await tuya.DevicesAsync(default));
        await tuya.AssignAsync(tuyaRow.Id, 1, null, default);

        var runtime = new Database(runtimeConnection.ConnectionString);
        using var testHost = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMonitoringDashboard>();
            services.AddSingleton<IMonitoringDashboard>(sp => new MonitoringDashboardStore(runtime,
                new Migrations(runtime, sp.GetRequiredService<ILogger<Migrations>>()), tuyaOptions));
        }));
        using var client = testHost.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "dashboard-editor");
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/v1/session/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        var ledger = (await db.QueryAsync("""
            SELECT name AS Name, checksum AS Checksum FROM schema_migrations
            WHERE name LIKE '%.012_dashboard_widget_layout.sql' OR name LIKE '%.013_dashboard_measurement_colors.sql'
            """)).Select(row => new { Name = (string)row.Name, Checksum = (string)row.Checksum }).ToArray();
        Assert.Equal(2, ledger.Length);
        await db.ExecuteAsync("DELETE FROM schema_migrations WHERE name IN @names", new { names = ledger.Select(row => row.Name).ToArray() });
        var direct = new MonitoringDashboardStore(runtime, new Migrations(runtime), tuyaOptions);
        Assert.True((await direct.ReadAsync(1, "dashboard-editor", default)).CanEdit);
        var missingHistory = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, missingHistory.StatusCode);
        var missingProblem = await missingHistory.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("The dashboard migration history is incomplete.", missingProblem.GetProperty("title").GetString());
        await db.ExecuteAsync("INSERT INTO schema_migrations(name, checksum) VALUES(@Name, @Checksum)", ledger);
        var snapshot = await client.GetFromJsonAsync<DashboardSnapshot>(path);
        Assert.NotNull(snapshot);
        Assert.True(snapshot.CanEdit);
        var values = new[]
        {
            new DashboardValue(Id(), $"daikin:{daikinRow.Id}:Temperature", "Климатик"),
            new DashboardValue(Id(), $"tuya:{tuyaRow.Id}:temp", "Термометър", "fixed", "#985006"),
        };
        var widget = new DashboardWidget(Id(), "Температура", "detailed", values[0].SourceKey, values, Width: 3, MeasurementColumns: 4);
        var group = new DashboardGroup(Id(), "СТЪРГЕЛ", false, true, [widget]);
        var update = new DashboardUpdate(snapshot.Revision, [group]);
        var denied = await client.PutAsJsonAsync(path, update);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
        using var problem = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
        Assert.Equal("Dashboard storage permissions are incomplete.", problem.RootElement.GetProperty("title").GetString());
        Assert.DoesNotContain("dashboard_save_runtime", problem.RootElement.GetRawText(), StringComparison.Ordinal);

        // The runtime account as MySQL matched it: 'localhost' or '127.0.0.1' depends on the server's host name resolution.
        await db.ExecuteAsync($"GRANT DELETE ON homeautomation_dashboard_save_test.dashboard_groups TO {await MySqlAccountAsync(new Database(runtimeConnection.ConnectionString))}");
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(path, update)).StatusCode);
        var projection = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("СТЪРГЕЛ", projection.GetProperty("groups")[0].GetProperty("title").GetString());
        var saved = projection.GetProperty("groups")[0].GetProperty("widgets")[0];
        Assert.Equal("Температура", saved.GetProperty("title").GetString());
        Assert.Equal(3, saved.GetProperty("width").GetInt32());
        Assert.Equal(4, saved.GetProperty("measurementColumns").GetInt32());
        Assert.Equal("automatic", saved.GetProperty("values")[0].GetProperty("colorMode").GetString());
        Assert.Equal("#985006", saved.GetProperty("values")[1].GetProperty("customColor").GetString());
        Assert.Equal(values.Select(value => value.SourceKey), saved.GetProperty("values").EnumerateArray()
            .Select(value => value.GetProperty("sourceKey").GetString()));
        Assert.Equal(new[] { "daikin", "tuya" }, projection.GetProperty("sources").EnumerateArray()
            .Select(source => source.GetProperty("provider").GetString()));

        var revision = projection.GetProperty("revision").GetString()!;
        foreach (var rejected in new[]
        {
            widget with { Width = 5 },
            widget with { MeasurementColumns = 0 },
            widget with { Values = [values[0] with { ColorMode = "fixed", CustomColor = "#ffffff" }] },
        })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PutAsJsonAsync(path, new DashboardUpdate(revision, [group with { Widgets = [rejected] }]))).StatusCode);
        var invalid = widget with { Values = [new(Id(), "tuya:unknown:temp", null)], NavigationSource = null };
        var bad = await client.PutAsJsonAsync(path, new DashboardUpdate(revision, [group with { Widgets = [invalid] }]));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var invalidSource = await bad.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("no longer available for this property", invalidSource.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(path, new DashboardUpdate(revision, []))).StatusCode);
        var cleared = await client.GetFromJsonAsync<DashboardSnapshot>(path);
        Assert.Empty(cleared!.Groups);
        await using var scoped = await runtime.OpenAsync(default);
        var childDelete = await Assert.ThrowsAsync<MySqlException>(() =>
            scoped.ExecuteAsync("DELETE FROM dashboard_widgets WHERE 1=0"));
        Assert.Equal(MySqlErrorCode.TableAccessDenied, childDelete.ErrorCode);
        await db.ExecuteAsync("ALTER TABLE dashboard_widgets DROP CHECK ck_dashboard_widget_width, DROP COLUMN width_columns");
        var drift = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, drift.StatusCode);
        var driftProblem = await drift.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Dashboard storage is unavailable.", driftProblem.GetProperty("title").GetString());
        Assert.DoesNotContain("width_columns", driftProblem.GetRawText(), StringComparison.Ordinal);

        static string Id() => Guid.NewGuid().ToString("D");
    }

    private sealed class DashboardSaveMySqlFact : FactAttribute
    {
        public DashboardSaveMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HOMEAUTOMATION_DASHBOARD_SAVE_TEST_MYSQL")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HOMEAUTOMATION_DASHBOARD_SAVE_TEST_RUNTIME")))
                Skip = "Set the admin and runtime connection strings for a fresh disposable dashboard save database.";
        }
    }

    [Fact]
    public async Task EwelinkSignalRNotificationReachesOnlySubscribedProperty()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        var client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers["X-Test-User"] = "viewer";
        using var socket = await client.ConnectAsync(new Uri("ws://localhost/hubs/monitoring"), ct);
        await SendAsync("""{"protocol":"json","version":1}""");
        Assert.Equal("{}", await ReceiveAsync());
        await SendAsync("""{"type":1,"invocationId":"1","target":"Subscribe","arguments":[1]}""");
        using var subscribed = JsonDocument.Parse(await ReceiveAsync());
        Assert.Equal(3, subscribed.RootElement.GetProperty("type").GetInt32());
        Assert.False(subscribed.RootElement.TryGetProperty("error", out _));

        var notifier = host.Services.GetRequiredService<IEwelinkLiveNotifier>();
        await notifier.ChangedAsync(99, ct);
        await notifier.ChangedAsync(1, ct, electricalTelemetry: true);
        using var notice = JsonDocument.Parse(await ReceiveAsync());
        Assert.Equal("ewelinkChanged", notice.RootElement.GetProperty("target").GetString());
        Assert.Equal(1, notice.RootElement.GetProperty("arguments")[0].GetProperty("propertyId").GetInt64());
        Assert.True(notice.RootElement.GetProperty("arguments")[0].GetProperty("electricalTelemetry").GetBoolean());

        ValueTask SendAsync(string record) => socket.SendAsync(Encoding.UTF8.GetBytes(record + "\u001e").AsMemory(),
            WebSocketMessageType.Text, true, ct);
        async Task<string> ReceiveAsync()
        {
            var buffer = new byte[4096];
            var response = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            Assert.True(response.EndOfMessage);
            return Encoding.UTF8.GetString(buffer.AsSpan(0, response.Count)).TrimEnd('\u001e');
        }
    }

    [Fact]
    public async Task MembersCanReadOnlyTheirPropertyAndReadOnlyCapabilities()
    {
        using var client = AuthenticatedClient();
        var properties = await client.GetStringAsync("/api/v1/properties");
        Assert.Contains("Fixture", properties, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/properties/99/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/properties/99/growatt")).StatusCode);
        Assert.Contains("\"status\":\"notConfigured\"", await client.GetStringAsync("/api/v1/properties/1/growatt"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/properties/1/rooms")).StatusCode);
        Assert.Contains("readOnly", await client.GetStringAsync("/api/v1/properties/1/devices/7/capabilities"), StringComparison.Ordinal);
        Assert.Contains("Heater meter", await client.GetStringAsync("/api/v1/properties/1/state"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/v1/properties/1/devices/7/commands", null)).StatusCode);
    }

    [Theory]
    [InlineData("metric=householdPower", HttpStatusCode.OK)]
    [InlineData("metric=99", HttpStatusCode.BadRequest)]
    [InlineData("metric=pvPower&from=2026-11-19T00:00:00Z&to=2026-11-21T00:00:00Z", HttpStatusCode.BadRequest)]
    public async Task HistoryValidatesMetricAndRange(string query, HttpStatusCode expected)
    {
        using var client = AuthenticatedClient();
        Assert.Equal(expected, (await client.GetAsync("/api/v1/properties/1/telemetry?" + query)).StatusCode);
    }

    [Fact]
    public async Task DeviceHistoryAndPreferencesRequirePropertyAuthorizationAndCsrf()
    {
        using var guest = host.CreateClient();
        using var member = AuthenticatedClient();
        const string device = "00000000000000000000000000000001";
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/v1/properties/1/device-preferences/tuya")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync("/api/v1/properties/99/device-preferences/tuya")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.PutAsJsonAsync("/api/v1/properties/99/device-preferences/tuya/order",
            new { group = "assigned", ids = new[] { device } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.PutAsJsonAsync($"/api/v1/properties/1/device-preferences/tuya/visibility/{device}",
            new { hidden = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/tuya/99/devices/{device}/sensor-history?period=30d")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.GetAsync($"/api/v1/tuya/1/devices/{device}/sensor-history?period=365d")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/tuya/1/devices/{device}/sensor-history?period=7d")).StatusCode);
    }

    [Fact]
    public async Task TuyaIsPropertyScopedAndHasNoDeviceCommandRoute()
    {
        using var guest = host.CreateClient();
        using var viewer = AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/v1/tuya/1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/v1/tuya/99")).StatusCode);
        Assert.Contains("notConfigured", await viewer.GetStringAsync("/api/v1/tuya/1"));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/v1/tuya/1/refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.PostAsJsonAsync(
            "/api/v1/tuya/1/devices/00000000000000000000000000000001/commands", new { operation = "power" })).StatusCode);
    }

    [Fact]
    public async Task EwelinkRequiresAPropertySessionAndExposesNoDeviceCommandRoute()
    {
        using var guest = host.CreateClient();
        using var viewer = AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/v1/ewelink/1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/v1/ewelink/99")).StatusCode);
        Assert.Contains("notConfigured", await viewer.GetStringAsync("/api/v1/ewelink/1"));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/v1/ewelink/1/connect", null)).StatusCode);
        const string preference = "/api/v1/ewelink/1/devices/00000000000000000000000000000001/relay-preference";
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync(preference, new { enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(preference, new { enabled = true })).StatusCode);
        // The energy-history probe is for the eWeLink account operator only.
        const string probe = "/api/v1/ewelink/1/devices/00000000000000000000000000000001/energy-history-probe";
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync(probe, new { confirm = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(probe, new { confirm = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.PostAsJsonAsync(
            "/api/v1/ewelink/1/devices/00000000000000000000000000000001/commands", new { operation = "power" })).StatusCode);
    }

    [Fact]
    public void EwelinkConsentIsOneTimeAndBoundToTheSameBrowserAndUser()
    {
        var clock = new FlowClock();
        var consent = new EwelinkConsent(clock);
        var flow = consent.Begin("operator", 1);
        Assert.Null(consent.Take(flow.State, null));
        Assert.Null(consent.Take(null, flow.Cookie));
        Assert.Null(consent.Take("unrelated", flow.Cookie));
        Assert.Null(consent.Take(flow.State, "another-browser"));
        Assert.Equal(flow, consent.Take(flow.State, flow.Cookie));
        Assert.Null(consent.Take(flow.State, flow.Cookie));
        flow = consent.Begin("operator", 1);
        clock.Advance();
        Assert.Null(consent.Take(flow.State, flow.Cookie));
    }

    [Fact]
    public async Task EwelinkMeasurementsReturnOnlyForDevicesInTheRequestedProperty()
    {
        var now = DateTimeOffset.UtcNow;
        var store = new EwelinkStoreFixture
        {
            Rows = [Row("visible", 1, 12.9), Row("another-property", 99, 41), Row("unassigned", null, 42)]
        };
        await store.SaveTokensAsync("operator", [1], default);
        using var configured = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<EwelinkOptions>();
            services.AddSingleton(new EwelinkOptions
            {
                AppId = "fixture", AppSecret = "fixture", OperatorEmail = "operator@example.test",
                RedirectUri = "https://example.test/api/v1/ewelink/callback"
            });
            services.RemoveAll<IEwelinkStore>();
            services.AddSingleton<IEwelinkStore>(store);
            services.Remove(services.Single(item => item.ServiceType == typeof(IHostedService) &&
                item.ImplementationType == typeof(EwelinkWorker)));
        }));
        using var client = configured.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "viewer");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/ewelink/99")).StatusCode);
        using var payload = JsonDocument.Parse(await client.GetStringAsync("/api/v1/ewelink/1"));
        Assert.Empty(payload.RootElement.GetProperty("unassigned").EnumerateArray());
        var device = Assert.Single(payload.RootElement.GetProperty("devices").EnumerateArray());
        Assert.Equal("visible", device.GetProperty("id").GetString());
        var measurements = device.GetProperty("measurements").EnumerateArray()
            .ToDictionary(item => item.GetProperty("metric").GetString()!);
        Assert.Equal(12.9, measurements["temperature"].GetProperty("number").GetDouble());
        Assert.Equal("fresh", measurements["temperature"].GetProperty("quality").GetString());
        Assert.Equal("stale", measurements["humidity"].GetProperty("quality").GetString());

        EwelinkRow Row(string id, long? property, double temperature) => new(id, id, property, null,
            JsonSerializer.Serialize(new EwelinkDevice(id, id, "Fixture", "", false, Connectivity.Online, now, false, null, null,
                new Dictionary<Metric, EwelinkMeasurement>
                {
                    [Metric.Temperature] = new(temperature, now),
                    [Metric.Humidity] = new(100, now.AddHours(-2), false)
                })));
    }

    [Fact]
    public async Task DaikinEndpointsKeepTheExistingSessionAndPropertyBoundary()
    {
        using var guest = host.CreateClient();
        using var viewer = AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/v1/daikin/1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync("/api/v1/daikin/callback?state=forged&code=fixture")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/v1/daikin/99")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(
            "/api/v1/daikin/99/devices/00000000000000000000000000000001/water-history")).StatusCode);
        Assert.Contains("notConfigured", await viewer.GetStringAsync("/api/v1/daikin/1"));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(
            "/api/v1/daikin/1/devices/00000000000000000000000000000001/commands", new { operation = "power", value = "off" })).StatusCode);
    }

    [Fact]
    public void DaikinStateIsBrowserAndUserBoundSingleUseAndExpiring()
    {
        var clock = new FlowClock();
        var flow = new DaikinFlow(clock);
        var pending = flow.Begin("owner", 1, true);
        Assert.NotEqual(pending.Verifier, pending.Challenge);
        Assert.Null(flow.Accept(pending.Cookie, "forged", "one", out var mismatch));
        Assert.Equal("correlationMismatch", mismatch);
        Assert.Null(flow.Accept(null, pending.State, "one", out var missingCookie));
        Assert.Equal("missingCorrelationCookie", missingCookie);
        Assert.Null(flow.Accept("another-browser", pending.State, "one", out _));
        Assert.Equal(1L, flow.Accept(pending.Cookie, pending.State, "one", out _));
        Assert.Null(flow.Take("another-user", 1, pending.Cookie));
        Assert.Null(flow.Accept(pending.Cookie, pending.State, "two", out _));
        Assert.Equal("one", flow.Take("owner", 1, pending.Cookie)?.Code);
        Assert.Null(flow.Take("owner", 1, pending.Cookie));
        pending = flow.Begin("owner", 1, true);
        clock.Advance();
        Assert.Null(flow.Accept(pending.Cookie, pending.State, "expired", out var expired));
        Assert.Equal("expiredConnection", expired);
    }

    [Fact]
    public async Task DaikinCallbackRedirectsToTheLocalConfirmationWithoutExposingTheCode()
    {
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var pending = host.Services.GetRequiredService<DaikinFlow>().Begin("viewer", 1, true);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/daikin/callback?state={pending.State}&code=fixture-code");
        request.Headers.TryAddWithoutValidation("Cookie", $"homeautomation.onecta={pending.Cookie}");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/properties/1/daikin?onecta=finish", response.Headers.Location?.OriginalString);
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    [Theory]
    [InlineData("ha-dev.britishlab.org:5443", "127.0.0.1", true)]
    [InlineData("ha-dev.britishlab.org:5443", "192.0.2.20", false)]
    [InlineData("localhost:5080", "127.0.0.1", false)]
    public async Task DevelopmentProxyMarksCsrfCookieSecureOnlyForTheNamedLoopbackHop(
        string authority, string upstream, bool secure)
    {
        var response = await host.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(upstream);
            context.Request.Scheme = "http";
            context.Request.Host = new HostString(authority);
            context.Request.Path = "/api/v1/session/csrf";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
        });

        Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        var cookie = Assert.Single(response.Response.Headers.SetCookie)!;
        Assert.Equal(secure, cookie.Contains("; secure", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ForwardedHttpsLoginAndEwelinkCallbackRespectCrossSiteCookieBoundaries()
    {
        var store = new EwelinkStoreFixture();
        var provider = new EwelinkProviderFixture();
        var relayAudit = new EwelinkRelayAuditFixture();
        const string relayId = "00000000000000000000000000000001";
        using var loginHost = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme;
                options.DefaultChallengeScheme = IdentityConstants.ApplicationScheme;
            });
            services.RemoveAll<IUserStore<LocalUser>>();
            services.AddSingleton<IUserStore<LocalUser>, PasswordFixture>();
            services.RemoveAll<EwelinkOptions>();
            services.AddSingleton(new EwelinkOptions
            {
                AppId = "fixture", AppSecret = "fixture", OperatorEmail = PasswordFixture.Email,
                RedirectUri = "https://ha-dev.britishlab.org:5443/api/v1/ewelink/callback",
                EnableWrites = true, EnableWebSocket = true, EnableLiveElectricalReporting = true
            });
            services.RemoveAll<IEwelinkStore>();
            services.AddSingleton<IEwelinkStore>(store);
            services.RemoveAll<IEwelinkRelayAudit>();
            services.AddSingleton<IEwelinkRelayAudit>(relayAudit);
            foreach (var worker in services.Where(item => item.ServiceType == typeof(IHostedService) &&
                         item.ImplementationType is { } type &&
                         (type == typeof(EwelinkWorker) || type == typeof(EwelinkSocketWorker))).ToArray())
                services.Remove(worker);
            services.AddHttpClient<EwelinkClient>().ConfigurePrimaryHttpMessageHandler(() => provider);
        }));

        var csrf = await Request("/api/v1/session/csrf");
        using var payload = await JsonDocument.ParseAsync(csrf.Response.Body);
        var token = payload.RootElement.GetProperty("token").GetString()!;
        var csrfCookie = Assert.Single(csrf.Response.Headers.SetCookie)!.Split(';')[0];
        var form = JsonSerializer.SerializeToUtf8Bytes(new
        {
            email = PasswordFixture.Email, password = PasswordFixture.Password
        });
        var missingCsrf = await Request("/api/v1/session/login", SetForm);
        Assert.Equal(StatusCodes.Status400BadRequest, missingCsrf.Response.StatusCode);
        var login = await Request("/api/v1/session/login", context =>
        {
            SetForm(context);
            context.Request.Headers.Cookie = csrfCookie;
            context.Request.Headers["X-CSRF-TOKEN"] = token;
        });
        Assert.Equal(StatusCodes.Status204NoContent, login.Response.StatusCode);
        var session = Assert.Single(login.Response.Headers.SetCookie, value =>
            value?.StartsWith("homeautomation.session=", StringComparison.Ordinal) == true)!;
        Assert.Contains("; secure", session, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", session, StringComparison.OrdinalIgnoreCase);

        var result = await Request("/api/v1/properties", context => context.Request.Headers.Cookie = session.Split(';')[0]);
        Assert.Equal(StatusCodes.Status200OK, result.Response.StatusCode);
        using var properties = await JsonDocument.ParseAsync(result.Response.Body);
        Assert.Equal(1, properties.RootElement[0].GetProperty("id").GetInt32());

        var sessionCookie = session.Split(';')[0];
        var connectCsrf = await Request("/api/v1/session/csrf", context => context.Request.Headers.Cookie = sessionCookie);
        using var connectPayload = await JsonDocument.ParseAsync(connectCsrf.Response.Body);
        var connectToken = connectPayload.RootElement.GetProperty("token").GetString()!;
        var connectCookies = sessionCookie + "; " + Assert.Single(connectCsrf.Response.Headers.SetCookie)!.Split(';')[0];
        Assert.Equal(StatusCodes.Status400BadRequest, (await Start(1, false)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await Start(99, true)).Response.StatusCode);

        var (state, correlation) = await Begin();
        var callback = await ReturnFromProvider(state, correlation, "192.0.2.20");
        Assert.Equal(StatusCodes.Status403Forbidden, callback.Response.StatusCode);
        callback = await ReturnFromProvider(state, null);
        Assert.Equal(StatusCodes.Status400BadRequest, callback.Response.StatusCode);
        Assert.Equal(0, provider.Exchanges);

        callback = await ReturnFromProvider(state, correlation);
        Assert.Equal(StatusCodes.Status302Found, callback.Response.StatusCode);
        Assert.Equal("/properties/1/ewelink?connect=success", callback.Response.Headers.Location);
        Assert.Equal("no-referrer", callback.Response.Headers["Referrer-Policy"]);
        Assert.Equal("no-store", callback.Response.Headers.CacheControl);
        callback = await ReturnFromProvider(state, correlation);
        Assert.Equal(StatusCodes.Status400BadRequest, callback.Response.StatusCode);
        Assert.Equal(1, provider.Exchanges);
        Assert.Equal("viewer", store.Owner);
        var envelope = Assert.IsType<byte[]>(store.Envelope);
        var vault = loginHost.Services.GetRequiredService<EwelinkVault>();
        Assert.Equal("fixture-access", vault.Open("viewer", "fixture", envelope).Access);

        var consent = loginHost.Services.GetRequiredService<EwelinkConsent>();
        var invalid = consent.Begin("missing-user", 1);
        callback = await ReturnFromProvider(invalid.State, "homeautomation.ewelink=" + invalid.Cookie);
        Assert.Equal(StatusCodes.Status403Forbidden, callback.Response.StatusCode);
        var revoked = consent.Begin("viewer", 99);
        callback = await ReturnFromProvider(revoked.State, "homeautomation.ewelink=" + revoked.Cookie);
        Assert.Equal(StatusCodes.Status403Forbidden, callback.Response.StatusCode);
        Assert.Equal(1, provider.Exchanges);

        (state, correlation) = await Begin();
        provider.Reject = true;
        callback = await ReturnFromProvider(state, correlation);
        Assert.Equal(StatusCodes.Status302Found, callback.Response.StatusCode);
        Assert.Equal("/properties/1/ewelink?connect=failed", callback.Response.Headers.Location);
        Assert.Equal(StatusCodes.Status400BadRequest, (await ReturnFromProvider(state, correlation)).Response.StatusCode);
        Assert.Equal(2, provider.Exchanges);
        Assert.Equal(1, store.TokenWrites);
        Assert.Same(envelope, store.Envelope);

        var now = DateTimeOffset.UtcNow;
        await store.ReportAsync("viewer", "connected", now.AddMinutes(-2), now.AddMinutes(3), default, now.AddMinutes(-2));
        var reads = provider.Reads;
        var requests = store.Requests;
        Assert.Equal(StatusCodes.Status400BadRequest, (await Start(1, false, "refresh")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await Start(99, true, "refresh")).Response.StatusCode);
        var gate = loginHost.Services.GetRequiredService<EwelinkGate>();
        await gate.WaitAsync();
        try
        {
            Assert.Equal(StatusCodes.Status429TooManyRequests, (await Start(1, true, "refresh")).Response.StatusCode);
            Assert.Equal(reads, provider.Reads);
        }
        finally { gate.Release(); }
        Assert.Equal(StatusCodes.Status204NoContent, (await Start(1, true, "refresh")).Response.StatusCode);
        Assert.Equal(reads + 1, provider.Reads);
        Assert.Equal(requests + 1, store.Requests);
        Assert.True(store.LastAttempt >= now.UtcDateTime);
        Assert.True(store.LastSuccess >= store.LastAttempt);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await Start(1, true, "refresh")).Response.StatusCode);
        Assert.Equal(reads + 1, provider.Reads);

        var cooldownUntil = now.AddHours(1);
        await store.ReportAsync("viewer", "quotaExceeded", null, cooldownUntil, default);
        var deferred = await Start(1, true, "refresh");
        Assert.Equal(StatusCodes.Status429TooManyRequests, deferred.Response.StatusCode);
        using var reason = await JsonDocument.ParseAsync(deferred.Response.Body);
        Assert.Equal("quotaExceeded", reason.RootElement.GetProperty("status").GetString());
        Assert.Equal(cooldownUntil.ToString("R"), deferred.Response.Headers.RetryAfter);
        Assert.Equal(reads + 1, provider.Reads);

        var relay = new EwelinkDevice("fixture-relay", "Inverter In", "PSF-X67", "", false,
            Connectivity.Online, now, true, false, now, Uiid: 32);
        store.Rows = [new EwelinkRow(relayId, relay.ExternalId, 1, null, JsonSerializer.Serialize(relay))];
        await store.ReportAsync("viewer", "connected", now, now.AddMinutes(5), default, now);
        var tab = Guid.NewGuid();
        var reporting = loginHost.Services.GetRequiredService<EwelinkElectricalReporting>();
        Assert.Equal(StatusCodes.Status401Unauthorized, (await Presence(1, true, false, false)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await Presence(99, true)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await Presence(1, true, csrfRequired: false)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await Presence(1, true)).Response.StatusCode);
        Assert.Equal([1L], reporting.ViewedProperties("viewer"));
        var assigned = Assert.Single(store.Rows);
        store.Rows = [assigned,
            Candidate("offline", 1, relay with { Connectivity = Connectivity.Offline }),
            Candidate("stale", 1, relay with { SeenAt = now.AddHours(-1) }),
            Candidate("unknown", 1, relay with { Uiid = null }),
            Candidate("shared", 1, relay with { Shared = true }),
            Candidate("unassigned", null, relay),
            Candidate("other-property", 2, relay)];
        await using (var scope = loginHost.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EwelinkService>();
            var identity = new EwelinkSocketIdentity("viewer", envelope, vault.Open("viewer", "fixture", envelope));
            Assert.Equal(assigned, Assert.Single(await service.ElectricalTargetsAsync(identity, default)));
            await store.ReportAsync("viewer", "rateLimited", null, cooldownUntil, default);
            Assert.Empty(await service.ElectricalTargetsAsync(identity, default));
            await store.ReportAsync("viewer", "connected", now, now.AddMinutes(5), default, now);
        }
        store.Rows = [assigned];
        Assert.Equal(StatusCodes.Status204NoContent, (await Presence(1, false)).Response.StatusCode);
        Assert.Empty(reporting.ViewedProperties("viewer"));
        Assert.Equal(0, provider.RelayWrites);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await Relay(1, confirmed: true, signedIn: false)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await Relay(99, confirmed: true)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await Relay(1, confirmed: true, csrfRequired: false)).Response.StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent,
            (await RelayPost(1, "relay-preference", new { enabled = true }, true, true)).Response.StatusCode);
        Assert.True(Assert.Single(store.Rows).RelayWriteEnabled);
        Assert.Equal(StatusCodes.Status409Conflict, (await Relay(1, confirmed: false)).Response.StatusCode);
        Assert.Equal(0, provider.RelayWrites);
        await gate.WaitAsync();
        try
        {
            Assert.Equal(StatusCodes.Status409Conflict, (await Relay(1, confirmed: true)).Response.StatusCode);
            Assert.Equal(0, provider.RelayWrites);
        }
        finally { gate.Release(); }

        var readback = await Relay(1, confirmed: true);
        Assert.Equal(StatusCodes.Status200OK, readback.Response.StatusCode);
        using var readbackPayload = await JsonDocument.ParseAsync(readback.Response.Body);
        Assert.Equal("unverified", readbackPayload.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, provider.RelayWrites);
        Assert.Equal(1, provider.RelayReads);
        Assert.Equal(StatusCodes.Status409Conflict, (await Relay(1, confirmed: true)).Response.StatusCode);
        Assert.Equal(1, provider.RelayWrites);

        await relayAudit.ReconcileAsync(relayId, 1, false, now.AddSeconds(1), default);
        provider.TimeoutRelay = true;
        var timedOut = await Relay(1, confirmed: true);
        Assert.Equal(StatusCodes.Status200OK, timedOut.Response.StatusCode);
        using var timeoutPayload = await JsonDocument.ParseAsync(timedOut.Response.Body);
        Assert.Equal("unverified", timeoutPayload.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, provider.RelayWrites);
        Assert.Equal(1, provider.RelayReads);

        // Manual hundredDaysKwh probe (prompt 0093) over a fixture socket channel: confirmation, eligibility, the budget,
        // the ten-minute limit, and no relay command or snapshot write (the fixture store refuses SaveAsync).
        var link = loginHost.Services.GetRequiredService<EwelinkSocketLink>();
        var probeIdentity = new EwelinkSocketIdentity("viewer", envelope, vault.Open("viewer", "fixture", envelope));
        var probeFrames = new List<string>();
        EwelinkActivationChannel probeChannel = null!;
        probeChannel = new EwelinkActivationChannel("fixture-key", TimeProvider.System, (text, _) =>
        {
            probeFrames.Add(text);
            using var sentFrame = JsonDocument.Parse(text);
            using var ack = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                error = 0, deviceid = sentFrame.RootElement.GetProperty("deviceid").GetString(),
                sequence = sentFrame.RootElement.GetProperty("sequence").GetString(),
                config = new { hundredDaysKwhData = "0a0603" + "000000" + "0e0606" }
            }));
            probeChannel.Receive(ack.RootElement);
            return ValueTask.CompletedTask;
        }, 0);
        var meter = relay with { TimeZone = 2 };
        store.Rows = [new EwelinkRow(relayId, relay.ExternalId, 1, null, JsonSerializer.Serialize(meter)),
            Candidate("00000000000000000000000000000002", 1, relay with { Shared = true }),
            Candidate("00000000000000000000000000000003", 1, relay with { Uiid = 181, Model = "THR320D" }),
            Candidate("00000000000000000000000000000004", 1, relay with { Connectivity = Connectivity.Offline }),
            Candidate("00000000000000000000000000000005", 2, relay)];
        // The timed-out relay command above left the account "unavailable", which also refuses the probe.
        Assert.Equal("socketUnavailable", await Refused(relayId, StatusCodes.Status409Conflict));
        await store.ReportAsync("viewer", "connected", now, now.AddMinutes(5), default, now);
        link.Attach(probeIdentity, probeChannel);
        try
        {
            requests = store.Requests;
            Assert.Equal(StatusCodes.Status400BadRequest, (await Probe(relayId, new { })).Response.StatusCode);
            Assert.Equal(StatusCodes.Status400BadRequest, (await Probe(relayId, new { confirm = false })).Response.StatusCode);
            Assert.Equal(StatusCodes.Status400BadRequest, (await Probe(relayId, new { confirm = true }, csrf: false)).Response.StatusCode);
            Assert.Equal("probeUnsupported", await Refused("00000000000000000000000000000002", StatusCodes.Status409Conflict));
            Assert.Equal("probeUnsupported", await Refused("00000000000000000000000000000003", StatusCodes.Status409Conflict));
            Assert.Equal("deviceOffline", await Refused("00000000000000000000000000000004", StatusCodes.Status409Conflict));
            Assert.Equal("notFound", await Refused("00000000000000000000000000000005", StatusCodes.Status404NotFound));
            Assert.Empty(probeFrames);
            Assert.Equal(requests, store.Requests);

            var probed = await Probe(relayId, new { confirm = true });
            using var probePayload = await JsonDocument.ParseAsync(probed.Response.Body);
            Assert.Equal((StatusCodes.Status200OK, "ok"),
                (probed.Response.StatusCode, probePayload.RootElement.GetProperty("status").GetString()));
            var answer = probePayload.RootElement;
            Assert.Equal("ok", answer.GetProperty("status").GetString());
            Assert.Equal("0a06030000000e0606", answer.GetProperty("raw").GetString());
            Assert.Equal(14.66, answer.GetProperty("closedKwh").GetDouble(), 6);
            Assert.False(answer.GetProperty("archived").GetBoolean());
            Assert.Equal(3, answer.GetProperty("days").GetArrayLength());
            Assert.Equal(10.63, answer.GetProperty("days")[0].GetProperty("kwh").GetDouble(), 6);
            Assert.Equal(14.66, answer.GetProperty("days")[2].GetProperty("kwh").GetDouble(), 6);
            Assert.Equal(25.29, answer.GetProperty("last7Kwh").GetDouble(), 6);
            Assert.Equal(2, answer.GetProperty("deviceTimeZone").GetDouble());
            var frame = JsonDocument.Parse(Assert.Single(probeFrames)).RootElement;
            Assert.Equal("get", Assert.Single(frame.GetProperty("params").EnumerateObject()).Value.GetString());
            Assert.Equal(requests + 1, store.Requests);

            var limited = await Probe(relayId, new { confirm = true });
            Assert.Equal(StatusCodes.Status429TooManyRequests, limited.Response.StatusCode);
            using var limitedPayload = await JsonDocument.ParseAsync(limited.Response.Body);
            Assert.Equal("rateLimited", limitedPayload.RootElement.GetProperty("status").GetString());
            Assert.False(string.IsNullOrEmpty(limited.Response.Headers.RetryAfter));
            Assert.Single(probeFrames);
            Assert.Equal(requests + 1, store.Requests);
            Assert.Equal(2, provider.RelayWrites);
        }
        finally { link.Detach(probeChannel); }

        async Task<string?> Refused(string device, int status)
        {
            var refused = await Probe(device, new { confirm = true });
            Assert.Equal(status, refused.Response.StatusCode);
            using var body = await JsonDocument.ParseAsync(refused.Response.Body);
            return body.RootElement.GetProperty("status").GetString();
        }

        Task<HttpContext> Probe(string device, object values, bool csrf = true) =>
            Post($"/api/v1/ewelink/1/devices/{device}/energy-history-probe", values, true, csrf);

        static EwelinkRow Candidate(string id, long? property, EwelinkDevice device) => new(id, id, property, null,
            JsonSerializer.Serialize(device with { ExternalId = id }));

        Task<HttpContext> ReturnFromProvider(string stateValue, string? correlationCookie, string upstream = "127.0.0.1") =>
            Request("/api/v1/ewelink/callback", context =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(upstream);
                context.Request.QueryString = new QueryString($"?state={stateValue}&code=fixture&region=eu&property=99&user=another");
                context.Request.Headers["Sec-Fetch-Site"] = "cross-site";
                context.Request.Headers["Sec-Fetch-Mode"] = "navigate";
                // A top-level cross-site GET includes the Lax correlation cookie and omits the Strict session.
                if (correlationCookie is not null) context.Request.Headers.Cookie = correlationCookie;
            });

        Task<HttpContext> Start(long property, bool includeCsrf, string operation = "connect") =>
            Request($"/api/v1/ewelink/{property}/{operation}", context =>
            {
                context.Request.Method = "POST";
                context.Request.Headers.Cookie = connectCookies;
                if (includeCsrf) context.Request.Headers["X-CSRF-TOKEN"] = connectToken;
            });

        Task<HttpContext> Relay(long property, bool confirmed, bool signedIn = true, bool csrfRequired = true) =>
            RelayPost(property, "relay", new { on = true, confirmedProtected = confirmed }, signedIn, csrfRequired);

        Task<HttpContext> RelayPost(long property, string operation, object values, bool signedIn, bool csrfRequired) =>
            Post($"/api/v1/ewelink/{property}/devices/{relayId}/{operation}", values, signedIn, csrfRequired);

        Task<HttpContext> Presence(long property, bool active, bool signedIn = true, bool csrfRequired = true) =>
            Post($"/api/v1/ewelink/{property}/electrical-viewer", new { tab, active }, signedIn, csrfRequired);

        Task<HttpContext> Post(string path, object values, bool signedIn, bool csrfRequired) =>
            Request(path, context =>
            {
                var body = JsonSerializer.SerializeToUtf8Bytes(values);
                context.Request.Method = "POST";
                context.Request.ContentType = "application/json";
                context.Request.ContentLength = body.Length;
                context.Request.Body = new MemoryStream(body, writable: false);
                context.Features.Set<IHttpRequestBodyDetectionFeature>(new RequestHasBody());
                if (signedIn) context.Request.Headers.Cookie = connectCookies;
                if (csrfRequired) context.Request.Headers["X-CSRF-TOKEN"] = connectToken;
            });

        async Task<(string State, string Cookie)> Begin()
        {
            var start = await Start(1, true);
            Assert.Equal(StatusCodes.Status200OK, start.Response.StatusCode);
            var cookie = Assert.Single(start.Response.Headers.SetCookie)!;
            Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
            using var result = await JsonDocument.ParseAsync(start.Response.Body);
            var url = new Uri(result.RootElement.GetProperty("authorizationUrl").GetString()!);
            return (QueryHelpers.ParseQuery(url.Query)["state"].ToString(), cookie.Split(';')[0]);
        }

        void SetForm(HttpContext context)
        {
            context.Request.Method = "POST";
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = form.Length;
            context.Request.Body = new MemoryStream(form, writable: false);
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new RequestHasBody());
        }

        Task<HttpContext> Request(string path, Action<HttpContext>? configure = null) =>
            loginHost.Server.SendAsync(context =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                context.Request.Scheme = "http";
                context.Request.Host = new HostString("ha-dev.britishlab.org", 5443);
                context.Request.Path = path;
                context.Request.Headers["X-Forwarded-Proto"] = "https";
                configure?.Invoke(context);
            });
    }

    private sealed class RequestHasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class EwelinkStoreFixture : IEwelinkStore
    {
        public string? Owner { get; private set; }
        public byte[]? Envelope { get; private set; }
        public int TokenWrites { get; private set; }
        public int Requests { get; private set; }
        public DateTime? LastAttempt { get; private set; }
        public DateTime? LastSuccess { get; private set; }
        private DateTime? nextSync;
        private string status = "connected";
        public IReadOnlyList<EwelinkRow> Rows { get; set; } = [];
        public Task<bool> SchemaReadyAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<bool> ReceiveTimeSchemaReadyAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<EwelinkAccount?> AccountAsync(CancellationToken ct) => Task.FromResult(
            Owner is null ? null : new EwelinkAccount(Owner, Envelope, status, LastSuccess, nextSync, LastAttempt));
        public Task SaveTokensAsync(string owner, byte[]? envelope, CancellationToken ct)
        {
            Owner = owner;
            Envelope = envelope;
            TokenWrites++;
            return Task.CompletedTask;
        }
        public Task ReportAsync(string owner, string status, DateTimeOffset? success, DateTimeOffset next, CancellationToken ct,
            DateTimeOffset? attempt = null)
        {
            this.status = status;
            LastSuccess = success?.UtcDateTime ?? LastSuccess;
            LastAttempt = attempt?.UtcDateTime ?? LastAttempt;
            nextSync = next.UtcDateTime;
            return Task.CompletedTask;
        }
        public Task ReserveRequestAsync(string region, DateTimeOffset now, CancellationToken ct, bool electrical = false)
        {
            Requests++;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<EwelinkRow>> DevicesAsync(string owner, CancellationToken ct) => Task.FromResult(Rows);
        public Task SaveAsync(string owner, EwelinkDevice device, CancellationToken ct) => throw new NotSupportedException();
        public Task AssignAsync(EwelinkRow row, string owner, long property, long? room, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task SetRelayWritesAsync(string id, string owner, long property, bool enabled, CancellationToken ct)
        {
            Assert.Equal(Owner, owner);
            var row = Assert.Single(Rows, item => item.Id == id && item.PropertyId == property);
            Rows = [row with { RelayWriteEnabled = enabled }];
            return Task.CompletedTask;
        }
    }

    private sealed class EwelinkRelayAuditFixture : IEwelinkRelayAudit
    {
        private EwelinkRelayOutcome? result;
        public Task<EwelinkRelayOutcome?> LatestAsync(string device, long property, CancellationToken ct) =>
            Task.FromResult(result);
        public Task<string> BeginAsync(string actor, string device, long property, bool on, DateTimeOffset now, CancellationToken ct,
            bool? confirmationRequired = null, bool? confirmed = null, long? automationRule = null)
        {
            Assert.Null(automationRule);
            Assert.Equal("viewer", actor);
            Assert.Equal(1, property);
            Assert.True(on);
            if (result?.Open == true) throw new EwelinkFailure("commandPending");
            result = new("fixture-audit", "pending", true);
            return Task.FromResult(result.Id);
        }
        public Task FinishAsync(string id, string status, DateTimeOffset? resolvedAt, CancellationToken ct)
        {
            result = new(id, status, resolvedAt is null);
            return Task.CompletedTask;
        }
        public Task ReconcileAsync(string device, long property, bool on, DateTimeOffset observedAt, CancellationToken ct)
        {
            if (result is not null) result = result with { Open = false };
            return Task.CompletedTask;
        }
    }

    private sealed class EwelinkProviderFixture : HttpMessageHandler
    {
        public int Exchanges { get; private set; }
        public int Reads { get; private set; }
        public bool Reject { get; set; }
        public bool TimeoutRelay { get; set; }
        public int RelayWrites { get; private set; }
        public int RelayReads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("eu-apia.coolkit.cc", request.RequestUri!.Host);
            if (request.RequestUri.AbsolutePath == "/v2/user/oauth/token")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Exchanges++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = Reject ? new StringContent("""{"error":405,"msg":"fixture rejection","data":{}}""") :
                        JsonContent.Create(new
                        {
                            error = 0,
                            data = new
                            {
                                accessToken = "fixture-access", refreshToken = "fixture-refresh",
                                atExpiredTime = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds(),
                                rtExpiredTime = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeMilliseconds()
                            }
                        })
                });
            }
            if (request.RequestUri.AbsolutePath == "/v2/device/thing/status")
            {
                if (request.Method == HttpMethod.Post)
                {
                    RelayWrites++;
                    if (TimeoutRelay) throw new TaskCanceledException();
                }
                else
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    RelayReads++;
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"error":0,"data":{"params":{}}}""")
                });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/v2/family", request.RequestUri.AbsolutePath);
            Reads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"error":0,"data":{"familyList":[]}}""")
            });
        }
    }

    private sealed class PasswordFixture : IUserPasswordStore<LocalUser>
    {
        public const string Email = "viewer@example.test";
        public const string Password = "fixture-password-for-tests";
        private readonly LocalUser user = new() { Id = "viewer", UserName = Email, NormalizedUserName = Email.ToUpperInvariant() };

        public PasswordFixture() => user.PasswordHash = new PasswordHasher<LocalUser>().HashPassword(user, Password);
        public Task<LocalUser?> FindByIdAsync(string id, CancellationToken ct) => Task.FromResult(id == user.Id ? user : null);
        public Task<LocalUser?> FindByNameAsync(string name, CancellationToken ct) =>
            Task.FromResult(name == user.NormalizedUserName ? user : null);
        public Task<string> GetUserIdAsync(LocalUser item, CancellationToken ct) => Task.FromResult(item.Id);
        public Task<string?> GetUserNameAsync(LocalUser item, CancellationToken ct) => Task.FromResult(item.UserName);
        public Task<string?> GetNormalizedUserNameAsync(LocalUser item, CancellationToken ct) => Task.FromResult(item.NormalizedUserName);
        public Task<string?> GetPasswordHashAsync(LocalUser item, CancellationToken ct) => Task.FromResult(item.PasswordHash);
        public Task<bool> HasPasswordAsync(LocalUser item, CancellationToken ct) => Task.FromResult(item.PasswordHash is not null);
        public Task SetUserNameAsync(LocalUser item, string? name, CancellationToken ct) => throw new NotSupportedException();
        public Task SetNormalizedUserNameAsync(LocalUser item, string? name, CancellationToken ct) => throw new NotSupportedException();
        public Task SetPasswordHashAsync(LocalUser item, string? hash, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> CreateAsync(LocalUser item, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> UpdateAsync(LocalUser item, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> DeleteAsync(LocalUser item, CancellationToken ct) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class FlowClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance() => now = now.AddMinutes(11);
    }

    private HttpClient AuthenticatedClient()
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "viewer");
        return client;
    }

    public sealed class Host : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                // Keep this synthetic host independent of the developer's selected live vault profiles.
                var sources = new Dictionary<string, string?>();
                foreach (var provider in new[] { "growatt", "daikin", "ewelink", "tuya" })
                {
                    sources[$"ConfigurationVault:Providers:{provider}:Source"] = "Legacy";
                    sources[$"ConfigurationVault:Providers:{provider}:PropertyId"] = null;
                }
                configuration.AddInMemoryCollection(sources);
            });
            builder.UseSetting("Database:Host", "127.0.0.1");
            builder.UseSetting("Database:Port", "3306");
            builder.UseSetting("Database:Name", "homeautomation_test");
            builder.UseSetting("Database:User", "test");
            builder.UseSetting("Database:Password", "test-configuration-only");
            builder.UseSetting("Simulator:Enabled", "false");
            builder.UseSetting("TelemetryHistory:RollupsEnabled", "false");
            builder.UseSetting("Alerts:Enabled", "false");
            builder.UseSetting("Growatt:Enabled", "false");
            builder.UseSetting("Daikin:ClientId", "");
            builder.UseSetting("Daikin:ClientSecret", "");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMonitoringReader>();
                services.AddSingleton<IMonitoringReader, FixtureReader>();
                services.RemoveAll<IMonitoringDashboard>();
                services.AddSingleton<IMonitoringDashboard, DashboardFixture>();
                services.RemoveAll<ITelemetryHistory>();
                services.AddSingleton<ITelemetryHistory, HistoryApiTests.HistoryFixture>();
                services.RemoveAll<ILogicalDevices>();
                services.AddSingleton<ILogicalDevices, LogicalDeviceApiTests.LogicalFixture>();
                services.RemoveAll<IPropertyManagement>();
                services.AddSingleton<IPropertyManagement, PropertyManagementApiTests.Fake>();
                services.RemoveAll<TuyaOptions>();
                services.AddSingleton(new TuyaOptions());
                services.RemoveAll<EwelinkOptions>();
                services.AddSingleton(new EwelinkOptions());
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "fixture";
                    options.DefaultChallengeScheme = "fixture";
                }).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("fixture", _ => { });
            });
        }
    }

    public sealed class FixtureAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var user)) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class FixtureReader : IMonitoringReader
    {
        private static readonly DeviceDetails Device = new(7, 2, "Heater meter", DeviceKind.SmartSwitch, "Simulator",
            "Meter", Connectivity.Online, null, null, ReadingQuality.Missing,
            [new EndpointState(1, "Main", [new CapabilityState(Capability.Switch, Access.ReadOnly)], [])]);

        public Task<IReadOnlyList<PropertySummary>> PropertiesAsync(string userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PropertySummary>>([new PropertySummary(1, "Fixture", "Europe/Sofia")]);
        public Task<bool> CanReadAsync(string userId, long propertyId, CancellationToken cancellationToken) =>
            Task.FromResult(userId is "viewer" or "dashboard-editor" or "logical-owner" && propertyId == 1);
        public Task<IReadOnlyList<RoomSummary>> RoomsAsync(long propertyId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RoomSummary>>([new RoomSummary(2, "Utility")]);
        public Task<PropertyState> StateAsync(long propertyId, CancellationToken cancellationToken) =>
            Task.FromResult(new PropertyState([Device], [], []));
        public Task<DeviceDetails?> DeviceAsync(long propertyId, long deviceId, CancellationToken cancellationToken) =>
            Task.FromResult(deviceId == Device.Id ? Device : null);
        public Task<IReadOnlyList<HistoryPoint>> HistoryAsync(long propertyId, long? endpointId, Metric metric,
            DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HistoryPoint>>([]);
    }

    private sealed class DashboardFixture : IMonitoringDashboard
    {
        public Task<bool> SchemaReadyAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<DashboardSnapshot> ReadAsync(long property, string user, CancellationToken ct) =>
            Task.FromResult(new DashboardSnapshot(new string('0', 64), user == "dashboard-editor", [], []));
        public Task<IReadOnlyList<DashboardSource>?> CatalogAsync(long property, string user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DashboardSource>?>(user == "dashboard-editor" ? [] : null);
        public Task<DashboardSaveResult> ReplaceAsync(long property, string user, DashboardUpdate update, CancellationToken ct) =>
            Task.FromResult(user == "dashboard-editor" ? DashboardSaveResult.Saved : DashboardSaveResult.Forbidden);
        public Task<LogicalBindingReview?> LogicalBindingsAsync(long property, string user, CancellationToken ct) =>
            Task.FromResult<LogicalBindingReview?>(user == "dashboard-editor"
                ? new(new string('0', 64), [new("value-1", "Heat pump", "ewelink:abc:ActivePower", "logical:4:main:ActivePower", "Heat pump meter", Metric.ActivePower)], [])
                : null);
        public Task<DashboardSaveResult> ConvertToLogicalAsync(long property, string user, LogicalBindingUpdate update, CancellationToken ct) =>
            Task.FromResult(user != "dashboard-editor" ? DashboardSaveResult.Forbidden
                : update.Revision != new string('0', 64) ? DashboardSaveResult.Conflict
                : update.ValueIds.SequenceEqual(["value-1"]) ? DashboardSaveResult.Saved : DashboardSaveResult.InvalidSource);
    }
}
