using System.Security.Cryptography;
using Justina.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Justina.Api.Infrastructure.Http;

public sealed class CsrfTokenService(IDataProtectionProvider dataProtectionProvider, TimeProvider timeProvider)
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FutureClockSkew = TimeSpan.FromMinutes(1);
    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector("Justina.CsrfToken.v1");

    public string CreateToken(PublicRequestContext publicRequest, Guid? sessionId = null)
    {
        var issuedAt = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
        var payload = string.Join('|',
            publicRequest.Audience == PublicAudience.Internal ? IdentityAudiences.Internal : IdentityAudiences.Partner,
            sessionId?.ToString("N") ?? "-",
            issuedAt.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nonce);
        return _protector.Protect(payload);
    }

    public bool IsValidToken(string? token, PublicRequestContext publicRequest, Guid? sessionId = null)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            var values = _protector.Unprotect(token).Split('|');
            var expectedAudience = publicRequest.Audience == PublicAudience.Internal
                ? IdentityAudiences.Internal
                : IdentityAudiences.Partner;
            var expectedSession = sessionId?.ToString("N") ?? "-";
            if (values.Length != 4
                || values[0] != expectedAudience
                || values[1] != expectedSession
                || !long.TryParse(values[2], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var issuedAt)
                || values[3].Length < 16)
            {
                return false;
            }

            var now = timeProvider.GetUtcNow();
            var issuedAtUtc = DateTimeOffset.FromUnixTimeSeconds(issuedAt);
            return issuedAtUtc <= now + FutureClockSkew && issuedAtUtc + TokenLifetime > now;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    public bool ValidateRequest(HttpContext context)
    {
        if (CsrfEndpointFilter.IsValidated(context))
        {
            return true;
        }

        var publicRequest = context.Features.Get<PublicRequestContext>();
        if (publicRequest is null
            || !TryGetSingleHeader(context, "Origin", out var requestOrigin)
            || !TrustedProxySettings.MatchesOrigin(requestOrigin, publicRequest.Origin))
        {
            return false;
        }

        var fetchSite = context.Request.Headers["Sec-Fetch-Site"];
        if (fetchSite.Count > 1 || (fetchSite.Count == 1 && fetchSite[0] is "cross-site" or "same-site"))
        {
            return false;
        }

        Guid? sessionId = null;
        if (context.User.Identity?.IsAuthenticated == true)
        {
            if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated)
            {
                return false;
            }

            sessionId = validated.Session.Id;
        }

        if (!TryGetSingleHeader(context, "X-CSRF-Token", out var token)
            || !IsValidToken(token, publicRequest, sessionId))
        {
            return false;
        }

        context.Items[CsrfEndpointFilter.ValidatedContextItemKey] = true;
        return true;
    }

    private static bool TryGetSingleHeader(HttpContext context, string name, out string value)
    {
        var values = context.Request.Headers[name];
        value = values.Count == 1 ? values[0] ?? string.Empty : string.Empty;
        return value.Length > 0 && !value.Contains(',') && value == value.Trim();
    }
}

public sealed class CsrfEndpointFilter : IEndpointFilter
{
    public const string ValidatedContextItemKey = "Justina.CsrfValidated";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var tokenService = httpContext.RequestServices.GetRequiredService<CsrfTokenService>();
        if (!tokenService.ValidateRequest(httpContext))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A valid CSRF token is required.");
        }

        return await next(context);
    }

    internal static bool IsValidated(HttpContext context) =>
        context.Items.TryGetValue(ValidatedContextItemKey, out var validated) && validated is true;
}

public static class CsrfProtection
{
    public static IApplicationBuilder UseCsrfProtection(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments(ApiDefaults.ApiV1Prefix)
            && context.Request.Method is not ("GET" or "HEAD" or "OPTIONS"))
        {
            var tokenService = context.RequestServices.GetRequiredService<CsrfTokenService>();
            if (!tokenService.ValidateRequest(context))
            {
                await Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "A valid CSRF token is required.").ExecuteAsync(context);
                return;
            }
        }

        await next();
    });
}
