using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Features.Notifications;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.Features.Access;

public static class AuthEndpoints
{
    public static IServiceCollection AddAccessEndpointHandlers(this IServiceCollection services)
    {
        services.AddSingleton<InternalLoginFailureLimiter>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(UserManager<AppIdentityUser>)))
        {
            services.AddScoped<InternalLoginHandler>();
            services.AddScoped<PartnerPasswordLoginHandler>();
            services.AddScoped<AccountPasswordHandler>();
            services.AddScoped<AdministrativeAccess>();
            services.AddScoped<LogoutHandler>();
            services.AddScoped<ActivateInternalAccountHandler>();
            services.AddScoped<InternalPasswordRecoveryHandler>();
            services.AddScoped<InternalPasswordResetHandler>();
            services.AddScoped<ProvisionInternalUserHandler>();
            services.AddScoped<PatchInternalUserHandler>();
            services.AddScoped<PatchInternalUserProfilesHandler>();
            services.AddScoped<ListInternalUsersHandler>();
            services.AddScoped<RequestPartnerAccessCodeHandler>();
            services.AddScoped<VerifyPartnerAccessCodeHandler>();
            services.AddScoped<TemplateCommandHandler>();
            services.AddScoped<PushSubscriptionHandler>();
            services.AddScoped<PushSubscriptionRateLimiter>();
            services.AddNotificationEndpoints();
            services.AddSingleton<PartnerAccessCodeResponseTiming>();
        }

        return services;
    }

    public static IEndpointRouteBuilder MapAccessEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup($"{ApiDefaults.ApiV1Prefix}/auth").WithTags("Access");

        group.MapGet("/csrf", (HttpContext context, CsrfTokenService csrf) =>
        {
            var publicRequest = context.GetPublicRequestContext();
            Guid? sessionId = null;
            if (context.Items[SessionValidator.ValidatedSessionItemKey] is ValidatedSession validated)
            {
                sessionId = validated.Session.Id;
            }

            return Results.Ok(new CsrfTokenResponse(csrf.CreateToken(publicRequest, sessionId)));
        }).AllowAnonymous();

        group.MapGet("/session", GetSession).RequireAuthorization();
        group.MapGet("/password", async (HttpContext context, [FromServices] AccountPasswordHandler handler) =>
            await handler.GetAsync(context)).RequireAuthorization();
        group.MapPost("/password", async (HttpContext context, AccountPasswordRequest request, [FromServices] AccountPasswordHandler handler) =>
            await handler.SetAsync(context, request)).RequireAuthorization().AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/internal/login", InternalLoginEndpoint.ExecuteAsync)
            .AllowAnonymous()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/partner/password-login", async (HttpContext context, InternalLoginRequest request, [FromServices] PartnerPasswordLoginHandler handler, CancellationToken cancellationToken) =>
        {
            if (context.GetPublicRequestContext().Audience != PublicAudience.Partner) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 320 || string.IsNullOrWhiteSpace(request.Password) || request.Password.Length > 256)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Email and password are required."] });
            context.Response.Headers.CacheControl = "no-store";
            return await handler.ExecuteAsync(context, request, cancellationToken);
        }).AllowAnonymous().AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/internal/activate", ActivateInternalAccountEndpoint.ExecuteAsync)
            .AllowAnonymous()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/internal/password-recovery", InternalPasswordRecoveryEndpoint.ExecuteAsync)
            .AllowAnonymous()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/internal/password-reset", InternalPasswordResetEndpoint.ExecuteAsync)
            .AllowAnonymous()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/partner-code/request", (HttpContext c, CancellationToken ct) => RequestPartnerAccessCodeEndpoint.ExecuteAsync(c, ct))
            .AllowAnonymous()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/partner-code/verify", (HttpContext c, CancellationToken ct) => VerifyPartnerAccessCodeEndpoint.ExecuteAsync(c, ct))
            .AllowAnonymous()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/internal-code/request", (HttpContext c, CancellationToken ct) => RequestPartnerAccessCodeEndpoint.ExecuteAsync(c, ct, PublicAudience.Internal))
            .AllowAnonymous().AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPost("/internal-code/verify", (HttpContext c, CancellationToken ct) => VerifyPartnerAccessCodeEndpoint.ExecuteAsync(c, ct, PublicAudience.Internal))
            .AllowAnonymous().AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/logout", async (HttpContext context, [FromServices] LogoutHandler handler, CancellationToken cancellationToken) =>
                await handler.ExecuteAsync(context, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        TemplateEndpoints.Map(endpoints);
        AdministrationEndpoints.Map(endpoints);
        PushSubscriptionEndpoints.Map(endpoints);
        NotificationEndpoints.MapNotificationEndpoints(endpoints);

        return endpoints;
    }

    private static IResult GetSession(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated)
        {
            return Results.Unauthorized();
        }

        return Results.Ok(new SessionResponse(
            new SessionUser(
                validated.User.AdminUserId,
                validated.User.Email ?? string.Empty,
                validated.PartnerIdentity?.ContactName),
            validated.Session.Audience,
            PermissionsVersion: validated.PartnerIdentity?.PermissionsVersion,
            validated.Session.ExpiresAt,
            VisibleMenus: validated.PartnerIdentity?.VisibleMenus ?? Array.Empty<string>()));
    }
}

