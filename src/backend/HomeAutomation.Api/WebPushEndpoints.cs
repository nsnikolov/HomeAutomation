using HomeAutomation.Application;
using HomeAutomation.Infrastructure.MySql;

namespace HomeAutomation.Api;

/// <summary>
/// The signed-in user's push devices: the public key the browser subscribes with, the device list, subscribe, remove and a test message.
/// Every mutation requires the antiforgery token. Until migration 031 (with the vault and notification migrations) the routes answer 503.
/// </summary>
internal static class WebPushEndpoints
{
    public static void MapWebPush(this RouteGroupBuilder api)
    {
        var routes = api.MapGroup("/push").AddEndpointFilter(PropertyManagementEndpoints.Antiforgery).AddEndpointFilter(SchemaAsync);
        routes.MapGet("/key", (IWebPush push, CancellationToken ct) => push.KeyAsync(ct));
        routes.MapGet("/subscriptions", (HttpContext http, IWebPush push, CancellationToken ct) => push.SubscriptionsAsync(User(http), ct));
        routes.MapPost("/subscriptions", async (PushSubscriptionRequest request, HttpContext http, IWebPush push, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await push.SubscribeAsync(User(http), request, ct), created: true));
        routes.MapDelete("/subscriptions/{subscriptionId:long}", async (long subscriptionId, HttpContext http, IWebPush push, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await push.RemoveAsync(User(http), subscriptionId, ct)));
        routes.MapPost("/test", async (HttpContext http, IWebPush push, CancellationToken ct) => Results.Ok(await push.TestAsync(User(http), ct)));
    }

    private static string User(HttpContext http) => MonitoringEndpoints.UserId(http.User);

    private static async ValueTask<object?> SchemaAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var ready = await context.HttpContext.RequestServices.GetRequiredService<IWebPushSchema>().ReadyAsync(context.HttpContext.RequestAborted);
        return ready ? await next(context) : Results.Problem(statusCode: 503,
            title: "Push notifications are not available until database migration 031 is applied.",
            extensions: new Dictionary<string, object?> { ["code"] = "schemaPending" });
    }
}

internal interface IWebPushSchema
{
    Task<bool> ReadyAsync(CancellationToken ct);
}

internal sealed class WebPushSchema(Migrations migrations) : IWebPushSchema
{
    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        try { return await migrations.VerifyWebPushAsync(ct); }
        catch (MySqlConnector.MySqlException) { return false; }
    }
}

/// <summary>The push channel only after migration 031; before it a push delivery is recorded as unsupported and nothing is sent.</summary>
internal sealed class GatedPushChannel(Infrastructure.WebPush.WebPushChannel channel, IWebPushSchema schema) : INotificationChannel
{
    public string Name => channel.Name;

    public async Task<ChannelResult> DeliverAsync(NotificationMessage message, CancellationToken ct) =>
        await schema.ReadyAsync(ct) ? await channel.DeliverAsync(message, ct) : new ChannelResult("unsupported", "schemaPending");
}
