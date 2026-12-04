using System.Net;
using System.Net.Http.Json;
using System.Text;
using HomeAutomation.Api;
using HomeAutomation.Application;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HomeAutomation.IntegrationTests;

/// <summary>Routing, membership, the schema gate, query validation, antiforgery and JSON shape of the energy report routes.</summary>
public sealed class EnergyReportApiTests(ApiTests.Host host) : IClassFixture<ApiTests.Host>
{
    private HttpClient Client(string? user, bool ready = true)
    {
        var client = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEnergyReports>();
            services.AddSingleton<IEnergyReports, FakeReports>();
            services.RemoveAll<IEnergyReportSchema>();
            services.AddSingleton<IEnergyReportSchema>(new Schema(ready));
        })).CreateClient();
        if (user is not null) client.DefaultRequestHeaders.Add("X-Test-User", user);
        return client;
    }

    [Fact]
    public async Task ReportsNeedMembershipAValidQueryAndMigration030()
    {
        using var anonymous = Client(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/properties/1/energy-report")).StatusCode);
        using var viewer = Client("viewer");
        var week = await viewer.GetStringAsync("/api/v1/properties/1/energy-report?period=week&date=2026-12-02");
        Assert.Contains("week:2026-12-02", FakeReports.Calls);
        Assert.Contains("\"source\":\"estimated\"", week);
        Assert.Contains("\"importCost\":0.3", week);
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync("/api/v1/properties/1/energy-report?period=month")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync("/api/v1/properties/1/energy-report?date=02.12.2026")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/v1/properties/2/energy-report")).StatusCode);
        using var pending = Client("viewer", ready: false);
        using var unavailable = await pending.GetAsync("/api/v1/properties/1/energy-report");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Contains("schemaPending", await unavailable.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SettingsNeedTheAntiforgeryToken()
    {
        using var editor = Client("dashboard-editor");
        using var content = new StringContent("""{"gridPricePerKwh":0.25,"dailyEnabled":true,"dailyTime":"08:00","weeklyEnabled":true,"weeklyDay":1,"weeklyTime":"08:00"}""",
            Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.PutAsync("/api/v1/properties/1/energy-report/settings", content)).StatusCode);
        var token = (await editor.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/session/csrf")).GetProperty("token").GetString()!;
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/properties/1/energy-report/settings")
        {
            Content = new StringContent("""{"gridPricePerKwh":0.25,"dailyEnabled":true,"dailyTime":"08:00","weeklyEnabled":false,"weeklyDay":1,"weeklyTime":"08:00"}""",
                Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        Assert.Equal(HttpStatusCode.OK, (await editor.SendAsync(request)).StatusCode);
        Assert.Contains("settings:0.25:False", FakeReports.Calls);
    }

    private sealed class Schema(bool ready) : IEnergyReportSchema
    {
        public Task<bool> ReadyAsync(CancellationToken ct) => Task.FromResult(ready);
    }

    private sealed class FakeReports : IEnergyReports
    {
        public static readonly System.Collections.Concurrent.ConcurrentBag<string> Calls = [];

        public Task<EnergyReportView?> ReportAsync(string user, long property, string period, DateOnly date, CancellationToken ct)
        {
            Calls.Add($"{period}:{date:yyyy-MM-dd}");
            var now = DateTimeOffset.UnixEpoch;
            var day = new EnergyDay(date, now, now, true, new(17, "measured"), new(11, "measured"), new(1.2, "estimated", 0.98), EnergyAmount.None,
                new(3.5, "measured"), [], 0.891, null, null, false, now);
            return Task.FromResult<EnergyReportView?>(new EnergyReportView(period, date, date, [day], day, new EnergyCost(0.25m, "EUR", 0.30m, 2.45m), true,
                new EnergyReportSettings(0.25m), "Europe/Sofia"));
        }

        public Task<ManagementResult> SaveSettingsAsync(string user, long property, EnergyReportSettings settings, CancellationToken ct)
        {
            Calls.Add($"settings:{settings.GridPricePerKwh}:{settings.WeeklyEnabled}");
            return Task.FromResult(ManagementResult.Done(property));
        }
    }
}
