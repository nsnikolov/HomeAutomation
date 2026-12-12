using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using Dapper;
using HomeAutomation.Api;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.DaikinLocal;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;

namespace HomeAutomation.IntegrationTests;

/// <summary>
/// The local Daikin settings as a per-property vault profile (prompt 0088): the 0086 validations, Owner/Admin rights scoped to the
/// property, revisions and audit, the dry-run-first import from the installation configuration, the worker applying a saved profile
/// without a restart, and the explicit <c>DaikinLocal:Enabled=false</c> winning over every profile. Runs on the disposable, migrated
/// <c>homeautomation_daikin_local_profiles_test</c> schema; no request reaches a real unit (a fake handler answers).
/// </summary>
public sealed class DaikinLocalProfileMySqlTests(ApiTests.Host host) : IClassFixture<ApiTests.Host>
{
    private const string Variable = "HOMEAUTOMATION_DAIKIN_LOCAL_PROFILES_TEST_MYSQL";

    [Fact]
    public void ConfigurationPrecedenceAndEffectiveSettings()
    {
        static DaikinLocalConfiguration From(Dictionary<string, string?> values) =>
            DaikinLocalConfiguration.From(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        var none = From([]);
        Assert.False(none.ExplicitlyDisabled);
        Assert.False(DaikinLocalEffective.Resolve(none, []).Enabled);
        var configured = From(new()
        {
            ["DaikinLocal:Enabled"] = "true", ["DaikinLocal:PollSeconds"] = "60",
            ["DaikinLocal:Devices:0:Host"] = "192.168.0.110", ["DaikinLocal:Devices:0:DeviceId"] = "7",
        });
        var fromConfiguration = DaikinLocalEffective.Resolve(configured, []);
        Assert.Equal((true, "configuration", 60), (fromConfiguration.Enabled, fromConfiguration.Source, fromConfiguration.PollSeconds));
        Assert.True(From(new() { ["DaikinLocal:Enabled"] = "false" }).ExplicitlyDisabled);
        Assert.True(From(new() { ["DaikinLocal:Enabled"] = "False" }).ExplicitlyDisabled);

        // Profiles win over the configuration; the enabled ones are merged with the shortest interval.
        var profiles = new[]
        {
            new DaikinLocalProfile(1, 2, true, 60, [new("192.168.0.110", 7)]),
            new DaikinLocalProfile(2, 1, true, 30, [new("10.0.0.5", 9)]),
            new DaikinLocalProfile(3, 1, false, 15, [new("10.0.0.6", 10)]),
        };
        var merged = DaikinLocalEffective.Resolve(configured, profiles);
        Assert.Equal((true, "profile", 30), (merged.Enabled, merged.Source, merged.PollSeconds));
        Assert.Equal([7L, 9L], merged.Devices.Select(device => device.DeviceId));
        var off = DaikinLocalEffective.Resolve(configured, [profiles[2]]);
        Assert.Equal((false, "profile"), (off.Enabled, off.Source));
        // The same address in two properties is refused as a whole rather than read twice.
        var clash = DaikinLocalEffective.Resolve(none, [profiles[0], new DaikinLocalProfile(2, 1, true, 60, [new("192.168.0.110", 9)])]);
        Assert.False(clash.Enabled);
        Assert.NotEmpty(clash.Problems);

        // The emergency switch wins over everything.
        var disabled = From(new() { ["DaikinLocal:Enabled"] = "false", ["DaikinLocal:Devices:0:Host"] = "192.168.0.110", ["DaikinLocal:Devices:0:DeviceId"] = "7" });
        var choice = DaikinLocalEffective.Resolve(disabled, profiles);
        Assert.Equal((false, "disabledByInstallation"), (choice.Enabled, choice.Source));
        Assert.Empty(choice.Devices);
    }

    [Fact]
    public void TheShippedConfigurationIsOffWithoutTheEmergencySwitch()
    {
        // appsettings.json must not set DaikinLocal:Enabled: an explicit false there would silently override every Settings profile on a
        // deployment without User Secrets. Off by default comes from the code default instead.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "HomeAutomation.slnx"))) directory = directory.Parent;
        var shipped = new ConfigurationBuilder().AddJsonFile(Path.Combine(directory!.FullName, "src", "backend", "HomeAutomation.Api",
            "appsettings.json"), optional: false).Build();
        Assert.Null(shipped["DaikinLocal:Enabled"]);
        var configuration = DaikinLocalConfiguration.From(shipped);
        Assert.False(configuration.ExplicitlyDisabled);
        Assert.False(configuration.Configured.Enabled);
        Assert.False(DaikinLocalEffective.Resolve(configuration, []).Enabled);
        Assert.True(DaikinLocalEffective.Resolve(configuration, [new DaikinLocalProfile(1, 1, true, 60, [new("192.168.0.110", 7)])]).Enabled);
    }

    [ProfilesMySqlFact]
    public async Task TheSettingsRouteNeedsOwnerOrAdminHttpsAndTheAntiforgeryToken()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)!);
        Assert.Equal("homeautomation_daikin_local_profiles_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var migrations = new Migrations(database);
        await using var db = await database.OpenAsync(default);
        var tag = Guid.NewGuid().ToString("N")[..10];
        var property = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Api house','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """, new { key = "api-" + tag });
        var (owner, admin, operatorUser, viewer, stranger) = ($"o-{tag}", $"a-{tag}", $"p-{tag}", $"v-{tag}", $"s-{tag}");
        foreach (var user in new[] { owner, admin, operatorUser, viewer, stranger })
            await db.ExecuteAsync("""
                INSERT INTO identity_users(id,email,normalized_email,password_hash,security_stamp,concurrency_stamp)
                VALUES(@user,CONCAT(@user,'@example.test'),UPPER(CONCAT(@user,'@example.test')),'x','x','x')
                """, new { user });
        await db.ExecuteAsync("""
            INSERT INTO property_memberships(property_id,user_id,role_code)
            VALUES(@property,@owner,'Owner'),(@property,@admin,'Admin'),(@property,@operatorUser,'Operator'),(@property,@viewer,'Viewer')
            """, new { property, owner, admin, operatorUser, viewer });
        var observed = DateTimeOffset.UtcNow.AddMinutes(-5);
        var cloud = new DaikinDevice("gw-" + tag, "climate", "Api AC", "dx4", Connectivity.Online, observed, observed, "on", "heating", 21m, 5m, 21m,
            null, null, "auto", DaikinMapping.ReadOnlyControls, null, DaikinEquipment.AirConditioner, Available: true, ProviderReceivedAt: observed);
        var (discovery, batch) = DaikinService.TelemetryFor(cloud);
        await new TelemetryWriter(database, TimeProvider.System).StoreDaikinAsync(property, null, discovery, batch, default);
        var unit = await db.ExecuteScalarAsync<long>("SELECT device_id FROM provider_bindings WHERE external_id=@id", new { id = $"gw-{tag}:climate" });
        var profiles = new DaikinLocalProfiles(database, migrations, new DaikinLocalConfiguration(new DaikinLocalOptions(), false), TimeProvider.System);
        using var fixture = host.WithWebHostBuilder(web => web.UseEnvironment("Production").ConfigureTestServices(services =>
        {
            services.RemoveAll<DaikinLocalProfiles>();
            services.AddSingleton(profiles);
        }));
        var route = $"/api/v1/configuration/properties/{property}/daikin-local";
        var https = new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") };
        async Task<HttpClient> Client(string? user, bool secure = true, bool csrf = true)
        {
            var client = secure ? fixture.CreateClient(https) : fixture.CreateClient();
            if (user is null) return client;
            client.DefaultRequestHeaders.Add("X-Test-User", user);
            if (csrf)
            {
                var token = await client.GetFromJsonAsync<JsonElement>("/api/v1/session/csrf");
                client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("token").GetString());
            }
            return client;
        }
        object Body(long revision, string host = "192.168.0.110", bool enabled = true, int poll = 60) =>
            new { revision, enabled, pollSeconds = poll, devices = new[] { new { host, deviceId = unit } } };

        using var anonymous = await Client(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        using var outsider = await Client(stranger);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PutAsJsonAsync(route, Body(0))).StatusCode);
        using var reader = await Client(viewer);
        var view = await reader.GetFromJsonAsync<JsonElement>(route);
        Assert.False(view.GetProperty("canEdit").GetBoolean());
        Assert.Equal(unit, view.GetProperty("candidates")[0].GetProperty("deviceId").GetInt64());
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(route, Body(0))).StatusCode);
        using var operatorClient = await Client(operatorUser);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.PutAsJsonAsync(route, Body(0))).StatusCode);
        using var plain = await Client(owner, secure: false, csrf: false);
        Assert.False((await plain.GetFromJsonAsync<JsonElement>(route)).GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.UpgradeRequired, (await plain.PutAsJsonAsync(route, Body(0))).StatusCode);
        using var noToken = await Client(owner, csrf: false);
        Assert.True((await noToken.GetFromJsonAsync<JsonElement>(route)).GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await noToken.PutAsJsonAsync(route, Body(0))).StatusCode);

        using var ownerClient = await Client(owner);
        using var publicAddress = await ownerClient.PutAsJsonAsync(route, Body(0, "8.8.8.8"));
        Assert.Equal(HttpStatusCode.BadRequest, publicAddress.StatusCode);
        Assert.Contains("RFC 1918", await publicAddress.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await ownerClient.PutAsJsonAsync(route, Body(0, poll: 10))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ownerClient.PutAsJsonAsync(route, Body(0))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ownerClient.PutAsJsonAsync(route, Body(0))).StatusCode);
        using var adminClient = await Client(admin);
        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.PutAsJsonAsync(route, Body(1, "192.168.0.111", poll: 30))).StatusCode);
        var saved = await reader.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal(("profile", 2, 30), (saved.GetProperty("source").GetString(), saved.GetProperty("revision").GetInt32(),
            saved.GetProperty("pollSeconds").GetInt32()));
        Assert.Equal("192.168.0.111", saved.GetProperty("devices")[0].GetProperty("host").GetString());
        // Leave no enabled profile behind for the worker test in this class.
        await db.ExecuteAsync("DELETE FROM configuration_profiles WHERE provider='daikin-local' AND scope_id=@property", new { property });
    }

    [ProfilesMySqlFact]
    public async Task PropertyProfilesAreValidatedScopedImportedAndAppliedWithoutRestart()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)!);
        Assert.Equal("homeautomation_daikin_local_profiles_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var migrations = new Migrations(database);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var ct = timeout.Token;
        await using var db = await database.OpenAsync(ct);
        var home = await db.ExecuteScalarAsync<long>("SELECT id FROM properties WHERE name='Countryside House'");
        var other = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES('local-profile-other','Other house','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """);
        var (owner, admin, operatorUser, viewer, stranger) = ("u-owner", "u-admin", "u-operator", "u-viewer", "u-stranger");
        foreach (var user in new[] { owner, admin, operatorUser, viewer, stranger })
            await db.ExecuteAsync("""
                INSERT INTO identity_users(id,email,normalized_email,password_hash,security_stamp,concurrency_stamp)
                VALUES(@user,CONCAT(@user,'@example.test'),UPPER(CONCAT(@user,'@example.test')),'x','x','x')
                """, new { user });
        await db.ExecuteAsync("""
            INSERT INTO property_memberships(property_id,user_id,role_code)
            VALUES(@home,@owner,'Owner'),(@home,@admin,'Admin'),(@home,@operatorUser,'Operator'),(@home,@viewer,'Viewer'),(@other,@stranger,'Owner')
            """, new { home, other, owner, admin, operatorUser, viewer, stranger });
        var writer = new TelemetryWriter(database, TimeProvider.System);
        async Task<long> Unit(long property, string gateway, string name)
        {
            var observed = DateTimeOffset.UtcNow.AddMinutes(-5);
            var cloud = new DaikinDevice(gateway, "climate", name, "dx4", Connectivity.Online, observed, observed, "on", "heating", 21m, 5m, 21m,
                null, null, "auto", DaikinMapping.ReadOnlyControls, null, DaikinEquipment.AirConditioner, Available: true, ProviderReceivedAt: observed);
            var (discovery, batch) = DaikinService.TelemetryFor(cloud);
            await writer.StoreDaikinAsync(property, null, discovery, batch, ct);
            return await db.ExecuteScalarAsync<long>("SELECT device_id FROM provider_bindings WHERE external_id=@id", new { id = gateway + ":climate" });
        }
        var kitchen = await Unit(home, "gw-kitchen", "Sturgel Kitchen");
        var room = await Unit(home, "gw-room", "Sturgel Room 1");
        var elsewhere = await Unit(other, "gw-other", "Other AC");

        var configuration = new DaikinLocalConfiguration(new DaikinLocalOptions(), false);
        var signal = new DaikinLocalSignal();
        var profiles = new DaikinLocalProfiles(database, migrations, configuration, TimeProvider.System, new DaikinLocalStatus(), signal);
        Assert.True(await profiles.AvailableAsync(ct));
        Assert.Empty(await profiles.AllAsync(ct));

        // Read: members only; the candidates are this property's Daikin air conditioners; only Owner and Admin may edit.
        Assert.Null(await profiles.ReadAsync(home, stranger, ct));
        var initial = (await profiles.ReadAsync(home, viewer, ct))!;
        Assert.False(initial.CanEdit);
        Assert.Equal(("none", 0L, false), (initial.Source, initial.Revision, initial.Enabled));
        Assert.Equal([kitchen, room], initial.Candidates.Select(candidate => candidate.DeviceId).Order());
        Assert.True((await profiles.ReadAsync(home, admin, ct))!.CanEdit);
        Assert.False((await profiles.ReadAsync(home, operatorUser, ct))!.CanEdit);

        DaikinLocalSettingsUpdate Update(long revision, bool enabled, int poll, params (string Host, long Device)[] devices) =>
            new(revision, enabled, poll, devices.Select(device => new DaikinLocalDeviceSetting(device.Host, device.Device)).ToArray());
        var valid = Update(0, true, 60, ("192.168.0.110", kitchen), ("192.168.0.121", room));
        Assert.Equal(DaikinLocalSaveStatus.NotFound, (await profiles.SaveAsync(home, stranger, valid, ct)).Status);
        Assert.Equal(DaikinLocalSaveStatus.Forbidden, (await profiles.SaveAsync(home, viewer, valid, ct)).Status);
        Assert.Equal(DaikinLocalSaveStatus.Forbidden, (await profiles.SaveAsync(home, operatorUser, valid, ct)).Status);
        // Another property's owner cannot write here, and a unit of that property cannot be bound here.
        Assert.Equal(DaikinLocalSaveStatus.NotFound, (await profiles.SaveAsync(home, stranger, Update(0, true, 60, ("192.168.0.130", elsewhere)), ct)).Status);
        foreach (var invalid in new[]
        {
            Update(0, true, 60, ("8.8.8.8", kitchen)),
            Update(0, true, 60, ("kitchen.local", kitchen)),
            Update(0, true, 60, ("192.168.0.110", kitchen), ("192.168.0.111", kitchen)),
            Update(0, true, 60, ("192.168.0.110", kitchen), ("192.168.0.110", room)),
            Update(0, true, 60, ("192.168.0.130", elsewhere)),
            Update(0, true, 60, ("192.168.0.130", 999_999)),
            Update(0, true, 5, ("192.168.0.110", kitchen)),
            Update(0, true, 901, ("192.168.0.110", kitchen)),
            Update(0, true, 60),
        })
        {
            var result = await profiles.SaveAsync(home, owner, invalid, ct);
            Assert.Equal(DaikinLocalSaveStatus.Invalid, result.Status);
            Assert.NotEmpty(result.Problems);
        }
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM configuration_profiles WHERE provider='daikin-local'"));
        // A disabled profile may be empty (the switch turned off with the units removed).
        Assert.Equal(DaikinLocalSaveStatus.Saved, (await profiles.SaveAsync(other, stranger, Update(0, false, 60), ct)).Status);

        // Save, wake the worker, conflict on a stale revision, then an Admin edit.
        var nonces = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM configuration_nonces");
        Assert.Equal(DaikinLocalSaveStatus.Saved, (await profiles.SaveAsync(home, owner, valid, ct)).Status);
        var woke = Stopwatch.StartNew();
        await signal.WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System, ct);
        Assert.True(woke.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Equal(DaikinLocalSaveStatus.Conflict, (await profiles.SaveAsync(home, owner, valid, ct)).Status);
        Assert.Equal(DaikinLocalSaveStatus.Saved, (await profiles.SaveAsync(home, admin, Update(1, true, 30, ("192.168.0.110", kitchen)), ct)).Status);
        var saved = (await profiles.ReadAsync(home, owner, ct))!;
        Assert.Equal(("profile", 2L, true, 30), (saved.Source, saved.Revision, saved.Enabled, saved.PollSeconds));
        Assert.Equal([new DaikinLocalDeviceView("192.168.0.110", kitchen, null, null)], saved.Devices);
        Assert.Equal(nonces, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM configuration_nonces"));
        Assert.Equal(900, await db.ExecuteScalarAsync<int>("SELECT poll_seconds FROM configuration_profiles WHERE provider='daikin-local' AND scope_id=@home", new { home }));
        var audit = (await db.QueryAsync<(string Actor, string Setting, string Action)>("""
            SELECT actor AS Actor, setting AS Setting, action AS Action FROM configuration_audit
            WHERE provider='daikin-local' AND property_id=@home ORDER BY id
            """, new { home })).ToArray();
        Assert.Equal([(owner, "enabled", "created"), (owner, "pollSeconds", "created"), (owner, "devices", "created"),
            (admin, "pollSeconds", "updated"), (admin, "devices", "updated")], audit);
        var all = await profiles.AllAsync(ct);
        Assert.Equal([home, other], all.Select(profile => profile.PropertyId).Order());

        // Import from the installation configuration: dry run, real run, unchanged rerun, explicit replacement.
        var fromConfig = new DaikinLocalConfiguration(new DaikinLocalOptions
        {
            Enabled = true, PollSeconds = 60, Devices = [new() { Host = "10.1.0.5", DeviceId = elsewhere }],
        }, false);
        var importer = new DaikinLocalProfiles(database, migrations, fromConfig, TimeProvider.System);
        // The other property already has a (disabled) profile: replacing it needs its revision, also in a dry run.
        var refused = await importer.ImportAsync(true, null, ct);
        Assert.False(refused.Succeeded);
        Assert.Contains("--replace-revision=1", refused.Status);
        var dry = await importer.ImportAsync(true, 1, ct);
        Assert.True(dry.Succeeded);
        Assert.Equal("would replace", Assert.Single(dry.Properties).Status);
        Assert.False((await importer.ImportAsync(false, null, ct)).Succeeded);
        Assert.False((await importer.ImportAsync(false, 7, ct)).Succeeded);
        var replaced = await importer.ImportAsync(false, 1, ct);
        Assert.True(replaced.Succeeded);
        Assert.Equal(("replaced", 2L), (replaced.Properties.Single().Status, replaced.Properties.Single().Revision));
        Assert.Equal("unchanged", (await importer.ImportAsync(false, null, ct)).Properties.Single().Status);
        Assert.Equal("unchanged", (await importer.ImportAsync(true, null, ct)).Properties.Single().Status);
        Assert.False((await new DaikinLocalProfiles(database, migrations, new DaikinLocalConfiguration(new DaikinLocalOptions
        {
            Enabled = true, PollSeconds = 60, Devices = [new() { Host = "8.8.8.8", DeviceId = elsewhere }],
        }, false), TimeProvider.System).ImportAsync(true, null, ct)).Succeeded);
        Assert.False((await new DaikinLocalProfiles(database, migrations, new DaikinLocalConfiguration(new DaikinLocalOptions(), false),
            TimeProvider.System).ImportAsync(true, null, ct)).Succeeded);
        await db.ExecuteAsync("DELETE FROM configuration_profiles WHERE provider='daikin-local' AND scope_id=@other", new { other });
        var created = await importer.ImportAsync(true, null, ct);
        Assert.Equal("would create", created.Properties.Single().Status);
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM configuration_profiles WHERE provider='daikin-local' AND scope_id=@other", new { other }));
        Assert.Equal("created", (await importer.ImportAsync(false, null, ct)).Properties.Single().Status);
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM configuration_audit WHERE provider='daikin-local' AND property_id=@other AND actor='system:provider-import' AND setting='devices' AND action='created'
            """, new { other }));
        await db.ExecuteAsync("DELETE FROM configuration_profiles WHERE provider='daikin-local' AND scope_id=@other", new { other });

        // The worker applies the saved profile, follows an edit at once, and stops reading when it is switched off.
        var effective = new DaikinLocalOptions();
        var handler = new Handler();
        var services = new ServiceCollection();
        services.AddSingleton(effective);
        services.AddSingleton(new DaikinLocalStatus());
        services.AddSingleton<IDaikinLocalStore>(new NameStore());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(_ =>
        {
            var http = new HttpClient(handler);
            DaikinLocalClient.Configure(http);
            return new DaikinLocalClient(http);
        });
        services.AddTransient<DaikinLocalPoller>();
        await using var provider = services.BuildServiceProvider();
        var workerProfiles = new DaikinLocalProfiles(database, migrations, configuration, TimeProvider.System, null, signal);
        using (var worker = new DaikinLocalWorker(effective, configuration, workerProfiles, signal, provider, migrations, TimeProvider.System,
            NullLogger<DaikinLocalWorker>.Instance))
        {
            await worker.StartAsync(ct);
            await Eventually(() => handler.Hosts.Contains("192.168.0.110"), ct);
            Assert.True(effective.Enabled);
            Assert.Equal(30, effective.PollSeconds);
            Assert.Equal(DaikinLocalSaveStatus.Saved, (await workerProfiles.SaveAsync(home, owner, Update(2, true, 30, ("192.168.0.112", kitchen)), ct)).Status);
            await Eventually(() => handler.Hosts.Contains("192.168.0.112"), ct);
            Assert.Equal(DaikinLocalSaveStatus.Saved, (await workerProfiles.SaveAsync(home, owner, Update(3, false, 30, ("192.168.0.112", kitchen)), ct)).Status);
            await Eventually(() => !effective.Enabled, ct);
            Assert.Empty(effective.Devices);
            await worker.StopAsync(CancellationToken.None);
        }

        // DaikinLocal:Enabled=false in the configuration wins over an enabled profile: nothing is read.
        Assert.Equal(DaikinLocalSaveStatus.Saved, (await workerProfiles.SaveAsync(home, owner, Update(4, true, 30, ("192.168.0.110", kitchen)), ct)).Status);
        var switchedOff = new DaikinLocalConfiguration(new DaikinLocalOptions(), true);
        handler.Hosts.Clear();
        effective.Apply(true, 30, [new() { Host = "192.168.0.110", DeviceId = kitchen }]);
        using (var worker = new DaikinLocalWorker(effective, switchedOff, workerProfiles, signal, provider, migrations, TimeProvider.System,
            NullLogger<DaikinLocalWorker>.Instance))
        {
            await worker.StartAsync(ct);
            await Eventually(() => !effective.Enabled, ct);
            await Task.Delay(500, ct);
            Assert.Empty(handler.Hosts);
            await worker.StopAsync(CancellationToken.None);
        }
        Assert.True((await profiles.ReadAsync(home, owner, ct))!.DisabledByInstallation is false);
        Assert.True((await new DaikinLocalProfiles(database, migrations, switchedOff, TimeProvider.System).ReadAsync(home, owner, ct))!
            .DisabledByInstallation);
    }

    private static async Task Eventually(Func<bool> condition, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(20)) Assert.Fail("The worker did not apply the change in time.");
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Answers like the unit named in the target, at any private address.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        public ConcurrentBag<string> Hosts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Hosts.Add(request.RequestUri!.Host);
            var body = request.RequestUri.AbsolutePath switch
            {
                "/common/basic_info" => "ret=OK,type=aircon,ver=4_2_303,pow=1,err=0,name=Sturgel%20Kitchen",
                "/aircon/get_control_info" => "ret=OK,pow=1,mode=4,stemp=22.0,f_rate=A",
                _ => "ret=OK,htemp=21.5,hhum=-,otemp=-,err=0,cmpfreq=999",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.ASCII, "text/plain") });
        }
    }

    private sealed class NameStore : IDaikinLocalStore
    {
        public Task<DaikinLocalTarget?> TargetAsync(long deviceId, CancellationToken ct) =>
            Task.FromResult<DaikinLocalTarget?>(new(deviceId, 1, 1, "gw-kitchen:climate", "Sturgel Kitchen", null));
        public Task SaveAsync(DaikinLocalTarget target, IReadOnlyList<Sample> samples, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ProfilesMySqlFact : FactAttribute
    {
        public ProfilesMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable, migrated homeautomation_daikin_local_profiles_test schema.";
        }
    }
}
