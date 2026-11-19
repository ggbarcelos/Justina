using System.Net;
using System.Net.Sockets;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.HttpOverrides;

namespace Justina.Api.Infrastructure.Http;

public static class TrustedProxyConfiguration
{
    public static IServiceCollection AddTrustedProxy(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(_ => TrustedProxySettings.Read(configuration.GetSection("TrustedProxy")));
        services.AddOptions<ForwardedHeadersOptions>().Configure<TrustedProxySettings>((options, settings) =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor
                | ForwardedHeaders.XForwardedHost
                | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.RequireHeaderSymmetry = true;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.AllowedHosts.Clear();

            foreach (var proxy in settings.KnownProxies)
            {
                options.KnownProxies.Add(proxy);
                if (proxy.AddressFamily == AddressFamily.InterNetwork)
                {
                    options.KnownProxies.Add(proxy.MapToIPv6());
                }
            }

            options.AllowedHosts.Add(settings.Internal.Origin.Host);
            options.AllowedHosts.Add(settings.Partner.Origin.Host);
        });

        return services;
    }

    public static IApplicationBuilder UseTrustedProxy(this IApplicationBuilder app)
    {
        var settings = app.ApplicationServices.GetRequiredService<TrustedProxySettings>();

        // Check the immediate peer before ForwardedHeaders rewrites RemoteIpAddress.
        app.Use(async (context, next) =>
        {
            var peer = context.Connection.RemoteIpAddress;
            var incomingAuthority = context.Request.Host.Value ?? string.Empty;
            if (peer is null || !settings.KnownProxies.Contains(TrustedProxySettings.Normalize(peer))
                || !TrySingleHeader(context, "X-Forwarded-For", out var forwardedFor)
                || !IPAddress.TryParse(forwardedFor, out _)
                || !TrySingleHeader(context, "X-Forwarded-Proto", out var forwardedProto)
                || !string.Equals(forwardedProto, "https", StringComparison.Ordinal)
                || !TrySingleHeader(context, "X-Forwarded-Host", out var forwardedHost)
                || !settings.TryResolveAuthority(forwardedHost!, out var origin)
                || string.IsNullOrWhiteSpace(incomingAuthority)
                || !settings.MatchesAuthority(incomingAuthority, origin)
                || HasUnexpectedForwardingHeaders(context))
            {
                await RejectAsync(context, StatusCodes.Status400BadRequest, "Invalid proxy request.");
                return;
            }

            context.Features.Set(origin);
            await next();
        });

        app.UseForwardedHeaders();

        app.Use(async (context, next) =>
        {
            var origin = context.GetPublicRequestContext();
            var forwardedAuthority = context.Request.Host.Value ?? string.Empty;
            if (!context.Request.IsHttps || string.IsNullOrWhiteSpace(forwardedAuthority)
                || !settings.MatchesAuthority(forwardedAuthority, origin))
            {
                await RejectAsync(context, StatusCodes.Status400BadRequest, "Invalid proxy request.");
                return;
            }

            if (context.Request.Headers.ContainsKey("Origin")
                && (!TrySingleHeader(context, "Origin", out var requestOrigin)
                    || !TrustedProxySettings.MatchesOrigin(requestOrigin, origin.Origin)))
            {
                await RejectAsync(context, StatusCodes.Status403Forbidden, "The request origin is not allowed.");
                return;
            }

            // Consumers select their scheme/cookie from the feature, never these client inputs.
            context.Request.Headers.Remove("X-Justina-Audience");
            context.Request.Headers.Remove("X-Justina-Origin");
            await next();
        });

        return app;
    }

    private static bool TrySingleHeader(HttpContext context, string name, [NotNullWhen(true)] out string? value)
    {
        var values = context.Request.Headers[name];
        value = values.Count == 1 ? values[0] : null;
        return value is { Length: > 0 } && !value.Contains(',') && value == value.Trim();
    }

    private static bool HasUnexpectedForwardingHeaders(HttpContext context) =>
        context.Request.Headers.ContainsKey("Forwarded")
        || context.Request.Headers.ContainsKey("X-Forwarded-Prefix")
        || context.Request.Headers.ContainsKey("X-Forwarded-Port")
        || context.Request.Headers.ContainsKey("X-Original-For")
        || context.Request.Headers.ContainsKey("X-Original-Host")
        || context.Request.Headers.ContainsKey("X-Original-Proto")
        || context.Request.Headers.ContainsKey("X-Original-Prefix");

    private static Task RejectAsync(HttpContext context, int status, string title) =>
        Results.Problem(statusCode: status, title: title).ExecuteAsync(context);
}

