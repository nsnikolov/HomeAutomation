using System.Net;
using System.Net.Sockets;

namespace HomeAutomation.Infrastructure.DaikinLocal;

/// <summary>One explicitly configured local unit: its LAN address and the existing internal device (devices.id) it reports for.</summary>
public sealed class DaikinLocalDeviceOptions
{
    public string? Host { get; set; }
    public long DeviceId { get; set; }
}

/// <summary>
/// <c>DaikinLocal</c> settings. Ordinary settings, not secrets; off by default. Only explicitly listed RFC 1918 IPv4 addresses are
/// read, and only for the listed devices: there is no discovery and no matching by name.
/// </summary>
public sealed class DaikinLocalOptions
{
    public const int MinimumPollSeconds = 15;
    public const int MaximumPollSeconds = 900;
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromMinutes(5);

    public bool Enabled { get; set; }
    public int PollSeconds { get; set; } = 60;
    public List<DaikinLocalDeviceOptions> Devices { get; set; } = [];

    /// <summary>
    /// Replaces the effective settings (the worker applies the current profiles or configuration on every pass). The unit list is swapped,
    /// never mutated, so readers that hold the previous list stay consistent.
    /// </summary>
    public void Apply(bool enabled, int pollSeconds, IReadOnlyList<DaikinLocalDeviceOptions> devices)
    {
        Devices = devices.Select(device => new DaikinLocalDeviceOptions { Host = device.Host, DeviceId = device.DeviceId }).ToList();
        PollSeconds = pollSeconds;
        Enabled = enabled;
    }

    /// <summary>How long a local reading stays current: two polls plus 30 seconds.</summary>
    public TimeSpan Freshness => TimeSpan.FromSeconds(2 * Math.Clamp(PollSeconds, MinimumPollSeconds, MaximumPollSeconds) + 30);

    /// <summary>Configuration problems; the adapter stays off while there is any.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (PollSeconds is < MinimumPollSeconds or > MaximumPollSeconds)
            problems.Add($"DaikinLocal:PollSeconds must be between {MinimumPollSeconds} and {MaximumPollSeconds}.");
        if (Devices.Count == 0) problems.Add("DaikinLocal:Devices lists no device.");
        foreach (var device in Devices)
        {
            if (!TryPrivateAddress(device.Host, out _))
                problems.Add("Every DaikinLocal:Devices Host must be a private (RFC 1918) IPv4 address such as 192.168.0.110.");
            if (device.DeviceId <= 0) problems.Add("Every DaikinLocal:Devices entry needs the internal DeviceId of an existing device.");
        }
        if (Devices.Select(device => device.Host).Distinct(StringComparer.Ordinal).Count() != Devices.Count)
            problems.Add("A DaikinLocal host is listed twice.");
        if (Devices.Select(device => device.DeviceId).Distinct().Count() != Devices.Count)
            problems.Add("A DaikinLocal DeviceId is listed twice.");
        return problems.Distinct().ToArray();
    }

    /// <summary>
    /// A dotted-quad IPv4 literal inside 10.0.0.0/8, 172.16.0.0/12 or 192.168.0.0/16. Host names (which could resolve anywhere),
    /// ports, other spellings of an address and public, loopback or link-local addresses are refused.
    /// </summary>
    public static bool TryPrivateAddress(string? host, out IPAddress address)
    {
        address = IPAddress.None;
        if (host is null || host.Length > 15 || !IPAddress.TryParse(host, out var parsed) ||
            parsed.AddressFamily != AddressFamily.InterNetwork || parsed.ToString() != host) return false;
        var bytes = parsed.GetAddressBytes();
        var isPrivate = bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168;
        if (isPrivate) address = parsed;
        return isPrivate;
    }
}