public sealed record CsrfTokenResponse(string Token);
public sealed record SessionUser(Guid Id, string Email, string? Name = null);
public sealed record SessionResponse(
    SessionUser User,
    string Audience,
    string? PermissionsVersion,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> VisibleMenus);
public sealed record InternalLoginResponse(
    SessionUser User,
    string Audience,
    long? PermissionsVersion,
    DateTimeOffset ExpiresAt,
    string CsrfToken);
public sealed record InternalLoginRequest(string? Email, string? Password);

public sealed class InternalLoginEndpoint
{
    public static async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.GetPublicRequestContext().Audience != PublicAudience.Internal)
        {
            return Results.Unauthorized();
        }

        InternalLoginRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<InternalLoginRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return InvalidRequest();
        }
        catch (InvalidOperationException)
        {
            return InvalidRequest();
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.Email)
            || request.Email.Length > 320
            || string.IsNullOrWhiteSpace(request.Password) || request.Password.Length > 256)
        {
            var errors = new Dictionary<string, string[]>();
            if (request is null || string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 320)
            {
                errors["email"] = ["Email is required."];
            }

            if (request is null || string.IsNullOrWhiteSpace(request.Password) || request.Password.Length > 256)
            {
                errors["password"] = ["Password is required."];
            }

            return Results.ValidationProblem(errors);
        }

        var handler = context.RequestServices.GetRequiredService<InternalLoginHandler>();
        return await handler.ExecuteAsync(context, request, cancellationToken);
    }

    private static IResult InvalidRequest() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });
}

public sealed class InternalLoginHandler(
    UserManager<AppIdentityUser> userManager,
    SignInManager<AppIdentityUser> signInManager,
    JustinaDbContext dbContext,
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
        if (publicRequest.Audience != PublicAudience.Internal)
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

        var user = await userManager.FindByEmailAsync(email);
        if (user is null || !user.EmailConfirmed || user.AdminUserId == Guid.Empty)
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

        var adminUser = await dbContext.AdminUsers.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == user.AdminUserId && item.Audience == AdministrativeAudiences.Internal,
                cancellationToken)
            .ConfigureAwait(false);
        if (adminUser?.State != "active" || adminUser.PartnerContactId is not null)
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
        var session = new AuthSession(Guid.NewGuid(), user.Id, IdentityAudiences.Internal, now, expiresAt);
        dbContext.AuthSessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(ClaimTypes.Email, user.Email ?? email),
            new Claim(JustinaSessionClaims.Audience, IdentityAudiences.Internal),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SecurityStamp, securityStamp)
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claims,
            JustinaAuthenticationSchemes.InternalCookie,
            ClaimTypes.Name,
            ClaimTypes.Role));

        await context.SignInAsync(
            JustinaAuthenticationSchemes.InternalCookie,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = true,
                AllowRefresh = false,
                IssuedUtc = now,
                ExpiresUtc = expiresAt
            }).ConfigureAwait(false);

        loginAttempt.RecordSuccess(timeProvider.GetUtcNow());
        return Results.Ok(new InternalLoginResponse(
            new SessionUser(user.AdminUserId, user.Email ?? email),
            IdentityAudiences.Internal,
            PermissionsVersion: null,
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

/// <summary>Revokes only the valid session presented by this browser before its cookie is replaced.</summary>
internal static class SessionTakeover
{
    public static async Task RevokePresentedSessionAsync(
        HttpContext context,
        JustinaDbContext dbContext,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession presented)
        {
            return;
        }

        var lockedId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM justina.auth_sessions WHERE id = {presented.Session.Id} FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (lockedId == Guid.Empty) return;

        var session = await dbContext.AuthSessions.SingleOrDefaultAsync(item => item.Id == lockedId
            && item.UserId == presented.User.Id && item.Audience == presented.Session.Audience,
            cancellationToken).ConfigureAwait(false);
        if (session is null) return;
        session.Revoke(now);
        var subscriptions = await dbContext.PushSubscriptions.Where(item => item.AuthSessionId == session.Id
            && item.UserId == session.UserId && item.Audience == session.Audience
            && item.State == PushSubscriptionStates.Active).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var subscription in subscriptions) subscription.Revoke(now);
    }
}

public sealed class LogoutHandler(JustinaDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated)
        {
            return Results.Unauthorized();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var lockedSessionId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM justina.auth_sessions
                WHERE id = {validated.Session.Id}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var session = lockedSessionId == Guid.Empty
            ? null
            : await dbContext.AuthSessions.SingleOrDefaultAsync(item => item.Id == lockedSessionId
                && item.UserId == validated.User.Id
                && item.Audience == validated.Session.Audience,
                cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (session is not null && session.RevokedAt is null)
        {
            session.Revoke(now);
        }

        var subscriptions = await dbContext.PushSubscriptions
            .Where(item => item.AuthSessionId == validated.Session.Id
                && item.UserId == validated.User.Id
                && item.Audience == validated.Session.Audience
                && item.State == PushSubscriptionStates.Active)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var subscription in subscriptions)
        {
            subscription.Revoke(now);
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        await context.SignOutAsync(JustinaAuthenticationSchemes.ForAudience(
            context.GetPublicRequestContext().Audience));
        return Results.NoContent();
    }
}
