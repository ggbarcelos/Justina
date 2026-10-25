using System.Globalization;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.Features.Access;

public sealed class InternalPasswordRecoveryHandler(
    JustinaDbContext dbContext,
    HostIdentityAdapter hostIdentityAdapter,
    UserManager<AppIdentityUser> userManager,
    IdentityMessageEnvelopeProtector envelopeProtector,
    PartnerAccessCodeRateLimiter rateLimiter,
    PartnerAccessCodeResponseTiming responseTiming,
    IOptions<PartnerAccessCodeOptions> rateLimitOptions,
    IOptions<IdentitySecurityOptions> identityOptions,
    TimeProvider timeProvider)
{
    public async Task<IResult> ExecuteAsync(
        HttpContext context,
        InternalPasswordRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var publicRequest = context.GetPublicRequestContext();
        if (publicRequest.Audience != PublicAudience.Internal)
        {
            return Results.Unauthorized();
        }

        var startedAt = timeProvider.GetUtcNow();
        var normalizedEmail = hostIdentityAdapter.NormalizeEmail(request.Email!.Trim());
        var limit = await rateLimiter.TryBeginInternalPasswordRecoveryAsync(
                context.Connection.RemoteIpAddress,
                normalizedEmail,
                rateLimitOptions.Value,
                startedAt,
                cancellationToken)
            .ConfigureAwait(false);
        if (!limit.Allowed)
        {
            return TooManyRequests(context, limit.RetryAfter);
        }

        var account = await hostIdentityAdapter.FindByEmailAsync(normalizedEmail).ConfigureAwait(false);
        if (account is null
            || account.Audience != AdministrativeAudiences.Internal
            || !string.Equals(hostIdentityAdapter.NormalizeEmail(account.Email), normalizedEmail, StringComparison.Ordinal))
        {
            return await NeutralAcceptedAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        var user = await userManager.FindByIdAsync(account.IdentityUserId.ToString("D")).ConfigureAwait(false);
        if (user is null
            || user.AdminUserId != account.AdminUserId
            || !user.EmailConfirmed
            || !string.Equals(user.NormalizedEmail, normalizedEmail, StringComparison.Ordinal))
        {
            return await NeutralAcceptedAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        var adminUser = await dbContext.AdminUsers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == user.AdminUserId, cancellationToken)
            .ConfigureAwait(false);
        if (adminUser?.Audience != AdministrativeAudiences.Internal || adminUser.State != "active")
        {
            return await NeutralAcceptedAsync(startedAt, cancellationToken).ConfigureAwait(false);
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
            return await NeutralAcceptedAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        await dbContext.Entry(user).ReloadAsync(cancellationToken).ConfigureAwait(false);
        adminUser = await dbContext.AdminUsers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == user.AdminUserId, cancellationToken)
            .ConfigureAwait(false);
        if (user.AdminUserId != account.AdminUserId
            || !user.EmailConfirmed
            || !string.Equals(user.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)
            || adminUser?.Audience != AdministrativeAudiences.Internal
            || adminUser.State != "active")
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return await NeutralAcceptedAsync(startedAt, cancellationToken).ConfigureAwait(false);
        }

        var token = await userManager.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        var resetLink = new UriBuilder(new Uri(publicRequest.Origin, "/password-reset"))
        {
            Query = $"token={Uri.EscapeDataString(token)}"
        }.Uri;
        var expiresAt = now + identityOptions.Value.PasswordResetTokenLifetime;
        var envelope = JsonSerializer.Serialize(new InternalPasswordRecoveryMessage(
            user.Email ?? request.Email.Trim(),
            resetLink.AbsoluteUri,
            expiresAt));

        // This prevents a worker that has not claimed a row yet from sending its old envelope.
        // An SMTP call already in flight cannot be recalled, so cancellation is best-effort.
        var pendingDeliveries = await dbContext.IdentityMessageDeliveries
            .FromSql($"""
                SELECT *
                FROM justina.identity_message_deliveries
                WHERE user_id = {user.Id}
                  AND purpose = {IdentityMessagePurposes.InternalPasswordRecovery}
                  AND accepted_at IS NULL
                  AND expired_at IS NULL
                  AND cancelled_at IS NULL
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var delivery in pendingDeliveries)
        {
            delivery.Cancel(now);
        }

        dbContext.IdentityMessageDeliveries.Add(new IdentityMessageDelivery(
            Guid.NewGuid(),
            user.Id,
            IdentityMessagePurposes.InternalPasswordRecovery,
            user.Email ?? request.Email.Trim(),
            envelopeProtector.Protect(envelope),
            now,
            expiresAt));
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return await NeutralAcceptedAsync(startedAt, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IResult> NeutralAcceptedAsync(DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        await responseTiming.WaitUntilMinimumDurationAsync(startedAt, cancellationToken).ConfigureAwait(false);
        return Results.Accepted();
    }

    private static IResult TooManyRequests(HttpContext context, TimeSpan retryAfter)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Password recovery unavailable.");
    }

    private sealed record InternalPasswordRecoveryMessage(
        string Recipient,
        string PasswordResetLink,
        DateTimeOffset ExpiresAt);
}
