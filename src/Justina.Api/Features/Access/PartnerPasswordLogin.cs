using System.Globalization;
using System.Security.Claims;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.Features.Access;

public sealed class PartnerPasswordLoginHandler(
    UserManager<AppIdentityUser> userManager,
    SignInManager<AppIdentityUser> signInManager,
    JustinaDbContext dbContext,
    HostIdentityAdapter hostIdentityAdapter,
    IOptions<IdentitySecurityOptions> identityOptions,
    CsrfTokenService csrfTokenService,
    InternalLoginFailureLimiter failureLimiter,
    TimeProvider timeProvider)
{
    public async Task<IResult> ExecuteAsync(
        HttpContext context,
        InternalLoginRequest request,
        CancellationToken cancellationToken)
    {
        var publicRequest = context.GetPublicRequestContext();
        if (publicRequest.Audience != PublicAudience.Partner)
        {
            return Results.Unauthorized();
        }

        var email = request.Email!.Trim();
        var normalizedEmail = userManager.NormalizeEmail(email) ?? email.ToUpperInvariant();
        var attemptStartedAt = timeProvider.GetUtcNow();
        using var loginAttempt = failureLimiter.TryBegin(
            normalizedEmail,
            context.Connection.RemoteIpAddress,
            identityOptions.Value.MaxFailedAccessAttempts,
            identityOptions.Value.LockoutDuration,
            identityOptions.Value.LockoutDuration,
            attemptStartedAt,
            out var retryAfter);
        if (loginAttempt is null)
        {
            return TooManyAttempts(context, retryAfter ?? identityOptions.Value.LockoutDuration);
        }

        var account = await hostIdentityAdapter.FindByEmailAsync(email).ConfigureAwait(false);
        if (account?.Audience != AdministrativeAudiences.Partner)
            return FailedCredentials(context, loginAttempt);
        var user = await userManager.FindByEmailAsync(email);
        if (user is null || user.Id != account.IdentityUserId || !user.EmailConfirmed || user.AdminUserId == Guid.Empty)
        {
            return FailedCredentials(context, loginAttempt);
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            return FailedCredentials(context, loginAttempt);
        }

        var passwordResult = await signInManager.CheckPasswordSignInAsync(user, request.Password!, lockoutOnFailure: true);
        if (passwordResult.IsLockedOut || !passwordResult.Succeeded)
        {
            return FailedCredentials(context, loginAttempt);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var lockedIdentityUserId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value"
                FROM justina.identity_users
                WHERE "Id" = {user.Id}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (lockedIdentityUserId == Guid.Empty)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return FailedCredentials(context, loginAttempt);
        }

        await dbContext.Entry(user).ReloadAsync(cancellationToken).ConfigureAwait(false);
        if (!user.EmailConfirmed
            || user.AdminUserId == Guid.Empty
            || !string.Equals(user.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)
            || await userManager.IsLockedOutAsync(user))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return FailedCredentials(context, loginAttempt);
        }

        // Recheck the password after locking and reloading the identity so a concurrent
        // password reset cannot authorize a session with the old password.
        passwordResult = await signInManager.CheckPasswordSignInAsync(user, request.Password!, lockoutOnFailure: true)
            .ConfigureAwait(false);
        if (passwordResult.IsLockedOut || !passwordResult.Succeeded)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return FailedCredentials(context, loginAttempt);
        }

        var lockedAdminUserId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM justina.admin_users
                WHERE id = {user.AdminUserId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (lockedAdminUserId == Guid.Empty)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return FailedCredentials(context, loginAttempt);
        }

        var partner = await hostIdentityAdapter.ReadActivePartnerIdentityAsync(user, null, cancellationToken).ConfigureAwait(false);
        if (partner is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return FailedCredentials(context, loginAttempt);
        }

        var securityStamp = await userManager.GetSecurityStampAsync(user).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(securityStamp))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return InvalidCredentials();
        }

        var now = timeProvider.GetUtcNow();
        var expiresAt = now + identityOptions.Value.PasswordSessionLifetime;
        await SessionTakeover.RevokePresentedSessionAsync(context, dbContext, now, cancellationToken)
            .ConfigureAwait(false);
        var session = new AuthSession(Guid.NewGuid(), user.Id, IdentityAudiences.Partner, now, expiresAt, partner.PartnerId);
        dbContext.AuthSessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(ClaimTypes.Email, user.Email ?? email),
            new Claim(JustinaSessionClaims.Audience, IdentityAudiences.Partner),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SecurityStamp, securityStamp),
            new Claim(JustinaSessionClaims.PermissionsVersion, partner.PermissionsVersion)
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claims,
            JustinaAuthenticationSchemes.PartnerCookie,
            ClaimTypes.Name,
            ClaimTypes.Role));

        await context.SignInAsync(
            JustinaAuthenticationSchemes.PartnerCookie,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = true,
                AllowRefresh = false,
                IssuedUtc = now,
                ExpiresUtc = expiresAt
            }).ConfigureAwait(false);

        loginAttempt.RecordSuccess(timeProvider.GetUtcNow());
        return Results.Ok(new PartnerLoginResponse(
            new SessionUser(user.AdminUserId, user.Email ?? email, partner.ContactName),
            IdentityAudiences.Partner,
            partner.PermissionsVersion,
            expiresAt,
            csrfTokenService.CreateToken(publicRequest, session.Id)));
    }

    private static IResult InvalidCredentials() =>
        Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid sign-in.");

    private IResult FailedCredentials(HttpContext context, InternalLoginFailureLimiter.LoginAttempt attempt)
    {
        var retryAfter = attempt.RecordFailure(timeProvider.GetUtcNow());
        return retryAfter is null ? InvalidCredentials() : TooManyAttempts(context, retryAfter.Value);
    }

    private static IResult TooManyAttempts(HttpContext context, TimeSpan retryAfter)
    {
        var seconds = Math.Max(1, (long)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.Headers["Retry-After"] = seconds.ToString(CultureInfo.InvariantCulture);
        return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Sign-in unavailable.");
    }
}
