using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.Features.Access;

public sealed record VerifyPartnerAccessCodeRequest(string? Email, string? Code);

public sealed class VerifyPartnerAccessCodeEndpoint
{
    public static async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken, PublicAudience audience = PublicAudience.Partner)
    {
        SetNoStore(context);
        if (context.GetPublicRequestContext().Audience != audience)
        {
            return Results.Unauthorized();
        }

        VerifyPartnerAccessCodeRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<VerifyPartnerAccessCodeRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return InvalidRequest();
        }
        catch (InvalidOperationException)
        {
            return InvalidRequest();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 320
            || string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 9)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["email"] = ["A valid email address and access code are required."]
            });
        }

        var handler = context.RequestServices.GetRequiredService<VerifyPartnerAccessCodeHandler>();
        return await handler.ExecuteAsync(context, request, cancellationToken, audience).ConfigureAwait(false);
    }

    internal static void SetNoStore(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }

    private static IResult InvalidRequest() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });
}

public sealed class VerifyPartnerAccessCodeHandler(
    JustinaDbContext dbContext,
    HostIdentityAdapter hostIdentityAdapter,
    UserManager<AppIdentityUser> userManager,
    PartnerAccessCodeHasher codeHasher,
    PartnerAccessCodeRateLimiter rateLimiter,
    IOptions<PartnerAccessCodeOptions> codeOptions,
    IOptions<IdentitySecurityOptions> identityOptions,
    CsrfTokenService csrfTokenService,
    TimeProvider timeProvider)
{
    public async Task<IResult> ExecuteAsync(
        HttpContext context,
        VerifyPartnerAccessCodeRequest request,
        CancellationToken cancellationToken,
        PublicAudience audience = PublicAudience.Partner)
    {
        VerifyPartnerAccessCodeEndpoint.SetNoStore(context);
        var publicRequest = context.GetPublicRequestContext();
        if (publicRequest.Audience != audience)
        {
            return Results.Unauthorized();
        }

        var internalAccess = audience == PublicAudience.Internal;
        var identityAudience = internalAccess ? IdentityAudiences.Internal : IdentityAudiences.Partner;
        var options = codeOptions.Value;
        var normalizedEmail = hostIdentityAdapter.NormalizeEmail(request.Email!);
        var limiterStartedAt = timeProvider.GetUtcNow();
        var rateLimit = await rateLimiter.TryBeginAttemptAsync(
                context.Connection.RemoteIpAddress,
                normalizedEmail,
                options,
                limiterStartedAt,
                cancellationToken)
            .ConfigureAwait(false);
        if (!rateLimit.Allowed)
        {
            return TooManyRequests(context, rateLimit.RetryAfter);
        }

        var account = await hostIdentityAdapter.FindByEmailAsync(normalizedEmail).ConfigureAwait(false);
        if (account is null || account.Audience != identityAudience
            || !string.Equals(hostIdentityAdapter.NormalizeEmail(account.Email), normalizedEmail, StringComparison.Ordinal))
        {
            return InvalidCode();
        }

        var identityUser = await userManager.FindByIdAsync(account.IdentityUserId.ToString("D")).ConfigureAwait(false);
        if (identityUser is null
            || identityUser.AdminUserId != account.AdminUserId
            || identityUser.NormalizedEmail != normalizedEmail)
        {
            return InvalidCode();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await PartnerAccessCodeConcurrencyLock.AcquireAsync(dbContext, identityUser.Id, cancellationToken)
            .ConfigureAwait(false);
        // The code may have been issued while this request waited for the per-user lock.
        var now = timeProvider.GetUtcNow();
        await dbContext.Entry(identityUser).ReloadAsync(cancellationToken);
        var currentPartnerIdentity = internalAccess ? null : await hostIdentityAdapter.ReadActivePartnerIdentityAsync(identityUser, null, cancellationToken);
        if (identityUser.NormalizedEmail != normalizedEmail || (internalAccess
            ? !await hostIdentityAdapter.IsActiveInternalIdentityAsync(identityUser, now, cancellationToken)
            : currentPartnerIdentity is null))
            return InvalidCode();

        // Serialize failures and consumption against other verifiers and reissue requests. The
        // optimistic version token remains a second guard for writers that do not take this lock.
        var openCodes = await dbContext.PartnerAccessCodes
            .FromSql($"""
                SELECT * FROM justina.partner_access_codes
                WHERE user_id = {identityUser.Id}
                    AND normalized_email = {normalizedEmail}
                    AND consumed_at IS NULL
                    AND revoked_at IS NULL
                ORDER BY issued_at DESC
                LIMIT 1
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var accessCode = openCodes.SingleOrDefault();
        if (accessCode is null
            || !accessCode.IsAvailable(now)
            || accessCode.PartnerId != currentPartnerIdentity?.PartnerId
            || accessCode.ContactId != currentPartnerIdentity?.ContactId
            || accessCode.NormalizedEmail != normalizedEmail)
        {
            return InvalidCode();
        }

        if (!codeHasher.Verify(accessCode, request.Code!))
        {
            accessCode.TryRecordFailure(now);
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return InvalidCode();
            }

            return InvalidCode();
        }

        if (!accessCode.TryConsume(now))
        {
            return InvalidCode();
        }

        if (!identityUser.EmailConfirmed)
        {
            identityUser.EmailConfirmed = true;
            if (!(await userManager.UpdateAsync(identityUser)).Succeeded)
                return InvalidCode();
        }

        var securityStamp = await userManager.GetSecurityStampAsync(identityUser).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(securityStamp))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return InvalidCode();
        }

        var expiresAt = now + identityOptions.Value.SessionLifetime;
        await SessionTakeover.RevokePresentedSessionAsync(context, dbContext, now, cancellationToken)
            .ConfigureAwait(false);
        var session = new AuthSession(
            Guid.NewGuid(),
            identityUser.Id,
            identityAudience,
            now,
            expiresAt,
            currentPartnerIdentity?.PartnerId);
        dbContext.AuthSessions.Add(session);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return InvalidCode();
        }

        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, identityUser.Id.ToString("D")),
            new Claim(ClaimTypes.Email, identityUser.Email ?? request.Email!.Trim()),
            new Claim(JustinaSessionClaims.Audience, identityAudience),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SecurityStamp, securityStamp)
        };
        if (currentPartnerIdentity is not null) claims.Add(new Claim(JustinaSessionClaims.PermissionsVersion, currentPartnerIdentity.PermissionsVersion));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claims,
            JustinaAuthenticationSchemes.ForAudience(audience),
            ClaimTypes.Name,
            ClaimTypes.Role));

        await context.SignInAsync(
            JustinaAuthenticationSchemes.ForAudience(audience),
            principal,
            new AuthenticationProperties
            {
                IsPersistent = false,
                AllowRefresh = false,
                IssuedUtc = now,
                ExpiresUtc = expiresAt
            }).ConfigureAwait(false);

        return Results.Ok(new PartnerLoginResponse(
            new SessionUser(identityUser.AdminUserId, identityUser.Email ?? request.Email!.Trim(), currentPartnerIdentity?.ContactName),
            identityAudience,
            currentPartnerIdentity?.PermissionsVersion,
            expiresAt,
            csrfTokenService.CreateToken(publicRequest, session.Id)));
    }

    private static IResult InvalidCode() => Results.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Access code is invalid or expired.");

    private static IResult TooManyRequests(HttpContext context, TimeSpan retryAfter)
    {
        context.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(retryAfter.TotalSeconds))
            .ToString(CultureInfo.InvariantCulture);
        return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Access code unavailable.");
    }
}

public sealed record PartnerLoginResponse(
    SessionUser User,
    string Audience,
    string? PermissionsVersion,
    DateTimeOffset ExpiresAt,
    string CsrfToken);
