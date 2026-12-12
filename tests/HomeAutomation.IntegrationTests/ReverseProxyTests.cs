using System.Net;
using HomeAutomation.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace HomeAutomation.IntegrationTests;

public sealed class ReverseProxyTests(ApiTests.Host host) : IClassFixture<ApiTests.Host>
{
    private const string ContainerGateway = "172.30.80.1";

    [Theory]
    // Trusted proxy (exact address or network): the forwarded scheme makes the antiforgery cookie Secure.
    [InlineData(ContainerGateway, true)]
    [InlineData("172.30.80.7", true)]
    // Any other peer: the header is ignored and the request stays http.
    [InlineData("192.0.2.20", false)]
    [InlineData("127.0.0.1", false)]
    public async Task EnabledProxyAcceptsTheForwardedSchemeOnlyFromKnownAddresses(string peer, bool secure)
    {
        using var proxied = Proxied(new()
        {
            ["ReverseProxy:Enabled"] = "true",
            ["ReverseProxy:KnownProxies"] = ContainerGateway,
            ["ReverseProxy:KnownNetworks:0"] = "172.30.80.0/28",
        });

        var response = await Csrf(proxied.Server, peer, "nas.internal:8080");

        Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        Assert.Equal(secure, response.Request.IsHttps);
        var cookie = Assert.Single(response.Response.Headers.SetCookie)!;
        Assert.Equal(secure, cookie.Contains("; secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DisabledProxyIgnoresForwardedHeadersAsBefore()
    {
        using var proxied = Proxied(new() { ["ReverseProxy:Enabled"] = "false", ["ReverseProxy:KnownProxies"] = ContainerGateway });

        var response = await Csrf(proxied.Server, ContainerGateway, "nas.internal:8080");

        Assert.False(response.Request.IsHttps);
        Assert.DoesNotContain("; secure", Assert.Single(response.Response.Headers.SetCookie)!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PublicOriginAllowsOnlyItsOwnForwardedHost()
    {
        using var proxied = Proxied(new()
        {
            ["ReverseProxy:Enabled"] = "true",
            ["ReverseProxy:KnownProxies"] = ContainerGateway,
            ["ReverseProxy:PublicOrigin"] = "https://ha.example.ts.net",
        });

        var accepted = await Csrf(proxied.Server, ContainerGateway, "127.0.0.1:8080", "ha.example.ts.net");
        Assert.True(accepted.Request.IsHttps);
        Assert.Equal("ha.example.ts.net", accepted.Request.Host.Value);

        var foreign = await Csrf(proxied.Server, ContainerGateway, "127.0.0.1:8080", "attacker.example");
        Assert.Equal("127.0.0.1:8080", foreign.Request.Host.Value);

        var untrusted = await Csrf(proxied.Server, "192.0.2.20", "127.0.0.1:8080", "ha.example.ts.net");
        Assert.False(untrusted.Request.IsHttps);
        Assert.Equal("127.0.0.1:8080", untrusted.Request.Host.Value);
    }

    [Fact]
    public void WithoutPublicOriginTheForwardedHostIsNeverAccepted()
    {
        var options = ReverseProxySettings.Create(Configuration(new()
        {
            ["ReverseProxy:Enabled"] = "true", ["ReverseProxy:KnownProxies"] = $"{ContainerGateway}, 10.0.0.2",
        }))!;

        Assert.False(options.ForwardedHeaders.HasFlag(Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedHost));
        Assert.Equal(1, options.ForwardLimit);
        Assert.Equal(2, options.KnownProxies.Count);
        Assert.Empty(options.KnownIPNetworks);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("false", ContainerGateway, null, null)]
    public void DisabledOrMissingSettingsLeaveTheProxyOff(string? enabled, string? proxies, string? networks, string? origin) =>
        Assert.Null(ReverseProxySettings.Create(Configuration(Settings(enabled, proxies, networks, origin))));

    [Theory]
    [InlineData(null, null, null)]                                     // enabled without any trusted address
    [InlineData("not-an-ip", null, null)]
    [InlineData(null, "10.0.0.0/33", null)]
    [InlineData(null, "0.0.0.0/0", null)]                              // trusting everyone is refused
    [InlineData(ContainerGateway, null, "http://ha.example.ts.net")]   // public origin must be https
    [InlineData(ContainerGateway, null, "https://ha.example.ts.net/app")]
    public void EnabledButUnsafeSettingsFailAtStartup(string? proxies, string? networks, string? origin) =>
        Assert.Throws<InvalidOperationException>(() =>
            ReverseProxySettings.Create(Configuration(Settings("true", proxies, networks, origin))));

    private WebApplicationFactoryHandle Proxied(Dictionary<string, string?> settings) =>
        new(host.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            // Host filtering runs before forwarded headers, so the deployment lists the hosts the proxy sends.
            settings["AllowedHosts"] = "nas.internal;127.0.0.1;ha.example.ts.net";
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
        }));

    private static Task<HttpContext> Csrf(TestServer server, string peer, string authority, string? forwardedHost = null) =>
        server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            context.Request.Scheme = "http";
            context.Request.Host = new HostString(authority);
            context.Request.Path = "/api/v1/session/csrf";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
            context.Request.Headers["X-Forwarded-For"] = "100.64.0.9";
            if (forwardedHost is not null) context.Request.Headers["X-Forwarded-Host"] = forwardedHost;
        });

    private static Dictionary<string, string?> Settings(string? enabled, string? proxies, string? networks, string? origin) => new()
    {
        ["ReverseProxy:Enabled"] = enabled, ["ReverseProxy:KnownProxies"] = proxies,
        ["ReverseProxy:KnownNetworks"] = networks, ["ReverseProxy:PublicOrigin"] = origin,
    };

    private static IConfiguration Configuration(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

    private sealed class WebApplicationFactoryHandle(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory) : IDisposable
    {
        public TestServer Server => factory.Server;
        public void Dispose() => factory.Dispose();
    }
}
