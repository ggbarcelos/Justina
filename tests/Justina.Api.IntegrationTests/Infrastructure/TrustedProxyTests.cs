using System.Net;
using Justina.Api.Infrastructure.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Justina.Api.IntegrationTests.Infrastructure;

public sealed class TrustedProxyTests
{
    [Theory]
    [InlineData("dashboard.localhost:8443", "Internal", "__Host-Justina.Dashboard", "__Host-Justina.Partner=foreign")]
    [InlineData("partner.localhost:8443", "Partner", "__Host-Justina.Partner", "__Host-Justina.Dashboard=foreign")]
    public async Task Approved_host_selects_audience_even_with_foreign_cookie_and_audience_header(
        string authority, string audience, string cookieName, string foreignCookie)
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context =>
        {
            context.Request.Host = new HostString(authority);
            context.Request.Headers["X-Forwarded-Host"] = authority;
            context.Request.Headers["Cookie"] = foreignCookie;
            context.Request.Headers["X-Justina-Audience"] = "attacker-selected";
            context.Request.Headers["X-Justina-Origin"] = "https://other.example";
        });

        Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        Assert.Equal(audience, response.Response.Headers["Test-Audience"].ToString());
        Assert.Equal(cookieName, response.Response.Headers["Test-Cookie"].ToString());
        Assert.Equal("198.51.100.10", response.Response.Headers["Test-Client-IP"].ToString());
        Assert.Equal("false", response.Response.Headers["Test-Client-Audience-Present"].ToString());
        Assert.Equal("no-store", response.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData("172.30.10.3")]
    [InlineData("127.0.0.1")]
    [InlineData(null)]
    public async Task A_request_from_an_untrusted_peer_is_rejected(string? address)
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context =>
            context.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address));

        Assert.Equal(StatusCodes.Status400BadRequest, response.Response.StatusCode);
        Assert.False(response.Response.Headers.ContainsKey("Test-Audience"));
        Assert.Equal("no-store", response.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task An_IPv4_mapped_proxy_address_is_the_same_configured_peer()
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context =>
            context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:172.30.10.2"));

        Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        Assert.Equal("Internal", response.Response.Headers["Test-Audience"].ToString());
    }

    [Theory]
    [InlineData("X-Forwarded-Host", "other.example")]
    [InlineData("X-Forwarded-Host", "partner.localhost:8443")]
    [InlineData("X-Forwarded-Host", "dashboard.localhost:9443")]
    [InlineData("X-Forwarded-Host", "dashboard.localhost:8443/")]
    [InlineData("X-Forwarded-Host", "dashboard.localhost:8443@other.example")]
    [InlineData("X-Forwarded-Host", "dashboard.localhost:8443,partner.localhost:8443")]
    [InlineData("X-Forwarded-Proto", "http")]
    [InlineData("X-Forwarded-For", "198.51.100.10, 198.51.100.11")]
    [InlineData("X-Forwarded-For", "not-an-address")]
    [InlineData("Forwarded", "host=partner.localhost;proto=https")]
    [InlineData("X-Forwarded-Prefix", "/other")]
    [InlineData("X-Original-Host", "partner.localhost:8443")]
    public async Task Malformed_or_conflicting_proxy_metadata_is_rejected(string header, string value)
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context => context.Request.Headers[header] = value);

        Assert.Equal(StatusCodes.Status400BadRequest, response.Response.StatusCode);
    }

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("X-Forwarded-Host")]
    [InlineData("X-Forwarded-Proto")]
    public async Task All_three_single_hop_forwarding_headers_are_required(string header)
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context => context.Request.Headers.Remove(header));

        Assert.Equal(StatusCodes.Status400BadRequest, response.Response.StatusCode);
    }

    [Fact]
    public async Task Duplicate_header_values_are_rejected()
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context =>
            context.Request.Headers["X-Forwarded-Host"] =
                new Microsoft.Extensions.Primitives.StringValues(["dashboard.localhost:8443", "dashboard.localhost:8443"]));

        Assert.Equal(StatusCodes.Status400BadRequest, response.Response.StatusCode);
    }

    [Theory]
    [InlineData("https://partner.localhost:8443")]
    [InlineData("https://dashboard.localhost:9443")]
    [InlineData("http://dashboard.localhost:8443")]
    [InlineData("https://other.example")]
    [InlineData("null")]
    public async Task A_browser_origin_from_another_public_or_environment_is_rejected(string origin)
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context => context.Request.Headers.Origin = origin);

        Assert.Equal(StatusCodes.Status403Forbidden, response.Response.StatusCode);
        Assert.Equal("no-store", response.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task The_approved_browser_origin_is_accepted()
    {
        await using var factory = new ProxyApiFactory();

        var response = await factory.SendAsync(context =>
            context.Request.Headers.Origin = "https://dashboard.localhost:8443");

        Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
    }

    [Theory]
    [InlineData("TrustedProxy:DashboardOrigin", "http://dashboard.localhost:8443")]
    [InlineData("TrustedProxy:DashboardOrigin", "https://dashboard.localhost:8443/path")]
    [InlineData("TrustedProxy:DashboardOrigin", "https://user:password@dashboard.localhost:8443")]
    [InlineData("TrustedProxy:DashboardOrigin", "https://*.example")]
    [InlineData("TrustedProxy:DashboardOrigin", "https://dashboard.localhost:8443?next=other")]
    [InlineData("TrustedProxy:DashboardOrigin", null)]
    [InlineData("TrustedProxy:PartnerOrigin", "https://dashboard.localhost:9443")]
    [InlineData("TrustedProxy:KnownProxies:0", "172.30.10.0/29")]
    [InlineData("TrustedProxy:KnownProxies:0", "0.0.0.0")]
    [InlineData("TrustedProxy:KnownProxies:0", "::ffff:0.0.0.0")]
    [InlineData("TrustedProxy:KnownProxies:0", null)]
    public void Invalid_or_incomplete_deployment_configuration_fails_closed(string key, string? value)
    {
        var values = ProxyApiFactory.CreateSettings();
        values[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        using var services = new ServiceCollection()
            .AddTrustedProxy(configuration)
            .BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        });
    }

    private sealed class ProxyApiFactory : IAsyncDisposable
    {
        private readonly TestServer server;

        public static Dictionary<string, string?> CreateSettings() => new()
        {
            ["TrustedProxy:DashboardOrigin"] = "https://dashboard.localhost:8443",
            ["TrustedProxy:PartnerOrigin"] = "https://partner.localhost:8443",
            ["TrustedProxy:KnownProxies:0"] = "172.30.10.2"
        };

        public ProxyApiFactory()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(CreateSettings())
                .Build();
            server = new TestServer(new WebHostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddApiDefaults();
                    services.AddTrustedProxy(configuration);
                })
                .Configure(app =>
                {
                    app.UseApiDefaults();
                    app.UseTrustedProxy();
                    app.Run(async context =>
                    {
                        if (context.Features.Get<PublicRequestContext>() is { } publicContext)
                        {
                            context.Response.Headers["Test-Audience"] = publicContext.Audience.ToString();
                            context.Response.Headers["Test-Cookie"] = publicContext.SessionCookieName;
                            context.Response.Headers["Test-Client-IP"] = context.Connection.RemoteIpAddress?.ToString();
                            context.Response.Headers["Test-Client-Audience-Present"] =
                                context.Request.Headers.ContainsKey("X-Justina-Audience") ? "true" : "false";
                        }

                        await context.Response.WriteAsync("ok");
                    });
                }));
        }

        public Task<HttpContext> SendAsync(Action<HttpContext> configure) =>
            server.SendAsync(context =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("172.30.10.2");
                context.Request.Method = HttpMethods.Get;
                context.Request.Scheme = "http";
                context.Request.Path = "/api/openapi/v1.json";
                context.Request.Host = new HostString("dashboard.localhost:8443");
                context.Request.Headers["X-Forwarded-Host"] = "dashboard.localhost:8443";
                context.Request.Headers["X-Forwarded-Proto"] = "https";
                context.Request.Headers["X-Forwarded-For"] = "198.51.100.10";
                configure(context);
            });

        public ValueTask DisposeAsync()
        {
            server.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
