using System.Security.Claims;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace Justina.UnitTests.Notifications;

/// <summary>
/// Push subscription endpoints rely on the existing audience, session, and CSRF boundaries.
/// The subscription aggregate rules themselves are introduced with the T113 persistence model.
/// </summary>
public sealed class PushSubscriptionRulesTests
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Csrf_token_is_bound_to_the_current_audience_and_session()
    {
        var tokenService = new CsrfTokenService(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var internalRequest = new PublicRequestContext(
            PublicAudience.Internal,
            new Uri("https://dashboard.justina.test"));
        var partnerRequest = new PublicRequestContext(
            PublicAudience.Partner,
            new Uri("https://partner.justina.test"));
        var sessionId = Guid.NewGuid();
        var token = tokenService.CreateToken(internalRequest, sessionId);

        Assert.True(tokenService.IsValidToken(token, internalRequest, sessionId));
        Assert.False(tokenService.IsValidToken(token, internalRequest, Guid.NewGuid()));
        Assert.False(tokenService.IsValidToken(token, internalRequest));
        Assert.False(tokenService.IsValidToken(token, partnerRequest, sessionId));
    }

    [Fact]
    public void Csrf_request_validation_requires_the_approved_origin_and_rejects_cross_site_fetches()
    {
        var tokenService = new CsrfTokenService(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var publicRequest = new PublicRequestContext(
            PublicAudience.Internal,
            new Uri("https://dashboard.justina.test"));
        var session = new AuthSession(
            Guid.NewGuid(),
            Guid.NewGuid(),
            IdentityAudiences.Internal,
            CreatedAt,
            CreatedAt.AddHours(8));
        var user = new AppIdentityUser
        {
            Id = session.UserId,
            AdminUserId = Guid.NewGuid(),
            Email = "staff@example.test",
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.Audience, IdentityAudiences.Internal),
            new Claim(JustinaSessionClaims.SecurityStamp, user.SecurityStamp)
        ], JustinaAuthenticationSchemes.InternalCookie));
        var token = tokenService.CreateToken(publicRequest, session.Id);

        var sameOriginContext = CreateRequestContext(publicRequest, principal, session, token);
        Assert.True(tokenService.ValidateRequest(sameOriginContext));

        var wrongOriginContext = CreateRequestContext(publicRequest, principal, session, token);
        wrongOriginContext.Request.Headers["Origin"] = "https://attacker.example.test";
        Assert.False(tokenService.ValidateRequest(wrongOriginContext));

        var crossSiteContext = CreateRequestContext(publicRequest, principal, session, token);
        crossSiteContext.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.False(tokenService.ValidateRequest(crossSiteContext));
    }

    [Fact]
    public void Session_requires_partner_scope_only_for_partner_audience_and_revocation_is_idempotent()
    {
        Assert.Throws<ArgumentException>(() => new AuthSession(
            Guid.NewGuid(),
            Guid.NewGuid(),
            IdentityAudiences.Internal,
            CreatedAt,
            CreatedAt.AddHours(8),
            partnerId: Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new AuthSession(
            Guid.NewGuid(),
            Guid.NewGuid(),
            IdentityAudiences.Partner,
            CreatedAt,
            CreatedAt.AddHours(8)));

        var session = new AuthSession(
            Guid.NewGuid(),
            Guid.NewGuid(),
            IdentityAudiences.Partner,
            CreatedAt,
            CreatedAt.AddHours(8),
            partnerId: Guid.NewGuid());
        session.Revoke(CreatedAt.AddMinutes(1));
        session.Revoke(CreatedAt.AddMinutes(2));

        Assert.Equal(CreatedAt.AddMinutes(1), session.RevokedAt);
        Assert.Equal(2L, session.Version);
    }

    private static DefaultHttpContext CreateRequestContext(
        PublicRequestContext publicRequest,
        ClaimsPrincipal principal,
        AuthSession session,
        string csrfToken)
    {
        var context = new DefaultHttpContext();
        context.Features.Set(publicRequest);
        context.User = principal;
        context.Request.Headers["Origin"] = publicRequest.Origin.GetLeftPart(UriPartial.Authority);
        context.Request.Headers["X-CSRF-Token"] = csrfToken;
        context.Items[SessionValidator.ValidatedSessionItemKey] = new ValidatedSession(
            session,
            new AppIdentityUser
            {
                Id = session.UserId,
                AdminUserId = Guid.NewGuid(),
                EmailConfirmed = true,
                SecurityStamp = principal.FindFirstValue(JustinaSessionClaims.SecurityStamp)
            });
        return context;
    }
}
