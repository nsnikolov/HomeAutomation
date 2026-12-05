using System.Text.Json.Serialization;
using HomeAutomation.Domain;

namespace HomeAutomation.Application;

/// <summary>
/// One dashboard tile. <see cref="Variant"/> is value, sum, valueTarget or status; <see cref="Size"/> is small (1×1), wide (2×1) or
/// large (2×2). A sum adds up all of <see cref="Parts"/> (2–8 sensors with short labels); a value-with-target tile shows
/// <see cref="SourceKey"/> and the target in its single part. Value and status tiles have no parts. <see cref="SourceKey"/> stays the
/// tile's own source for navigation and logical conversion.
/// </summary>
public sealed record DashboardValue(string Id, string SourceKey, string? Label, string ColorMode = "automatic", string? CustomColor = null,
    string? Variant = "value", string? Size = "small", DashboardTilePart[]? Parts = null)
{
    public static readonly string[] Variants = ["value", "sum", "valueTarget", "status"];
    public static readonly string[] Sizes = ["small", "wide", "large"];
    [JsonIgnore] public string TileVariant => Variant ?? "value";
    [JsonIgnore] public string TileSize => Size ?? "small";
    /// <summary>True when the tile needs migration 026: anything other than a small single-value tile.</summary>
    [JsonIgnore] public bool UsesTileSchema => TileVariant != "value" || TileSize != "small" || Parts is { Length: > 0 };
}

/// <summary>An extra sensor of a sum or value-with-target tile, with an optional short label such as “M” or “S”.</summary>
public sealed record DashboardTilePart(string SourceKey, string? Label);
public sealed record DashboardWidget(string Id, string Title, string Mode, string? NavigationSource,
    DashboardValue[] Values, int Width = 1, int MeasurementColumns = 2);
public sealed record DashboardGroup(string Id, string Title, bool Hidden, bool Collapsed, DashboardWidget[] Widgets);
public sealed record DashboardUpdate(string Revision, DashboardGroup[] Groups);

/// <summary>
/// A dashboard measurement source. Logical sources use provider "logical" and key <c>logical:{id}:{channel}:{Metric}</c>.
/// <see cref="Status"/> is null when the source resolves to one current measurement, otherwise unsupported, unassigned,
/// ambiguous or archived. <see cref="PhysicalProvider"/> names the provider of a logical source's current device.
/// </summary>
/// <param name="Availability">The device's availability (<see cref="Domain.DeviceAvailability"/>) when it is <c>Offline</c>; null otherwise.</param>
/// <param name="OfflineSince">The device's last contact before it went offline, when known.</param>
public sealed record DashboardSource(string Key, string Provider, string DeviceId, string DeviceName, string? Channel,
    Metric Metric, string? Unit, string Route, DashboardReading? Reading, string? Status = null, string? PhysicalProvider = null,
    string? Availability = null, DateTimeOffset? OfflineSince = null);

/// <summary>A proposed rebinding of one saved dashboard value from a physical to a logical source.</summary>
public sealed record LogicalBindingProposal(string ValueId, string WidgetTitle, string SourceKey, string LogicalKey, string LogicalName,
    Metric Metric);
public sealed record LogicalBindingSkip(string ValueId, string SourceKey, string Reason);
public sealed record LogicalBindingReview(string Revision, IReadOnlyList<LogicalBindingProposal> Proposals,
    IReadOnlyList<LogicalBindingSkip> Skipped);
public sealed record LogicalBindingUpdate(string Revision, string[] ValueIds);
public sealed record DashboardReading(double? Number, bool? Flag, string? Code, DateTimeOffset ObservedAt, string Provenance);
public sealed record DashboardSnapshot(string Revision, bool CanEdit, DashboardGroup[] Groups, DashboardSource[] Sources);

public enum DashboardSaveResult { Saved, Forbidden, Conflict, InvalidSource, TilesUnavailable }

public interface IMonitoringDashboard
{
    Task<bool> SchemaReadyAsync(CancellationToken ct);
    Task<DashboardSnapshot> ReadAsync(long property, string user, CancellationToken ct);
    Task<IReadOnlyList<DashboardSource>?> CatalogAsync(long property, string user, CancellationToken ct);
    Task<DashboardSaveResult> ReplaceAsync(long property, string user, DashboardUpdate update, CancellationToken ct);
    Task<LogicalBindingReview?> LogicalBindingsAsync(long property, string user, CancellationToken ct);
    Task<DashboardSaveResult> ConvertToLogicalAsync(long property, string user, LogicalBindingUpdate update, CancellationToken ct);
}

public interface IMonitoringDashboardNotifier
{
    Task ChangedAsync(long property, CancellationToken ct);
}
