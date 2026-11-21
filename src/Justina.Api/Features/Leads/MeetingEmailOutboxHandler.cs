using System.Security.Cryptography;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Leads;

/// <summary>Retries encrypted meeting mail until SMTP accepts it or its delivery window expires.</summary>
public sealed class MeetingEmailOutboxHandler(
    JustinaDbContext dbContext,
    IdentityMessageEnvelopeProtector envelopeProtector,
    IIdentityMessageSender messageSender,
    TimeProvider timeProvider,
    ILogger<MeetingEmailOutboxHandler> logger)
{
    private const int BatchSize = 32;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        await ExpirePendingAsync(cancellationToken).ConfigureAwait(false);
        var attempted = 0;
        for (; attempted < BatchSize; attempted++)
        {
            var delivery = await ClaimNextAsync(cancellationToken).ConfigureAwait(false);
            if (delivery is null) break;
            await DeliverAsync(delivery, cancellationToken).ConfigureAwait(false);
        }
        return attempted;
    }

    private async Task ExpirePendingAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var expired = await dbContext.MeetingEmailDeliveries.FromSql($"""
            SELECT * FROM justina.meeting_email_deliveries
            WHERE protected_envelope IS NOT NULL AND accepted_at IS NULL AND expired_at IS NULL
                AND expires_at <= {now}
            ORDER BY expires_at, id LIMIT {BatchSize} FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var delivery in expired) delivery.MarkExpired(now);
        if (expired.Count > 0) await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        foreach (var delivery in expired)
            logger.LogInformation("Meeting email {DeliveryId} expired ({FailureCategory}).", delivery.Id, "meeting_email.expired");
    }

    private async Task<MeetingEmailDeliveryEntity?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var retryCutoff = now - RetryDelay;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var delivery = await dbContext.MeetingEmailDeliveries.FromSql($"""
            SELECT * FROM justina.meeting_email_deliveries
            WHERE protected_envelope IS NOT NULL AND accepted_at IS NULL AND expired_at IS NULL
                AND expires_at > {now} AND (last_attempt_at IS NULL OR last_attempt_at <= {retryCutoff})
            ORDER BY created_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
            """).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (delivery is not null)
        {
            delivery.RecordAttempt(now);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return delivery;
    }

    private async Task DeliverAsync(MeetingEmailDeliveryEntity delivery, CancellationToken cancellationToken)
    {
        IdentityMailContent message;
        try
        {
            var protectedEnvelope = delivery.ProtectedEnvelope
                ?? throw new InvalidOperationException("The claimed meeting email has no envelope.");
            var json = envelopeProtector.Unprotect(protectedEnvelope);
            var envelope = JsonSerializer.Deserialize<MeetingEmailEnvelope>(json)
                ?? throw new MeetingEmailEnvelopeException();
            if (!string.Equals(envelope.Recipient.Trim(), delivery.RecipientEmail, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(envelope.Subject)
                || string.IsNullOrWhiteSpace(envelope.TextBody)
                || string.IsNullOrWhiteSpace(envelope.HtmlBody))
                throw new MeetingEmailEnvelopeException();
            message = new IdentityMailContent(envelope.Recipient, envelope.Subject,
                envelope.TextBody, envelope.HtmlBody, envelope.CalendarContent);
        }
        catch (CryptographicException)
        {
            LogPendingFailure(delivery.Id, "meeting_email.envelope_invalid");
            return;
        }
        catch (JsonException)
        {
            LogPendingFailure(delivery.Id, "meeting_email.content_invalid");
            return;
        }
        catch (MeetingEmailEnvelopeException)
        {
            LogPendingFailure(delivery.Id, "meeting_email.content_invalid");
            return;
        }

        try
        {
            await messageSender.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            LogPendingFailure(delivery.Id, "meeting_email.smtp_failure");
            return;
        }

        try
        {
            delivery.MarkAccepted(timeProvider.GetUtcNow());
            await dbContext.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            logger.LogInformation("SMTP accepted meeting email {DeliveryId}; recipient delivery is not confirmed.", delivery.Id);
        }
        catch (InvalidOperationException)
        {
            LogPendingFailure(delivery.Id, "meeting_email.acceptance_not_recorded");
        }
        catch (DbUpdateConcurrencyException)
        {
            dbContext.Entry(delivery).State = EntityState.Detached;
            logger.LogInformation("Meeting email {DeliveryId} changed while delivery was in flight.", delivery.Id);
        }
    }

    private void LogPendingFailure(Guid deliveryId, string category) =>
        logger.LogWarning("Meeting email {DeliveryId} remains pending with failure category {FailureCategory}.", deliveryId, category);

    private sealed class MeetingEmailEnvelopeException : Exception { }
}
