using HomeAutomation.Application;
using Microsoft.AspNetCore.Antiforgery;
using MySqlConnector;

namespace HomeAutomation.Api;

internal static class MonitoringDashboardEndpoints
{
    public static void MapDashboard(this RouteGroupBuilder property)
    {
        var dashboard = property.MapGroup("/dashboard").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (!HttpMethods.IsGet(http.Request.Method))
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            }
            var stage = "checking the migration ledger";
            try
            {
                if (!await http.RequestServices.GetRequiredService<IMonitoringDashboard>().SchemaReadyAsync(http.RequestAborted))
                    return Results.Problem(statusCode: 503, title: "The dashboard migration history is incomplete.",
                        detail: "Ask a database administrator to check the dashboard migration records.");
                stage = "reading dashboard data";
                return await next(context);
            }
            catch (MySqlException failure) when (HttpMethods.IsGet(http.Request.Method) && !http.RequestAborted.IsCancellationRequested)
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(MonitoringDashboardEndpoints))
                    .LogError("MySQL failed while {Stage} ({ErrorCode}, SQL state {SqlState}).",
                        stage, failure.ErrorCode, failure.SqlState);
                return Results.Problem(statusCode: 503, title: "Dashboard storage is unavailable.",
                    detail: "The dashboard could not read its database. Check the backend log for the MySQL error.");
            }
        });
        dashboard.MapGet("", (long propertyId, HttpContext http, IMonitoringDashboard store, CancellationToken ct) =>
            store.ReadAsync(propertyId, MonitoringEndpoints.UserId(http.User), ct));
        dashboard.MapGet("/sources", async (long propertyId, HttpContext http, IMonitoringDashboard store, CancellationToken ct) =>
            await store.CatalogAsync(propertyId, MonitoringEndpoints.UserId(http.User), ct) is { } sources
                ? Results.Ok(sources) : Results.Forbid());
        dashboard.MapGet("/logical-bindings", async (long propertyId, HttpContext http, IMonitoringDashboard store, CancellationToken ct) =>
            await store.LogicalBindingsAsync(propertyId, MonitoringEndpoints.UserId(http.User), ct) is { } review
                ? Results.Ok(review) : Results.Forbid());
        dashboard.MapPost("/logical-bindings", async (long propertyId, HttpContext http, LogicalBindingUpdate update,
            IMonitoringDashboard store, IMonitoringDashboardNotifier notifier, CancellationToken ct) =>
        {
            if (update.Revision is not { Length: 64 } || update.ValueIds is not { Length: >= 1 and <= 512 })
                return Invalid("Select up to 512 measurements from the current dashboard revision.");
            var result = await store.ConvertToLogicalAsync(propertyId, MonitoringEndpoints.UserId(http.User), update, ct);
            if (result == DashboardSaveResult.Saved) await notifier.ChangedAsync(propertyId, ct);
            return result switch
            {
                DashboardSaveResult.Saved => Results.NoContent(),
                DashboardSaveResult.Conflict => Results.Conflict(),
                DashboardSaveResult.InvalidSource => Invalid("A selected measurement can no longer be converted. Review the proposals again."),
                _ => Results.Forbid()
            };
        });
        dashboard.MapPut("", async (long propertyId, HttpContext http, DashboardUpdate update,
            IMonitoringDashboard store, IMonitoringDashboardNotifier notifier, CancellationToken ct) =>
        {
            if (ValidationError(update) is { } error) return Invalid(error);
            DashboardSaveResult result;
            try
            {
                result = await store.ReplaceAsync(propertyId, MonitoringEndpoints.UserId(http.User), update, ct);
            }
            catch (MySqlException failure) when (failure.ErrorCode is MySqlErrorCode.TableAccessDenied or MySqlErrorCode.ColumnAccessDenied)
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(MonitoringDashboardEndpoints))
                    .LogWarning("Dashboard save for property {PropertyId} was denied by MySQL ({ErrorCode}).", propertyId, failure.ErrorCode);
                return Results.Problem(statusCode: 503, title: "Dashboard storage permissions are incomplete.",
                    detail: "Ask a database administrator to verify the dashboard table permissions, then retry.");
            }
            // Other open browsers of this property reload the layout (a new order from Arrange mode, or an editor save).
            if (result == DashboardSaveResult.Saved) await notifier.ChangedAsync(propertyId, ct);
            return result switch
            {
                DashboardSaveResult.Saved => Results.NoContent(),
                DashboardSaveResult.Conflict => Results.Conflict(),
                DashboardSaveResult.InvalidSource => Invalid("A selected measurement is no longer available for this property. Choose another source."),
                DashboardSaveResult.TilesUnavailable => Results.Problem(statusCode: 503, title: "Dashboard tile settings are not available yet.",
                    detail: "Tile types, sizes and extra sensors need database migration 026. Small single-value tiles can still be saved."),
                _ => Results.Forbid()
            };
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(262_144));
    }

    private static IResult Invalid(string detail) =>
        Results.Problem(statusCode: 400, title: "Invalid dashboard configuration.", detail: detail);

    private static string? ValidationError(DashboardUpdate update)
    {
        if (update.Revision is not { Length: 64 } || !update.Revision.All(char.IsAsciiHexDigit))
            return "The layout revision is missing or invalid. Open the current dashboard before saving.";
        if (update.Groups is not { Length: <= 24 }) return "Provide a list of up to 24 dashboard groups.";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var valueCount = 0;
        foreach (var group in update.Groups)
        {
            if (group is null || !Id(group.Id)) return "Each group, widget and measurement must have a unique valid ID.";
            if (!Title(group.Title)) return "Enter a group title of 1 to 96 characters without control characters.";
            if (group.Widgets is not { Length: <= 24 }) return "Provide a list of up to 24 widgets per group.";
            foreach (var widget in group.Widgets)
            {
                if (widget is null || !Id(widget.Id)) return "Each group, widget and measurement must have a unique valid ID.";
                if (!Title(widget.Title)) return "Enter a widget title of 1 to 96 characters without control characters.";
                if (widget.Mode is not ("compact" or "detailed")) return "Choose Compact or Detailed display for each widget.";
                if (widget.Width is < 1 or > 4 || widget.MeasurementColumns is < 1 or > 4)
                    return "Choose 1 to 4 columns for widget width and measurement layout.";
                if (widget.Values is not { Length: >= 1 and <= 16 }) return "Choose 1 to 16 measurements per widget.";
                valueCount += widget.Values.Length;
                if (valueCount > 512) return "A dashboard can contain up to 512 measurements.";
                foreach (var value in widget.Values)
                {
                    if (value is null || !Id(value.Id)) return "Each group, widget and measurement must have a unique valid ID.";
                    if (value.SourceKey is not { Length: >= 1 and <= 192 } ||
                        value.SourceKey.Any(c => !char.IsAscii(c) || char.IsControl(c))) return "Choose a valid source for each measurement.";
                    if (value.Label is not null && !Title(value.Label))
                        return "Custom measurement labels must contain 1 to 96 characters without control characters.";
                    if (!ValidColor(value))
                        return "Choose automatic coloring or a hexadecimal color with at least 4.5:1 contrast against the measurement tile.";
                    if (TileError(value) is { } tileError) return tileError;
                }
                if (widget.NavigationSource is not null && !widget.Values.Any(value => value.SourceKey == widget.NavigationSource))
                    return "Choose a navigation destination from the widget's own measurements.";
            }
        }
        return null;

        bool Id(string? id) => Guid.TryParseExact(id, "D", out var guid) && id == guid.ToString("D") && ids.Add(id);
        static bool Title(string? title) => title is { Length: <= 96 } && !string.IsNullOrWhiteSpace(title) &&
            !title.Any(char.IsControl);
    }

    /// <summary>Variant, size and extra sensors of one tile: sums take 2–8 distinct sensors, value-with-target tiles one target.</summary>
    private static string? TileError(DashboardValue value)
    {
        if (!DashboardValue.Variants.Contains(value.TileVariant)) return "Choose value, sum, value with target or status for each tile.";
        if (!DashboardValue.Sizes.Contains(value.TileSize)) return "Choose a small, wide or large size for each tile.";
        var parts = value.Parts ?? [];
        if (parts.Any(part => part is null || part.SourceKey is not { Length: >= 1 and <= 192 } ||
            part.SourceKey.Any(c => !char.IsAscii(c) || char.IsControl(c)))) return "Choose a valid source for each tile sensor.";
        if (parts.Any(part => part.Label is not null && (part.Label.Length > 24 || string.IsNullOrWhiteSpace(part.Label) || part.Label.Any(char.IsControl))))
            return "Short sensor labels must contain 1 to 24 characters without control characters.";
        return value.TileVariant switch
        {
            "sum" when parts.Length is < 2 or > 8 => "A sum tile needs 2 to 8 sensors.",
            "sum" when parts.Select(part => part.SourceKey).Distinct(StringComparer.Ordinal).Count() != parts.Length =>
                "Each sensor of a sum tile can be added once.",
            "valueTarget" when parts.Length != 1 => "A value-with-target tile needs exactly one target sensor.",
            "value" or "status" when parts.Length != 0 => "Only sum and value-with-target tiles take extra sensors.",
            _ => null,
        };
    }

    private static bool ValidColor(DashboardValue value)
    {
        if (value.ColorMode == "automatic") return value.CustomColor is null;
        if (value.ColorMode != "fixed" || value.CustomColor is not { Length: 7 } color ||
            color[0] != '#' || !color[1..].All(char.IsAsciiHexDigit)) return false;
        var rgb = Convert.ToInt32(color[1..], 16);
        var luminance = 0.2126 * Linear(rgb >> 16) + 0.7152 * Linear((rgb >> 8) & 255) + 0.0722 * Linear(rgb & 255);
        var background = Linear(244);
        return (Math.Max(background, luminance) + 0.05) / (Math.Min(background, luminance) + 0.05) >= 4.5;

        static double Linear(int value)
        {
            var channel = value / 255.0;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }
    }
}
