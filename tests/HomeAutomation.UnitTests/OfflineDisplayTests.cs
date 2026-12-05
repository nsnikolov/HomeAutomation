using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.MySql;

namespace HomeAutomation.UnitTests;

/// <summary>
/// Overnight 1: an offline device is shown offline everywhere. ONECTA keeps the cached values of a disconnected unit with the
/// snapshot time, so for Daikin an Offline report at the same time as the readings means Offline (Growatt keeps its exception).
/// </summary>
public sealed class OfflineDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 20, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(35);

    [Fact]
    public void OnectaOfflineReportOutweighsCachedValuesOfTheSameSnapshot()
    {
        var snapshot = Now.AddMinutes(-2);
        Assert.Equal(Availability.Offline,
            DeviceAvailability.Evaluate(Connectivity.Offline, snapshot, snapshot, Now, Window, cachedWhenOffline: true).State);
        // Growatt: its `lost` flag travels with genuinely new readings, so equal times still mean Online.
        Assert.Equal(Availability.Online, DeviceAvailability.Evaluate(Connectivity.Offline, snapshot, snapshot, Now, Window).State);
        // A newer reading (the local Daikin adapter) shows the unit is reachable again.
        Assert.Equal(Availability.Online,
            DeviceAvailability.Evaluate(Connectivity.Offline, snapshot, Now.AddSeconds(-20), Now, Window, cachedWhenOffline: true).State);
        Assert.True(DeviceAvailability.CachesValuesWhenOffline("daikin"));
        Assert.False(DeviceAvailability.CachesValuesWhenOffline("growatt"));
        Assert.False(DeviceAvailability.CachesValuesWhenOffline("ewelink"));
    }

    [Fact]
    public void DashboardSourcesOfAnOfflineDeviceCarryItsAvailabilityAndLastContact()
    {
        var snapshot = Now.AddMinutes(-2);
        var contact = new DateTime(2026, 12, 5, 7, 15, 0, DateTimeKind.Utc);
        PhysicalSource Make(string provider, long device, string metric) => new(new DashboardSource($"{provider}:{device}:{metric}", provider,
            device.ToString(), "Device " + device, null, Enum.Parse<Metric>(metric), "°C", "/", new DashboardReading(21, null, null, snapshot, "provider")),
            device, device * 10);
        var sources = new List<PhysicalSource> { Make("daikin", 1, "Temperature"), Make("daikin", 1, "TargetTemperature"),
            Make("growatt", 2, "Temperature"), Make("daikin", 3, "Temperature") };
        var states = new Dictionary<long, DashboardSources.DeviceStateRow>
        {
            [1] = new(1, "Offline", snapshot.UtcDateTime, contact),
            [2] = new(2, "Offline", snapshot.UtcDateTime, contact),
            [3] = new(3, "Online", snapshot.UtcDateTime, snapshot.UtcDateTime),
        };
        var marked = DashboardSources.WithAvailability(sources, states, TelemetryHoldPolicy.Defaults(), Now);
        Assert.All(marked.Where(item => item.DeviceId == 1), item =>
        {
            Assert.Equal("Offline", item.Source.Availability);
            Assert.Equal(new DateTimeOffset(contact), item.Source.OfflineSince);
        });
        Assert.Null(marked.Single(item => item.DeviceId == 2).Source.Availability);
        Assert.Null(marked.Single(item => item.DeviceId == 3).Source.Availability);
    }
}
