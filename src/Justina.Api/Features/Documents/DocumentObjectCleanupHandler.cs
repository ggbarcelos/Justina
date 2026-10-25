using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Documents;

/// <summary>Claims and retries durable cleanup intents for private document objects.</summary>
public sealed class DocumentObjectCleanupHandler(
    JustinaDbContext dbContext,
    IPrivateStorageClient storageClient,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<DocumentObjectCleanupHandler> logger)
{
    private const int BatchSize = 32;

    /// <summary>Processes a bounded batch of due cleanup intents.</summary>
    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var processed = 0;
        for (var index = 0; index < BatchSize; index++)
        {
            var claim = await ClaimNextAsync(cleanupId: null, cancellationToken).ConfigureAwait(false);
            if (claim is null)
            {
                break;
            }

            if (!claim.DeleteRequired)
            {
                continue;
            }

            processed++;
            await ProcessClaimedObjectAsync(claim, cancellationToken).ConfigureAwait(false);
        }

        return processed;
    }

    /// <summary>Attempts one specific intent after the upload request confirms metadata is absent.</summary>
    public async Task<bool> ProcessOneAsync(Guid cleanupId, CancellationToken cancellationToken)
    {
        if (cleanupId == Guid.Empty)
        {
            throw new ArgumentException("Cleanup intent is required.", nameof(cleanupId));
        }

        var claim = await ClaimNextAsync(cleanupId, cancellationToken).ConfigureAwait(false);
        if (claim is null || !claim.DeleteRequired)
        {
            return false;
        }

        return await ProcessClaimedObjectAsync(claim, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CleanupClaim?> ClaimNextAsync(Guid? cleanupId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        IQueryable<DocumentObjectCleanupEntity> query;
        if (cleanupId is Guid id)
        {
            query = dbContext.DocumentObjectCleanupIntents.FromSql($"""
                SELECT * FROM justina.document_object_cleanup_intents
                WHERE id = {id}
                    AND state IN ('reserved', 'pending', 'processing')
                    AND next_attempt_at <= {now}
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """);
        }
        else
        {
            query = dbContext.DocumentObjectCleanupIntents.FromSql($"""
                SELECT * FROM justina.document_object_cleanup_intents
                WHERE state IN ('reserved', 'pending', 'processing')
                    AND next_attempt_at <= {now}
                ORDER BY next_attempt_at, id
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """);
        }

        var intent = await query.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (intent is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        // Claiming changes the concurrency token under a row lock. The upload's atomic
        // DocumentEntity + cleanup-state save either commits first (and this row is completed)
        // or loses the revision race and cannot commit a document after cleanup starts.
        intent.MarkProcessing(now);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var deleteRequired = intent.State == DocumentObjectCleanupEntity.ProcessingState;
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CleanupClaim(intent.Id, intent.BucketName, intent.ObjectKey, deleteRequired);
    }

    private async Task<bool> ProcessClaimedObjectAsync(CleanupClaim claim, CancellationToken cancellationToken)
    {
        bool isReferenced;
        try
        {
            isReferenced = await dbContext.Documents.AsNoTracking()
                .AnyAsync(document => document.BucketName == claim.BucketName && document.ObjectKey == claim.ObjectKey,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsPersistenceFailure(exception, cancellationToken))
        {
            try
            {
                await ScheduleRetryAsync(claim.IntentId, "metadata_check_failed", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception retryException) when (IsPersistenceFailure(retryException, cancellationToken))
            {
                // The processing lease remains durable if the database cannot persist backoff.
            }

            logger.LogWarning(
                "Private document reconciliation was deferred with category {FailureCategory}.",
                "document_cleanup.metadata_check_failed");
            return false;
        }

        if (isReferenced)
        {
            await CompleteClaimAsync(claim.IntentId, cancellationToken).ConfigureAwait(false);
            return false;
        }

        var configuredBucket = configuration["Storage:DocumentsBucket"]?.Trim();
        if (!string.Equals(configuredBucket, claim.BucketName, StringComparison.Ordinal))
        {
            await ScheduleRetryAsync(claim.IntentId, "storage_bucket_mismatch", cancellationToken).ConfigureAwait(false);
            logger.LogWarning(
                "Private document cleanup was deferred with category {FailureCategory}.",
                "document_cleanup.storage_bucket_mismatch");
            return false;
        }

        try
        {
            await storageClient.DeleteAsync(claim.ObjectKey, cancellationToken).ConfigureAwait(false);
            await CompleteClaimAsync(claim.IntentId, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            await ScheduleRetryAsync(claim.IntentId, "delete_failed", cancellationToken).ConfigureAwait(false);
            logger.LogWarning(
                "Private document cleanup was scheduled for retry with category {FailureCategory}.",
                "document_cleanup.delete_failed");
            return true;
        }
    }

    private async Task CompleteClaimAsync(Guid cleanupId, CancellationToken cancellationToken)
    {
        var intent = await dbContext.DocumentObjectCleanupIntents
            .SingleAsync(item => item.Id == cleanupId, cancellationToken)
            .ConfigureAwait(false);
        intent.MarkCompleted();
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ScheduleRetryAsync(Guid cleanupId, string failureCategory, CancellationToken cancellationToken)
    {
        var intent = await dbContext.DocumentObjectCleanupIntents
            .SingleAsync(item => item.Id == cleanupId, cancellationToken)
            .ConfigureAwait(false);
        intent.ScheduleRetry(timeProvider.GetUtcNow(), failureCategory);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsStorageFailure(Exception exception) =>
        exception is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException;

    private static bool IsPersistenceFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is DbUpdateException or DbUpdateConcurrencyException or Npgsql.NpgsqlException or InvalidOperationException;

    private sealed record CleanupClaim(Guid IntentId, string BucketName, string ObjectKey, bool DeleteRequired);
}
