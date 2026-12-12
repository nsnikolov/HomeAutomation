using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace HomeAutomation.Api;

/// <summary>
/// Optional trusted reverse proxy (Synology DSM reverse proxy, <c>tailscale serve</c>, Caddy) in front of the container.
/// Off by default. When enabled, <c>X-Forwarded-Proto</c> and <c>X-Forwarded-For</c> are accepted only from the listed
/// proxy addresses or networks, and <c>X-Forwarded-Host</c> only when <c>PublicOrigin</c> names the host it may carry.
/// The Development-only <c>ha-dev.britishlab.org</c> rule in Program.cs is separate and unchanged.
/// </summary>
internal static class ReverseProxySettings
{
    public const string Section = "ReverseProxy";

    /// <summary>Returns null when the proxy is disabled; throws when it is enabled but not configured safely.</summary>
    public static ForwardedHeadersOptions? Create(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        if (!bool.TryParse(section["Enabled"], out var enabled) || !enabled) return null;

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor,
            ForwardLimit = 1,
            RequireHeaderSymmetry = false,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        foreach (var entry in Entries(section, "KnownProxies"))
        {
            if (!IPAddress.TryParse(entry, out var address))
                throw new InvalidOperationException($"ReverseProxy:KnownProxies contains an invalid IP address: '{entry}'.");
            options.KnownProxies.Add(address);
        }
        foreach (var entry in Entries(section, "KnownNetworks"))
        {
            if (!System.Net.IPNetwork.TryParse(entry, out var network))
                throw new InvalidOperationException($"ReverseProxy:KnownNetworks contains an invalid CIDR network: '{entry}'.");
            if (network.PrefixLength == 0)
                throw new InvalidOperationException("ReverseProxy:KnownNetworks must not trust every address (/0).");
            options.KnownIPNetworks.Add(network);
        }
        if (options.KnownProxies.Count == 0 && options.KnownIPNetworks.Count == 0)
            throw new InvalidOperationException(
                "ReverseProxy:Enabled is true but neither ReverseProxy:KnownProxies nor ReverseProxy:KnownNetworks is set.");

        var origin = section["PublicOrigin"];
        if (!string.IsNullOrWhiteSpace(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
                throw new InvalidOperationException("ReverseProxy:PublicOrigin must be an https origin such as https://ha.example.ts.net.");
            options.ForwardedHeaders |= ForwardedHeaders.XForwardedHost;
            options.AllowedHosts.Clear();
            options.AllowedHosts.Add(uri.Host); // the middleware matches X-Forwarded-Host without its port
        }
        return options;
    }

    private static IEnumerable<string> Entries(IConfigurationSection section, string key)
    {
        // Accept both "a,b" (one environment variable) and indexed children (Key__0, Key__1 or a JSON array).
        var values = new List<string>();
        if (section[key] is { } flat) values.AddRange(flat.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries));
        values.AddRange(section.GetSection(key).GetChildren().Select(child => child.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()));
        return values.Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