internal sealed class TrustedProxySettings(
    PublicRequestContext internalOrigin,
    PublicRequestContext partnerOrigin,
    HashSet<IPAddress> knownProxies)
{
    public PublicRequestContext Internal { get; } = internalOrigin;
    public PublicRequestContext Partner { get; } = partnerOrigin;
    public IReadOnlySet<IPAddress> KnownProxies { get; } = knownProxies;

    public static TrustedProxySettings Read(IConfigurationSection section)
    {
        var internalOrigin = ParseOrigin(section["DashboardOrigin"], "DashboardOrigin");
        var partnerOrigin = ParseOrigin(section["PartnerOrigin"], "PartnerOrigin");
        if (string.Equals(internalOrigin.Host, partnerOrigin.Host, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("TrustedProxy requires separate dashboard and partner host names.");
        }

        var knownProxies = new HashSet<IPAddress>();
        foreach (var item in section.GetSection("KnownProxies").GetChildren())
        {
            if (!IPAddress.TryParse(item.Value, out var address))
            {
                throw new InvalidOperationException("TrustedProxy:KnownProxies must contain explicit proxy IP addresses.");
            }

            address = Normalize(address);
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            {
                throw new InvalidOperationException("TrustedProxy:KnownProxies cannot contain unspecified addresses.");
            }

            knownProxies.Add(address);
        }

        if (knownProxies.Count == 0)
        {
            throw new InvalidOperationException("TrustedProxy:KnownProxies must contain at least one explicit proxy IP address.");
        }

        return new TrustedProxySettings(
            new PublicRequestContext(PublicAudience.Internal, internalOrigin),
            new PublicRequestContext(PublicAudience.Partner, partnerOrigin),
            knownProxies);
    }

    public bool TryResolveAuthority(string authority, out PublicRequestContext origin)
    {
        origin = Internal;
        if (MatchesAuthority(authority, Internal))
        {
            return true;
        }

        origin = Partner;
        return MatchesAuthority(authority, Partner);
    }

    public bool MatchesAuthority(string authority, PublicRequestContext origin) =>
        authority.IndexOfAny(['/', '\\', '?', '#', '@']) < 0
        && MatchesOrigin("https://" + authority, origin.Origin);

    public static bool MatchesOrigin(string candidate, Uri approved) =>
        TryParseOrigin(candidate, out var parsed)
        && parsed.Equals(approved);

    public static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static Uri ParseOrigin(string? value, string name) =>
        TryParseOrigin(value, out var origin)
            ? origin
            : throw new InvalidOperationException($"TrustedProxy:{name} must be an absolute HTTPS origin with a DNS host or IPv4 address and no path, credentials, query or fragment.");

    private static bool TryParseOrigin(string? value, out Uri origin)
    {
        origin = null!;
        if (string.IsNullOrWhiteSpace(value) || value != value.Trim()
            || value.Contains('\\') || value.Contains(',')
            || !Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps || parsed.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4)
            || parsed.Host.Contains('*') || parsed.UserInfo.Length != 0
            || parsed.Query.Length != 0 || parsed.Fragment.Length != 0
            || parsed.AbsolutePath != "/")
        {
            return false;
        }

        origin = new Uri(parsed.GetLeftPart(UriPartial.Authority));
        return true;
    }
}
