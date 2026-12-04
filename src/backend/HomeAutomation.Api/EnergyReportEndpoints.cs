using System.Globalization;
using HomeAutomation.Application;
using HomeAutomation.Infrastructure.MySql;

namespace HomeAutomation.Api;

/// <summary>
/// The energy report: a day or a Monday-to-Sunday week of totals with cost, and the report settings (Owner and Admin). Property routes run
/// behind the membership filter; every mutation requires the antiforgery token. Until migration 030 (with 017 and 021) the routes answer 503.
/// </summary>
internal static class EnergyReportEndpoints
{
    public static void MapEnergyReport(this RouteGroupBuilder property)
    {
        var routes = property.MapGroup("/energy-report").AddEndpointFilter(PropertyManagementEndpoints.Antiforgery).AddEndpointFilter(SchemaAsync);
        routes.MapGet("", async (long propertyId, string? period, string? date, HttpContext http, IEnergyReports reports, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (period is not (null or "day" or "week")) return Results.Problem(statusCode: 400, title: "Use period day or week.");
            DateOnly day;
            if (date is null) day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                return Results.Problem(statusCode: 400, title: "Send the date as yyyy-MM-dd.");
            return await reports.ReportAsync(MonitoringEndpoints.UserId(http.User), propertyId, period ?? "day", day, ct) is { } report
                ? Results.Ok(report) : Results.NotFound();
        });
        routes.MapPut("/settings", async (long propertyId, EnergyReportSettings settings, HttpContext http, IEnergyReports reports, CancellationToken ct) =>
            PropertyManagementEndpoints.Result(await reports.SaveSettingsAsync(MonitoringEndpoints.UserId(http.User), propertyId, settings, ct)));
    }

    private static async ValueTask<object?> SchemaAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var ready = await context.HttpContext.RequestServices.GetRequiredService<IEnergyReportSchema>().ReadyAsync(context.HttpContext.RequestAborted);
        return ready ? await next(context) : Results.Problem(statusCode: 503,
            title: "The energy report is not available until database migration 030 is applied.",
            extensions: new Dictionary<string, object?> { ["code"] = "schemaPending" });
    }
}

/// <summary>Whether migrations 017, 021 and 030 are recorded. An unreachable database counts as not ready.</summary>
internal interface IEnergyReportSchema
{
    Task<bool> ReadyAsync(CancellationToken ct);
}

internal sealed class EnergyReportSchema(Migrations migrations) : IEnergyReportSchema
{
    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        try { return await migrations.VerifyEnergyReportAsync(ct); }
        catch (MySqlConnector.MySqlException) { return false; }
    }
}
