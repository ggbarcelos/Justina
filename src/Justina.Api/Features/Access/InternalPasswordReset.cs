using System.Globalization;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.Features.Access;

public sealed class InternalPasswordResetHandler(
    JustinaDbContext dbContext,
    HostIdentityAdapter hostIdentityAdapter,
    UserManager<AppIdentityUser> userManager,
    PartnerAccessCodeRateLimiter rateLimiter,
    PartnerAccessCodeResponseTiming responseTiming,
    IOptions<PartnerAccessCodeOptions> rateLimitOptions,
    TimeProvider timeProvider)
{
    public async Task<IResult> ExecuteAsync(
        HttpContext context,
        InternalPasswordResetRequest request,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.GetPublicRequestContext().Audience != PublicAudience.Internal)
        {
            return Results.Unauthorized();
        }

        var startedAt = timeProvider.GetUtcNow();
        var normalizedEmail = hostIdentityAdapter.NormalizeEmail(request.Email!.Trim());
        var now = timeProvider.GetUtcNow();
        var limit = await rateLimiter.TryBeginInternalPasswordResetAsync(
                context.Connection.RemoteIpAddress,
                normalizedEmail,
                rateLimitOptions.Value,
                now,
                cancellationToken)
            .ConfigureAwait(false);
        if (!limit.Allowed)
        {
            return TooManyRequests(context, limit.RetryAfter);
        }

        var user = await userManager.FindByEmailAsync(normalizedEmail).ConfigureAwait(false);
        if (user is null || !user.EmailConfirmed)
        {
            return await InvalidResetAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var lockedUserId = await dbContext.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value"
            FROM justina.identity_users
            WHERE "Id" = {user.Id}
            FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (lockedUserId != user.Id)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return await InvalidResetAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await dbContext.Entry(user).ReloadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return await InvalidResetAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        var adminUser = await dbContext.AdminUsers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == user.AdminUserId, cancellationToken)
            .ConfigureAwait(false);
        if (user.AdminUserId == Guid.Empty
            || !user.EmailConfirmed
            || !string.Equals(hostIdentityAdapter.NormalizeEmail(user.Email ?? string.Empty), normalizedEmail, StringComparison.Ordinal)
            || adminUser?.Audience != AdministrativeAudiences.Internal
            || adminUser.State != "active")
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return await InvalidResetAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        var reset = await userManager.ResetPasswordAsync(user, request.Token!, request.NewPassword!).ConfigureAwait(false);
        if (!reset.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return await InvalidResetAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        var stampUpdate = await userManager.UpdateSecurityStampAsync(user).ConfigureAwait(false);
        if (!stampUpdate.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return await InvalidResetAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        var sessions = await dbContext.AuthSessions
            .Where(item => item.UserId == user.Id && item.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var session in sessions)
        {
            session.Revoke(now);
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return await InvalidResetAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        await responseTiming.WaitUntilMinimumDurationAsync(startedAt, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private async Task<IResult> InvalidResetAsync(DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        await responseTiming.WaitUntilMinimumDurationAsync(startedAt, cancellationToken).ConfigureAwait(false);
        return InternalPasswordResetEndpoint.InvalidReset();
    }

    private static IResult TooManyRequests(HttpContext context, TimeSpan retryAfter)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Password reset unavailable.");
    }
}
