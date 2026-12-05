using System.Net;
using System.Net.Http.Json;
using System.Text;
using HomeAutomation.Api;
using HomeAutomation.Application;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HomeAutomation.IntegrationTests;

/// <summary>Authentication, antiforgery, the schema gate and the JSON shape of the push routes.</summary>
public sealed class WebPushApiTests(ApiTests.Host host) : IClassFixture<ApiTests.Host>
{
    private HttpClient Client(string? user, bool ready = true)
    {
        var client = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IWebPush>();
            services.AddSingleton<IWebPush, FakePush>();
            services.RemoveAll<IWebPushSchema>();
            services.AddSingleton<IWebPushSchema>(new Schema(ready));
        })).CreateClient();
        if (user is not null) client.DefaultRequestHeaders.Add("X-Test-User", user);
        return client;
    }

    [Fact]
    public async Task PushRoutesNeedASignedInUserTheTokenAndMigration031()
    {
        using var anonymous = Client(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/push/key")).StatusCode);
        using var viewer = Client("viewer");
        Assert.Contains("\"publicKey\":\"BKey\"", await viewer.GetStringAsync("/api/v1/push/key"));
        Assert.Contains("\"service\":\"fcm.googleapis.com\"", await viewer.GetStringAsync("/api/v1/push/subscriptions"));
        const string body = """{"endpoint":"https://fcm.googleapis.com/fcm/send/x","keys":{"p256dh":"BP","auth":"A"},"label":"Телефон"}""";
        using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
            Assert.Equal(HttpStatusCode.BadRequest, (await viewer.PostAsync("/api/v1/push/subscriptions", content)).StatusCode);
        var token = (await viewer.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/session/csrf")).GetProperty("token").GetString()!;
        viewer.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
            Assert.Equal(HttpStatusCode.Created, (await viewer.PostAsync("/api/v1/push/subscriptions", content)).StatusCode);
        Assert.Contains("subscribe:Телефон:https://fcm.googleapis.com/fcm/send/x", FakePush.Calls);
        Assert.Contains("\"sent\":1", await (await viewer.PostAsync("/api/v1/push/test", null)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await viewer.DeleteAsync("/api/v1/push/subscriptions/4")).StatusCode);
        using var pending = Client("viewer", ready: false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await pending.GetAsync("/api/v1/push/key")).StatusCode);
    }

    private sealed class Schema(bool ready) : IWebPushSchema
    {
        public Task<bool> ReadyAsync(CancellationToken ct) => Task.FromResult(ready);
    }

    private sealed class FakePush : IWebPush
    {
        public static readonly System.Collections.Concurrent.ConcurrentBag<string> Calls = [];
        public Task<PushKeyView> KeyAsync(CancellationToken ct) => Task.FromResult(new PushKeyView(true, "BKey"));
        public Task<IReadOnlyList<PushSubscriptionView>> SubscriptionsAsync(string user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PushSubscriptionView>>([new PushSubscriptionView(4, "Телефон", "fcm.googleapis.com", DateTimeOffset.UnixEpoch, null, null, 0)]);
        public Task<ManagementResult> SubscribeAsync(string user, PushSubscriptionRequest request, CancellationToken ct)
        {
            Calls.Add($"subscribe:{request.Label}:{request.Endpoint}");
            return Task.FromResult(ManagementResult.Done(4));
        }
        public Task<ManagementResult> RemoveAsync(string user, long subscription, CancellationToken ct) => Task.FromResult(ManagementResult.Done(subscription));
        public Task<PushTestResult> TestAsync(string user, CancellationToken ct) => Task.FromResult(new PushTestResult(1, 0, 0));
    }
}
