using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.Infrastructure.Identity;

public static class JustinaAuthenticationSchemes
{
    public const string AudienceSelector = "Justina.Audience";
    public const string InternalCookie = "Justina.Dashboard";
    public const string PartnerCookie = "Justina.Partner";

    public static string ForAudience(PublicAudience audience) => audience switch
    {
        PublicAudience.Internal => InternalCookie,
        PublicAudience.Partner => PartnerCookie,
        _ => throw new InvalidOperationException("The public audience is not supported.")
    };
}

public static class JustinaSessionClaims
{
    public const string Audience = "justina:audience";
    public const string SessionId = "justina:session_id";
    public const string SecurityStamp = "justina:security_stamp";
    public const string PermissionsVersion = "justina:permissions_version";
}

public sealed record ValidatedSession(
    AuthSession Session,
    AppIdentityUser User,
    PartnerSessionIdentity? PartnerIdentity = null);

/// <summary>
/// Validates the host-owned session ticket against persisted session and Identity state.
/// Partner tickets are checked against the host's current contact, partner and assignment state.
/// </summary>
public sealed class SessionValidator(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    HostIdentityAdapter hostIdentityAdapter,
    TimeProvider timeProvider)
{
    public const string ValidatedSessionItemKey = "Justina.ValidatedSession";

    public async Task<ValidatedSession?> ValidateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var publicRequest = context.Features.Get<PublicRequestContext>();
        var principal = context.User;
        if (publicRequest is null
            || publicRequest.Audience is not (PublicAudience.Internal or PublicAudience.Partner)
            || principal.Identity?.IsAuthenticated != true
            || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            || !Guid.TryParse(principal.FindFirstValue(JustinaSessionClaims.SessionId), out var sessionId))
        {
            return null;
        }

        var session = await dbContext.AuthSessions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == sessionId, cancellationToken);
        var user = await userManager.FindByIdAsync(userId.ToString("D"));
        if (session is null || user is null || !IsValid(session, user, principal, publicRequest, timeProvider.GetUtcNow()))
        {
            return null;
        }

        PartnerSessionIdentity? partnerIdentity = null;
        if (publicRequest.Audience == PublicAudience.Partner)
        {
            partnerIdentity = await hostIdentityAdapter.ReadActivePartnerIdentityAsync(
                user,
                session.PartnerId,
                cancellationToken).ConfigureAwait(false);
            if (partnerIdentity is null
                || partnerIdentity.PartnerId != session.PartnerId
                || !string.Equals(
                    principal.FindFirstValue(JustinaSessionClaims.PermissionsVersion),
                    partnerIdentity.PermissionsVersion,
                    StringComparison.Ordinal))
            {
                return null;
            }
        }
        else if (!await hostIdentityAdapter.IsActiveInternalIdentityAsync(
                     user,
                     timeProvider.GetUtcNow(),
                     cancellationToken)
                 .ConfigureAwait(false))
        {
            return null;
        }

        return new ValidatedSession(session, user, partnerIdentity);
    }

    public static bool IsValid(
        AuthSession session,
        AppIdentityUser user,
        ClaimsPrincipal principal,
        PublicRequestContext publicRequest,
        DateTimeOffset now)
    {
        var expectedAudience = publicRequest.Audience switch
        {
            PublicAudience.Internal => IdentityAudiences.Internal,
            PublicAudience.Partner => IdentityAudiences.Partner,
            _ => null
        };
        if (expectedAudience is null)
        {
            return false;
        }

        var stampClaim = principal.FindFirstValue(JustinaSessionClaims.SecurityStamp);
        var sessionIdClaim = principal.FindFirstValue(JustinaSessionClaims.SessionId);
        var userIdClaim = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var audienceClaim = principal.FindFirstValue(JustinaSessionClaims.Audience);
        var sessionId = Guid.TryParse(sessionIdClaim, out var parsedSessionId) ? parsedSessionId : Guid.Empty;
        var userId = Guid.TryParse(userIdClaim, out var parsedUserId) ? parsedUserId : Guid.Empty;

        return principal.Identity?.IsAuthenticated == true
            && userId != Guid.Empty
            && sessionId != Guid.Empty
            && userId == user.Id
            && sessionId == session.Id
            && session.UserId == user.Id
            && session.Audience == expectedAudience
            && audienceClaim == expectedAudience
            && (expectedAudience != IdentityAudiences.Partner
                || !string.IsNullOrWhiteSpace(principal.FindFirstValue(JustinaSessionClaims.PermissionsVersion)))
            && ((expectedAudience == IdentityAudiences.Internal && session.PartnerId is null)
                || (expectedAudience == IdentityAudiences.Partner && session.PartnerId is not null))
            && session.RevokedAt is null
            && session.CreatedAt <= now
            && session.ExpiresAt > now
            && user.AdminUserId != Guid.Empty
            && user.EmailConfirmed
            && (user.LockoutEnd is null || user.LockoutEnd <= now)
            && !string.IsNullOrEmpty(user.SecurityStamp)
            && !string.IsNullOrEmpty(stampClaim)
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(user.SecurityStamp),
                Encoding.UTF8.GetBytes(stampClaim));
    }
}

public static class JustinaAccessSecurity
{
    public static IServiceCollection AddJustinaAccessSecurity(this IServiceCollection services)
    {
        services.AddDataProtection();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<CsrfTokenService>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(UserManager<AppIdentityUser>)))
        {
            services.AddScoped<SessionValidator>();
        }

        services.AddAuthentication(options =>
            {
                options.DefaultScheme = JustinaAuthenticationSchemes.AudienceSelector;
                options.DefaultAuthenticateScheme = JustinaAuthenticationSchemes.AudienceSelector;
                options.DefaultChallengeScheme = JustinaAuthenticationSchemes.AudienceSelector;
                options.DefaultSignInScheme = JustinaAuthenticationSchemes.AudienceSelector;
            })
            .AddPolicyScheme(JustinaAuthenticationSchemes.AudienceSelector, "Justina public audience", options =>
            {
                options.ForwardDefaultSelector = context => context.Features.Get<PublicRequestContext>()?.Audience switch
                {
                    PublicAudience.Internal => JustinaAuthenticationSchemes.InternalCookie,
                    PublicAudience.Partner => JustinaAuthenticationSchemes.PartnerCookie,
                    _ => JustinaAuthenticationSchemes.InternalCookie
                };
            })
            .AddCookie(JustinaAuthenticationSchemes.InternalCookie, options => ConfigureCookie(
                options,
                "__Host-Justina.Dashboard"))
            .AddCookie(JustinaAuthenticationSchemes.PartnerCookie, options => ConfigureCookie(
                options,
                "__Host-Justina.Partner"));

        services.AddAuthorization();
        return services;
    }

    public static IApplicationBuilder UseSessionValidation(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            await next();
            return;
        }

        var publicRequest = context.Features.Get<PublicRequestContext>();
        var validator = context.RequestServices.GetRequiredService<SessionValidator>();
        var validated = await validator.ValidateAsync(context, context.RequestAborted);
        if (validated is null)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
            if (publicRequest is not null)
            {
                await context.SignOutAsync(JustinaAuthenticationSchemes.ForAudience(publicRequest.Audience));
            }
        }
        else
        {
            context.Items[SessionValidator.ValidatedSessionItemKey] = validated;
        }

        await next();
    });

    private static void ConfigureCookie(CookieAuthenticationOptions options, string cookieName)
    {
        options.Cookie.Name = cookieName;
        options.Cookie.Path = "/";
        options.Cookie.Domain = null;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.IsEssential = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }
}
