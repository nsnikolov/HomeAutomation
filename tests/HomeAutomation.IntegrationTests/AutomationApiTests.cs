using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HomeAutomation.Api;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HomeAutomation.IntegrationTests;

/// <summary>Routing, antiforgery, the membership filter, the schema gate, JSON shape and status mapping of the automation routes.</summary>
public sealed class AutomationApiTests(ApiTests.Host host) : IClassFixture<ApiTests.Host>
{
    private HttpClient Client(string? user, bool ready = true)
    {
        var client = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAutomations>();
            services.AddSingleton<IAutomations, FakeAutomations>();
            services.RemoveAll<IAutomationSchema>();
            services.AddSingleton<IAutomationSchema>(new Schema(ready));
        })).CreateClient();
        if (user is not null) client.DefaultRequestHeaders.Add("X-Test-User", user);
        return client;
    }

    [Fact]
    public async Task RoutesNeedAuthenticationMembershipAndMigration027()
    {
        using var anonymous = Client(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/properties/1/automations")).StatusCode);
        using var viewer = Client("viewer");
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/v1/properties/1/automations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/v1/properties/2/automations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/v1/properties/1/automations/runs?result=would_run&ruleId=3")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync("/api/v1/properties/1/automations/runs?result=done")).StatusCode);
        Assert.Contains("query:WouldRun:3", FakeAutomations.Calls);
        var episodes = await viewer.GetStringAsync("/api/v1/properties/1/automations/episodes?ruleId=3&limit=5");
        Assert.Contains("episodes:3:5", FakeAutomations.Calls);
        Assert.Contains("\"restore\":\"restorePrevious\"", episodes);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/v1/properties/1/automations/templates")).StatusCode);
        var stats = await viewer.GetStringAsync("/api/v1/properties/1/automations/stats");
        Assert.Contains("\"estimatedKwh\":3", stats);
        using var pending = Client("viewer", ready: false);
        using var unavailable = await pending.GetAsync("/api/v1/properties/1/automations");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Contains("schemaPending", await unavailable.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await pending.GetAsync("/api/v1/properties/1/rooms")).StatusCode);
    }

    [Fact]
    public async Task MutationsNeedTheAntiforgeryTokenAndReadTheBrowserJson()
    {
        using var editor = Client("dashboard-editor");
        // The exact JSON the browser sends: camelCase enums and weekday names.
        const string body = """
            {"name":"Morning","enabled":false,"mode":"simulate","trigger":{"kind":"schedule","schedule":{"time":"07:05","days":["monday","saturday"]}},
             "actions":[{"deviceId":7,"operation":"power","value":"off"}],"cooldownMinutes":30,"maxRunsPerHour":4,"priority":0}
            """;
        StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PostAsync("/api/v1/properties/1/automations", Json(body))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PostAsync("/api/v1/properties/1/automations/stop", null)).StatusCode);
        Assert.DoesNotContain(FakeAutomations.Calls, call => call.StartsWith("create:", StringComparison.Ordinal) || call == "stop");
        var token = await editor.GetFromJsonAsync<JsonElement>("/api/v1/session/csrf");
        editor.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.Created, (await editor.PostAsync("/api/v1/properties/1/automations", Json(body))).StatusCode);
        Assert.Contains("create:Morning:Schedule:07:05:Monday,Saturday:7:power:off:Simulate", FakeAutomations.Calls);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync("/api/v1/properties/1/automations",
            Json(body.Replace("Morning", "forbidden", StringComparison.Ordinal)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.PostAsync("/api/v1/properties/1/automations/stop", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync("/api/v1/properties/1/automations/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PutAsync("/api/v1/properties/1/automations/live", Json("""{"live":true}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsync("/api/v1/properties/1/automations/live", Json("""{"live":true,"confirmed":true}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsync("/api/v1/properties/1/automations/devices/7",
            Json("""{"allowAutomation":true,"confirmed":true}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.DeleteAsync("/api/v1/properties/1/automations/3")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.DeleteAsync("/api/v1/properties/1/automations/3?revision=2")).StatusCode);
        Assert.Contains("device:7:True:True", FakeAutomations.Calls);
        Assert.Contains("live:True:True", FakeAutomations.Calls);
        // The overview serializes modes, trigger kinds and results as the browser expects.
        var overview = await editor.GetStringAsync("/api/v1/properties/1/automations");
        Assert.Contains("\"mode\":\"simulate\"", overview);
        Assert.Contains("\"kind\":\"incident\"", overview);
        Assert.Contains("\"incidentEdge\":\"opened\"", overview);
    }

    private sealed class Schema(bool ready) : IAutomationSchema
    {
        public Task<bool> ReadyAsync(CancellationToken ct) => Task.FromResult(ready);
    }

    private sealed class FakeAutomations : IAutomations
    {
        public static readonly ConcurrentBag<string> Calls = [];
        private static readonly AutomationRuleView Rule = new(3, 1, "Outage", null, false, AutomationMode.Simulate, AutomationMode.Simulate,
            new AutomationTrigger(AutomationTriggerKind.Incident, IncidentFamily: "grid.outage", IncidentEdge: IncidentEdge.Opened),
            [new AutomationAction(7, AutomationOperations.Power, "off")], 10, 4, 50, null, 2, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            new AutomationRuleStatus(RulePhase.Inactive, Truth.Unknown, null, null), []);

        public Task<AutomationOverview?> OverviewAsync(string user, long property, CancellationToken ct) =>
            Task.FromResult<AutomationOverview?>(new(true, false, new(false, false, null, 60), [Rule], []));
        public Task<IReadOnlyList<AutomationTarget>?> TargetsAsync(string user, long property, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AutomationTarget>?>([]);
        public Task<IReadOnlyList<AutomationRunView>?> RunsAsync(string user, long property, AutomationRunQuery query, CancellationToken ct)
        {
            Calls.Add($"query:{query.Result}:{query.RuleId}");
            return Task.FromResult<IReadOnlyList<AutomationRunView>?>([]);
        }
        public Task<IReadOnlyList<AutomationEpisodeView>?> EpisodesAsync(string user, long property, long? rule, int limit, CancellationToken ct)
        {
            Calls.Add($"episodes:{rule}:{limit}");
            return Task.FromResult<IReadOnlyList<AutomationEpisodeView>?>([new AutomationEpisodeView(5, 3, "Отпадане на мрежата", AutomationMode.Simulate,
                "active", DateTimeOffset.UnixEpoch, null, null, null, 0, "стабилна мрежа", 300,
                [new AutomationEpisodeEntry(7, "Boiler", "power", 0, "on", "off", DateTimeOffset.UnixEpoch, RestoreMode.RestorePrevious, null, "applied",
                    null, 0, null, null)])]);
        }
        public Task<IReadOnlyList<AutomationRuleInput>?> TemplatesAsync(string user, long property, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AutomationRuleInput>?>([]);
        public Task<IReadOnlyList<AutomationRuleStats>?> StatsAsync(string user, long property, CancellationToken ct)
        {
            Calls.Add("stats");
            var period = new AutomationStatsPeriod(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), 2, 1.5, 3);
            return Task.FromResult<IReadOnlyList<AutomationRuleStats>?>([new AutomationRuleStats(4, "Излишък", "solar-surplus-episode",
                AutomationMode.Simulate, period, period)]);
        }
        public Task<ManagementResult> SetLocationAsync(string user, long property, AutomationLocationRequest request, CancellationToken ct)
        {
            Calls.Add($"location:{request.Latitude}:{request.Longitude}");
            return Task.FromResult(ManagementResult.Done(property));
        }
        public Task<ManagementResult> CreateAsync(string user, long property, AutomationRuleInput input, CancellationToken ct)
        {
            if (input.Name == "forbidden") return Task.FromResult(ManagementResult.Fail(ManagementStatus.Forbidden, "Only managers."));
            var action = input.Actions[0];
            Calls.Add($"create:{input.Name}:{input.Trigger.Kind}:{input.Trigger.Schedule!.Time}:{string.Join(",", input.Trigger.Schedule.Days)}:" +
                $"{action.DeviceId}:{action.Operation}:{action.Value}:{input.Mode}");
            return Task.FromResult(ManagementResult.Done(11));
        }
        public Task<ManagementResult> UpdateAsync(string user, long property, long rule, AutomationRuleInput input, CancellationToken ct) =>
            Task.FromResult(ManagementResult.Done(rule));
        public Task<ManagementResult> SetEnabledAsync(string user, long property, long rule, AutomationEnabledRequest request, CancellationToken ct) =>
            Task.FromResult(ManagementResult.Done(rule));
        public Task<ManagementResult> DeleteAsync(string user, long property, long rule, int expectedRevision, CancellationToken ct) =>
            Task.FromResult(ManagementResult.Done(rule));
        public Task<ManagementResult> CreateExamplesAsync(string user, long property, CancellationToken ct) => Task.FromResult(ManagementResult.Done(1));
        public Task<ManagementResult> StopAsync(string user, long property, CancellationToken ct)
        {
            Calls.Add("stop");
            return Task.FromResult(ManagementResult.Done(property));
        }
        public Task<ManagementResult> ResumeAsync(string user, long property, CancellationToken ct) =>
            Task.FromResult(ManagementResult.Fail(ManagementStatus.Forbidden, "Only a property Owner can resume automations."));
        public Task<ManagementResult> SetLiveAsync(string user, long property, AutomationLiveRequest request, CancellationToken ct)
        {
            if (request.Live && !request.Confirmed) return Task.FromResult(ManagementResult.Fail(ManagementStatus.Invalid, "Confirm."));
            Calls.Add($"live:{request.Live}:{request.Confirmed}");
            return Task.FromResult(ManagementResult.Done(property));
        }
        public Task<ManagementResult> SetManualHoldAsync(string user, long property, AutomationHoldRequest request, CancellationToken ct) =>
            Task.FromResult(ManagementResult.Done(property));
        public Task<ManagementResult> SetDeviceAsync(string user, long property, long device, DeviceAutomationRequest request, CancellationToken ct)
        {
            Calls.Add($"device:{device}:{request.AllowAutomation}:{request.Confirmed}");
            return Task.FromResult(ManagementResult.Done(device));
        }
    }
}
