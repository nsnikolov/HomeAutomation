using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;

namespace HomeAutomation.Api;

/// <summary>
/// Automation rules, run history, the property's stop and live switches and per-device automation settings. Property routes run behind the
/// membership filter (non-members get 404); the store enforces roles. Every mutation requires the antiforgery token. Until migrations 021
/// and 027 are applied the routes answer 503 and nothing else changes. No route sends a device command.
/// </summary>
internal static class AutomationEndpoints
{
    public static void MapAutomations(this RouteGroupBuilder property)
    {
        var routes = property.MapGroup("/automations").AddEndpointFilter(PropertyManagementEndpoints.Antiforgery).AddEndpointFilter(SchemaAsync);
        routes.MapGet("", async (long propertyId, HttpContext http, IAutomations automations, CancellationToken ct) =>
            await automations.OverviewAsync(User(http), propertyId, ct) is { } overview ? Results.Ok(overview) : Results.NotFound());
        routes.MapGet("/devices", async (long propertyId, HttpContext http, IAutomations automations, CancellationToken ct) =>
            await automations.TargetsAsync(User(http), propertyId, ct) is { } targets ? Results.Ok(targets) : Results.NotFound());
        routes.MapGet("/runs", async (long propertyId, long? ruleId, long? deviceId, string? result, int? limit, HttpContext http,
            IAutomations automations, CancellationToken ct) =>
        {
            AutomationResult? parsed = result switch
            {
                null or "" => null, "would_run" => AutomationResult.WouldRun, "sent" => AutomationResult.Sent, "confirmed" => AutomationResult.Confirmed,
                "failed" => AutomationResult.Failed, "skipped" => AutomationResult.Skipped, _ => (AutomationResult)(-1),
            };
            if (parsed is { } value && !Enum.IsDefined(value))
                return Results.Problem(statusCode: 400, title: "Use result would_run, sent, confirmed, failed or skipped.");
            return await automations.RunsAsync(User(http), propertyId, new AutomationRunQuery(ruleId, deviceId, parsed, limit ?? 100), ct) is { } runs
                ? Results.Ok(runs) : Results.NotFound();
        });
        routes.MapGet("/episodes", async (long propertyId, long? ruleId, int? limit, HttpContext http, IAutomations automations, CancellationToken ct) =>
            await automations.EpisodesAsync(User(http), propertyId, ruleId, limit ?? 20, ct) is { } episodes ? Results.Ok(episodes) : Results.NotFound());
        routes.MapGet("/templates", async (long propertyId, HttpContext http, IAutomations automations, CancellationToken ct) =>
            await automations.TemplatesAsync(User(http), propertyId, ct) is { } templates ? Results.Ok(templates) : Results.NotFound());
        routes.MapGet("/stats", async (long propertyId, HttpContext http, IAutomations automations, CancellationToken ct) =>
            await automations.StatsAsync(User(http), propertyId, ct) is { } stats ? Results.Ok(stats) : Results.NotFound());
        routes.MapPut("/location", async (long propertyId, AutomationLocationRequest request, HttpContext http, IAutomations automations,
            CancellationToken ct) => PropertyManagementEndpoints.Result(await automations.SetLocationAsync(User(http), propertyId, request, ct)));
        routes.MapPost("", async (long propertyId, AutomationRuleInput input, HttpContext http, IAutomations automations, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await automations.CreateAsync(User(http), propertyId, input, ct), created: true));
        routes.MapPost("/examples", async (long propertyId, HttpContext http, IAutomations automations, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await automations.CreateExamplesAsync(User(http), propertyId, ct), created: true));
        routes.MapPut("/{ruleId:long}", async (long propertyId, long ruleId, AutomationRuleInput input, HttpContext http, IAutomations automations,
            CancellationToken ct) => PropertyManagementEndpoints.Result(await automations.UpdateAsync(User(http), propertyId, ruleId, input, ct)));
        routes.MapPost("/{ruleId:long}/enabled", async (long propertyId, long ruleId, AutomationEnabledRequest request, HttpContext http,
            IAutomations automations, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await automations.SetEnabledAsync(User(http), propertyId, ruleId, request, ct)));
        routes.MapDelete("/{ruleId:long}", async (long propertyId, long ruleId, int? revision, HttpContext http, IAutomations automations,
            CancellationToken ct) => revision is null
                ? Results.Problem(statusCode: 400, title: "Send the automation revision you reviewed.")
                : PropertyManagementEndpoints.Result(await automations.DeleteAsync(User(http), propertyId, ruleId, revision.Value, ct)));
        // Emergency stop: any manager stops everything at once, simulation included; only an Owner resumes.
        routes.MapPost("/stop", async (long propertyId, HttpContext http, IAutomations automations, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await automations.StopAsync(User(http), propertyId, ct)));
        routes.MapPost("/resume", async (long propertyId, HttpContext http, IAutomations automations, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await automations.ResumeAsync(User(http), propertyId, ct)));
        routes.MapPut("/live", async (long propertyId, AutomationLiveRequest request, HttpContext http, IAutomations automations, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await automations.SetLiveAsync(User(http), propertyId, request, ct)));
        routes.MapPut("/manual-hold", async (long propertyId, AutomationHoldRequest request, HttpContext http, IAutomations automations,
            CancellationToken ct) => PropertyManagementEndpoints.Result(await automations.SetManualHoldAsync(User(http), propertyId, request, ct)));
        routes.MapPut("/devices/{deviceId:long}", async (long propertyId, long deviceId, DeviceAutomationRequest request, HttpContext http,
            IAutomations automations, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await automations.SetDeviceAsync(User(http), propertyId, deviceId, request, ct)));
    }

    private static string User(HttpContext http) => MonitoringEndpoints.UserId(http.User);

    private static async ValueTask<object?> SchemaAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var ready = await context.HttpContext.RequestServices.GetRequiredService<IAutomationSchema>().ReadyAsync(context.HttpContext.RequestAborted);
        return ready ? await next(context) : Results.Problem(statusCode: 503,
            title: "Automations are not available until database migration 027 is applied.",
            extensions: new Dictionary<string, object?> { ["code"] = "schemaPending" });
    }
}

/// <summary>Whether migrations 021 and 027 are recorded. An unreachable database counts as not ready.</summary>
internal interface IAutomationSchema
{
    Task<bool> ReadyAsync(CancellationToken ct);
}

internal sealed class AutomationSchema(Migrations migrations) : IAutomationSchema
{
    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        try { return await migrations.VerifyAutomationsAsync(ct); }
        catch (MySqlConnector.MySqlException) { return false; }
    }
}
