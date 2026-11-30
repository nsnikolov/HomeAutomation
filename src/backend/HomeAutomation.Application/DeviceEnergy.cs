namespace HomeAutomation.Application;

/// <summary>
/// Energy of one device on one property-local day, as last computed from stored telemetry.
/// </summary>
/// <param name="Source">measured (device energy counter), estimated (active power integrated over covered time) or none.</param>
/// <param name="Kwh">Energy over the covered part of the day; never extrapolated. Null when there is no usable reading.</param>
/// <param name="Status">The History energy status: measured, estimated, incomplete (coverage below 80%) or noData.</param>
/// <param name="Coverage">Covered seconds divided by the elapsed seconds of the day (0–1).</param>
public sealed record DeviceEnergyDay(long DeviceId, DateOnly Date, string Source, decimal? Kwh, string Status, double Coverage,
    int CoveredSeconds, int ElapsedSeconds, DateTimeOffset DayStart, DateTimeOffset DayEnd, DateTimeOffset ComputedAt);

/// <summary>Stored daily device energy (migration 025). Reads never compute and never call a provider.</summary>
public interface IDeviceEnergyDays
{
    /// <summary>Today's rows (property-local date) for the property's devices, or an empty map before migration 025.</summary>
    Task<IReadOnlyDictionary<long, DeviceEnergyDay>> TodayAsync(long propertyId, CancellationToken ct);
}
