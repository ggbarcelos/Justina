using System.Globalization;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Justina.Api.Features.Access;

public sealed record RequestPartnerAccessCodeRequest(string? Email);

public sealed class RequestPartnerAccessCodeEndpoint
{
    public static async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken, PublicAudience audience = PublicAudience.Partner)
    {
        VerifyPartnerAccessCodeEndpoint.SetNoStore(context);
        if (context.GetPublicRequestContext().Audience != audience)
        {
            return Results.Unauthorized();
        }

        RequestPartnerAccessCodeRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<RequestPartnerAccessCodeRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return InvalidRequest();
        }
        catch (InvalidOperationException)
        {
            return InvalidRequest();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 320)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["email"] = ["A valid email address is required."]
            });
        }

        var handler = context.RequestServices.GetRequiredService<RequestPartnerAccessCodeHandler>();
        return await handler.ExecuteAsync(context, request, cancellationToken, audience).ConfigureAwait(false);
    }

    private static IResult InvalidRequest() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });
}

public sealed class RequestPartnerAccessCodeHandler(
    JustinaDbContext dbContext,
    HostIdentityAdapter hostIdentityAdapter,
    UserManager<AppIdentityUser> userManager,
    IdentityMessageEnvelopeProtector envelopeProtector,
    PartnerAccessCodeHasher codeHasher,
    PartnerAccessCodeRateLimiter rateLimiter,
    PartnerAccessCodeResponseTiming responseTiming,
    IOptions<PartnerAccessCodeOptions> codeOptions,
    TimeProvider timeProvider)
{
    public async Task<IResult> ExecuteAsync(
        HttpContext context,
        RequestPartnerAccessCodeRequest request,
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
        var neutralResponseStartedAt = timeProvider.GetUtcNow();
        var normalizedEmail = hostIdentityAdapter.NormalizeEmail(request.Email!);
        var rateLimit = await rateLimiter.TryBeginRequestAsync(
                context.Connection.RemoteIpAddress,
                normalizedEmail,
                options,
                neutralResponseStartedAt,
                cancellationToken)
            .ConfigureAwait(false);
        if (!rateLimit.Allowed)
        {
            return TooManyRequests(context, rateLimit.RetryAfter);
        }

        // Only partner accounts count as registered for this login audience.
        var account = await hostIdentityAdapter.FindByEmailAsync(normalizedEmail).ConfigureAwait(false);
        if (account is null
            || account.Audience != identityAudience
            || !string.Equals(hostIdentityAdapter.NormalizeEmail(account.Email), normalizedEmail, StringComparison.Ordinal))
        {
            await responseTiming.WaitUntilMinimumDurationAsync(neutralResponseStartedAt, cancellationToken).ConfigureAwait(false);
            if (internalAccess) return Results.Accepted();
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Partner email not found.");
        }

        var identityUser = await userManager.FindByIdAsync(account.IdentityUserId.ToString("D")).ConfigureAwait(false);
        if (identityUser is null || identityUser.AdminUserId != account.AdminUserId
            || identityUser.NormalizedEmail != normalizedEmail)
            return await NeutralAcceptedAsync(neutralResponseStartedAt, cancellationToken);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await PartnerAccessCodeConcurrencyLock.AcquireAsync(dbContext, identityUser.Id, cancellationToken)
            .ConfigureAwait(false);
        // Sample issuance time after serialization. A request can wait behind another reissue;
        // using its earlier timestamp could make it precede the code it is replacing.
        var now = timeProvider.GetUtcNow();
        await dbContext.Entry(identityUser).ReloadAsync(cancellationToken);
        var partner = internalAccess ? null : await hostIdentityAdapter.ReadActivePartnerIdentityAsync(identityUser, null, cancellationToken);
        if (identityUser.NormalizedEmail != normalizedEmail || (internalAccess
            ? !await hostIdentityAdapter.IsActiveInternalIdentityAsync(identityUser, now, cancellationToken)
            : partner is null))
            return await NeutralAcceptedAsync(neutralResponseStartedAt, cancellationToken);

        var purpose = internalAccess ? IdentityMessagePurposes.InternalAccessCode : IdentityMessagePurposes.PartnerAccessCode;
        var previousCodes = await dbContext.PartnerAccessCodes
            .FromSql($"""
                SELECT * FROM justina.partner_access_codes
                WHERE user_id = {identityUser.Id}
                ORDER BY issued_at DESC
                LIMIT 1
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var previousCode = previousCodes.SingleOrDefault();
        var carriedFailures = Math.Min(
            previousCode?.GetFailureCountForReissue(now, options.AttemptLimitWindow) ?? 0,
            options.MaxFailedAttempts);
        var carriedLastFailedAt = carriedFailures == 0 ? null : previousCode!.LastFailedAt;
        if (carriedFailures >= options.MaxFailedAttempts)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return await NeutralAcceptedAsync(neutralResponseStartedAt, cancellationToken).ConfigureAwait(false);
        }

        var code = PartnerAccessCodeHasher.GenerateCode(options.Digits);
        var issuedCode = new PartnerAccessCode(
            Guid.NewGuid(),
            identityUser.Id,
            partner?.PartnerId,
            partner?.ContactId,
            normalizedEmail,
            codeHasher.ComputeDigest(identityUser.Id, partner?.PartnerId, partner?.ContactId, normalizedEmail, code),
            now,
            now + options.Lifetime,
            options.MaxFailedAttempts,
            carriedFailures,
            carriedLastFailedAt);

        var currentCodes = await dbContext.PartnerAccessCodes
            .Where(item => item.UserId == identityUser.Id && item.ConsumedAt == null && item.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var currentCode in currentCodes)
        {
            currentCode.TryRevoke(now);
        }

        var pendingDeliveries = await dbContext.IdentityMessageDeliveries
            .Where(item => item.UserId == identityUser.Id
                && item.Purpose == purpose
                && item.AcceptedAt == null
                && item.ExpiredAt == null
                && item.CancelledAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var delivery in pendingDeliveries)
        {
            delivery.Cancel(now);
        }

        dbContext.PartnerAccessCodes.Add(issuedCode);
        var recipient = identityUser.Email ?? request.Email!.Trim();
        var loginLink = new UriBuilder(new Uri(publicRequest.Origin, "/login"))
        {
            Query = internalAccess ? "step=code" : $"step=code&email={Uri.EscapeDataString(recipient)}"
        }.Uri.AbsoluteUri;
        var message = JsonSerializer.Serialize(new PartnerAccessCodeMessage(
            Recipient: recipient,
            Subject: "Seu código de acesso Justina",
            LoginLink: loginLink,
            Code: code,
            ExpiresAt: issuedCode.ExpiresAt));
        dbContext.IdentityMessageDeliveries.Add(new IdentityMessageDelivery(
            Guid.NewGuid(),
            identityUser.Id,
            purpose,
            recipient,
            envelopeProtector.Protect(message),
            now,
            issuedCode.ExpiresAt));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (IsOpenCodeConflict(exception))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            // A simultaneous request may have won the single-open-code constraint. Keep the
            // public response neutral; the winning request already queued the current message.
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            // Another request replaced the same code or outbox envelope first. This issuance
            // loses safely and the public response remains the same neutral 202.
        }

        return await NeutralAcceptedAsync(neutralResponseStartedAt, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IResult> NeutralAcceptedAsync(
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        await responseTiming.WaitUntilMinimumDurationAsync(startedAt, cancellationToken).ConfigureAwait(false);
        return Results.Accepted();
    }

    private static bool IsOpenCodeConflict(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres
                && postgres.SqlState == PostgresErrorCodes.UniqueViolation
                && postgres.ConstraintName == "ux_partner_access_codes_open_user")
            {
                return true;
            }
        }

        return false;
    }

    private static IResult TooManyRequests(HttpContext context, TimeSpan retryAfter)
    {
        context.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(retryAfter.TotalSeconds))
            .ToString(CultureInfo.InvariantCulture);
        return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Access code unavailable.");
    }

    private sealed record PartnerAccessCodeMessage(
        string Recipient,
        string Subject,
        string LoginLink,
        string Code,
        DateTimeOffset ExpiresAt);
}

/// <summary>Applies a small minimum-duration floor to neutral code-request responses.</summary>
public sealed class PartnerAccessCodeResponseTiming(TimeProvider timeProvider)
{
    public static TimeSpan MinimumNeutralResponseDuration { get; } = TimeSpan.FromMilliseconds(250);

    public async Task WaitUntilMinimumDurationAsync(DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var remaining = GetRemainingDelay(startedAt, timeProvider.GetUtcNow(), MinimumNeutralResponseDuration);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    public static TimeSpan GetRemainingDelay(
        DateTimeOffset startedAt,
        DateTimeOffset now,
        TimeSpan minimumDuration)
    {
        if (minimumDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumDuration));
        }

        var elapsed = now < startedAt ? TimeSpan.Zero : now - startedAt;
        return elapsed >= minimumDuration ? TimeSpan.Zero : minimumDuration - elapsed;
    }
}
