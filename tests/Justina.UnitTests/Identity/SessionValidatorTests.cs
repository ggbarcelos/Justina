using System.Security.Claims;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection;

namespace Justina.UnitTests.Identity;

public sealed class SessionValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Internal_session_requires_live_session_active_identity_and_current_security_stamp()
    {
        var user = NewUser();
        var session = new AuthSession(Guid.NewGuid(), user.Id, IdentityAudiences.Internal, Now.AddMinutes(-1), Now.AddHours(8));
        var principal = NewPrincipal(user, session);
        var audience = new PublicRequestContext(PublicAudience.Internal, new Uri("https://dashboard.example.test"));

        Assert.True(SessionValidator.IsValid(session, user, principal, audience, Now));

        user.SecurityStamp = "rotated-stamp";
        Assert.False(SessionValidator.IsValid(session, user, principal, audience, Now));
    }

    [Fact]
    public void Revoked_expired_or_locked_internal_sessions_are_rejected()
    {
        var user = NewUser();
        var session = new AuthSession(Guid.NewGuid(), user.Id, IdentityAudiences.Internal, Now.AddMinutes(-1), Now.AddHours(8));
        var principal = NewPrincipal(user, session);
        var audience = new PublicRequestContext(PublicAudience.Internal, new Uri("https://dashboard.example.test"));

        session.Revoke(Now);
        Assert.False(SessionValidator.IsValid(session, user, principal, audience, Now));

        var expired = new AuthSession(Guid.NewGuid(), user.Id, IdentityAudiences.Internal, Now.AddHours(-9), Now);
        Assert.False(SessionValidator.IsValid(expired, user, NewPrincipal(user, expired), audience, Now));

        var lockedUser = NewUser();
        lockedUser.LockoutEnd = Now.AddMinutes(5);
        var activeSession = new AuthSession(
            Guid.NewGuid(), lockedUser.Id, IdentityAudiences.Internal, Now.AddMinutes(-1), Now.AddHours(8));
        Assert.False(SessionValidator.IsValid(
            activeSession,
            lockedUser,
            NewPrincipal(lockedUser, activeSession),
            audience,
            Now));
    }

    [Fact]
    public void Partner_session_requires_partner_audience_and_a_current_permission_revision_claim()
    {
        var user = NewUser();
        var partnerId = Guid.NewGuid();
        var session = new AuthSession(
            Guid.NewGuid(), user.Id, IdentityAudiences.Partner, Now.AddMinutes(-1), Now.AddHours(8), partnerId);
        var principal = NewPrincipal(user, session, IdentityAudiences.Partner, "4:2:3:5");
        var partnerAudience = new PublicRequestContext(PublicAudience.Partner, new Uri("https://partner.example.test"));

        Assert.True(SessionValidator.IsValid(session, user, principal, partnerAudience, Now));
        Assert.False(SessionValidator.IsValid(
            session,
            user,
            NewPrincipal(user, session, IdentityAudiences.Partner),
            partnerAudience,
            Now));
        Assert.False(SessionValidator.IsValid(
            session,
            user,
            NewPrincipal(user, session, IdentityAudiences.Partner),
            new PublicRequestContext(PublicAudience.Internal, new Uri("https://dashboard.example.test")),
            Now));

        var internalSession = new AuthSession(
            Guid.NewGuid(), user.Id, IdentityAudiences.Internal, Now.AddMinutes(-1), Now.AddHours(8));
        Assert.False(SessionValidator.IsValid(
            internalSession,
            user,
            NewPrincipal(user, internalSession),
            partnerAudience,
            Now));
        Assert.Throws<ArgumentException>(() => new AuthSession(
            Guid.NewGuid(), user.Id, IdentityAudiences.Partner, Now.AddMinutes(-1), Now.AddHours(8)));
    }

    [Theory]
    [InlineData(PublicAudience.Internal, JustinaAuthenticationSchemes.InternalCookie)]
    [InlineData(PublicAudience.Partner, JustinaAuthenticationSchemes.PartnerCookie)]
    public void Cookie_signout_scheme_matches_the_selected_public_audience(
        PublicAudience audience,
        string expectedScheme)
    {
        Assert.Equal(expectedScheme, JustinaAuthenticationSchemes.ForAudience(audience));
    }

    [Fact]
    public void Csrf_tokens_are_bound_to_audience_session_and_expiration()
    {
        var dataProtection = new EphemeralDataProtectionProvider();
        var time = new FixedTimeProvider(Now);
        var service = new CsrfTokenService(dataProtection, time);
        var internalAudience = new PublicRequestContext(PublicAudience.Internal, new Uri("https://dashboard.example.test"));
        var partnerAudience = new PublicRequestContext(PublicAudience.Partner, new Uri("https://partner.example.test"));
        var sessionId = Guid.NewGuid();

        var preLoginToken = service.CreateToken(internalAudience);
        var sessionToken = service.CreateToken(internalAudience, sessionId);

        Assert.True(service.IsValidToken(preLoginToken, internalAudience));
        Assert.False(service.IsValidToken(preLoginToken, partnerAudience));
        Assert.False(service.IsValidToken(sessionToken, internalAudience));
        Assert.True(service.IsValidToken(sessionToken, internalAudience, sessionId));
        Assert.False(service.IsValidToken(sessionToken + "x", internalAudience, sessionId));

        var expiredService = new CsrfTokenService(
            dataProtection,
            new FixedTimeProvider(Now.AddMinutes(31)));
        Assert.False(expiredService.IsValidToken(preLoginToken, internalAudience));
    }

    private static AppIdentityUser NewUser() => new()
    {
        Id = Guid.NewGuid(),
        AdminUserId = Guid.NewGuid(),
        Email = "internal@example.test",
        EmailConfirmed = true,
        SecurityStamp = "current-stamp"
    };

    private static ClaimsPrincipal NewPrincipal(
        AppIdentityUser user,
        AuthSession session,
        string? audience = null,
        string? permissionsVersion = null)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.Audience, audience ?? session.Audience),
            new Claim(JustinaSessionClaims.SecurityStamp, user.SecurityStamp!)
        };
        if (permissionsVersion is not null)
        {
            claims.Add(new Claim(JustinaSessionClaims.PermissionsVersion, permissionsVersion));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, JustinaAuthenticationSchemes.InternalCookie));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
