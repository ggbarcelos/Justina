using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Documents;

/// <summary>Durable cleanup intent for an object that may have been written to private Storage.</summary>
public sealed class DocumentObjectCleanupEntity
{
    public const string ReservedState = "reserved";
    public const string PendingState = "pending";
    public const string ProcessingState = "processing";
    public const string CompletedState = "completed";
    public const string ExhaustedState = "exhausted";
    public const int MaximumAttempts = 8;
    public static readonly TimeSpan ReservationDelay = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ProcessingLease = TimeSpan.FromMinutes(2);

    private DocumentObjectCleanupEntity()
    {
    }

    public DocumentObjectCleanupEntity(Guid id, string bucketName, string objectKey, DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        BucketName = ValidateBucketName(bucketName);
        ObjectKey = ValidateObjectKey(objectKey);
        CreatedAt = createdAt.ToUniversalTime();
        NextAttemptAt = CreatedAt.Add(ReservationDelay);
        State = ReservedState;
        Revision = 1;
    }

    public Guid Id { get; private set; }
    public string BucketName { get; private set; } = string.Empty;
    public string ObjectKey { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public int AttemptCount { get; private set; }
    public string State { get; private set; } = ReservedState;
    public string? LastFailureCategory { get; private set; }
    public long Revision { get; private set; }

    public void ScheduleDeletion(DateTimeOffset now)
    {
        State = PendingState;
        NextAttemptAt = now.ToUniversalTime();
        LastFailureCategory = null;
        AttemptCount = 0;
        Revision = checked(Revision + 1);
    }

    public void ScheduleImmediately(DateTimeOffset now, string failureCategory)
    {
        if (State is ExhaustedState)
        {
            return;
        }

        State = PendingState;
        NextAttemptAt = now.ToUniversalTime();
        LastFailureCategory = ValidateFailureCategory(failureCategory);
        Revision = checked(Revision + 1);
    }

    public void MarkProcessing(DateTimeOffset now)
    {
        if (State is CompletedState or ExhaustedState)
        {
            throw new InvalidOperationException("Completed cleanup intents cannot be claimed.");
        }

        if (AttemptCount >= MaximumAttempts)
        {
            MarkExhausted("retry_limit_reached");
            return;
        }

        AttemptCount++;
        State = ProcessingState;
        NextAttemptAt = now.ToUniversalTime().Add(ProcessingLease);
        Revision = checked(Revision + 1);
    }

    public void MarkCompleted()
    {
        State = CompletedState;
        NextAttemptAt = null;
        LastFailureCategory = null;
        Revision = checked(Revision + 1);
    }

    public void ScheduleRetry(DateTimeOffset now, string failureCategory)
    {
        if (AttemptCount >= MaximumAttempts)
        {
            MarkExhausted("retry_limit_reached");
            return;
        }

        State = PendingState;
        NextAttemptAt = now.ToUniversalTime().Add(GetRetryDelay(AttemptCount));
        LastFailureCategory = ValidateFailureCategory(failureCategory);
        Revision = checked(Revision + 1);
    }

    private void MarkExhausted(string failureCategory)
    {
        State = ExhaustedState;
        NextAttemptAt = null;
        LastFailureCategory = ValidateFailureCategory(failureCategory);
        Revision = checked(Revision + 1);
    }

    private static TimeSpan GetRetryDelay(int attemptCount) => attemptCount switch
    {
        <= 1 => TimeSpan.FromSeconds(30),
        2 => TimeSpan.FromMinutes(1),
        3 => TimeSpan.FromMinutes(2),
        4 => TimeSpan.FromMinutes(4),
        5 => TimeSpan.FromMinutes(8),
        6 => TimeSpan.FromMinutes(16),
        _ => TimeSpan.FromMinutes(30)
    };

    private static string ValidateBucketName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 128 || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new ArgumentException("Bucket must be a bounded storage identifier.", nameof(value));
        }

        return value;
    }

    private static string ValidateObjectKey(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 512
            || value.StartsWith("/", StringComparison.Ordinal)
            || value.Split('/').Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or "..")
            || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '/' and not '-' and not '_' and not '.'))
        {
            throw new ArgumentException("Storage object key must be an opaque, relative key.", nameof(value));
        }

        return value;
    }

    private static string ValidateFailureCategory(string value)
    {
        if (value is not ("upload_failed" or "metadata_write_failed" or "metadata_check_failed" or "delete_failed" or "storage_bucket_mismatch" or "retry_limit_reached"))
        {
            throw new ArgumentException("Supply a known cleanup failure category.", nameof(value));
        }

        return value;
    }
}

internal sealed class DocumentObjectCleanupEntityConfiguration : IEntityTypeConfiguration<DocumentObjectCleanupEntity>
{
    public void Configure(EntityTypeBuilder<DocumentObjectCleanupEntity> builder)
    {
        builder.ToTable("document_object_cleanup_intents", table =>
        {
            table.HasCheckConstraint("ck_document_object_cleanup_attempts_revision", "attempt_count >= 0 AND revision > 0");
            table.HasCheckConstraint("ck_document_object_cleanup_state", "state IN ('reserved', 'pending', 'processing', 'completed', 'exhausted')");
            table.HasCheckConstraint("ck_document_object_cleanup_schedule", "(state IN ('reserved', 'pending', 'processing') AND next_attempt_at IS NOT NULL) OR (state IN ('completed', 'exhausted') AND next_attempt_at IS NULL)");
            table.HasCheckConstraint("ck_document_object_cleanup_failure_category", "last_failure_category IS NULL OR last_failure_category IN ('upload_failed', 'metadata_write_failed', 'metadata_check_failed', 'delete_failed', 'storage_bucket_mismatch', 'retry_limit_reached')");
            table.HasCheckConstraint("ck_document_object_cleanup_storage_reference", "length(btrim(bucket_name)) > 0 AND length(btrim(object_key)) > 0 AND object_key !~ '(^/|(^|/)\\.\\.?(/|$))'");
        });
        builder.HasKey(item => item.Id).HasName("pk_document_object_cleanup_intents");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.BucketName).HasColumnName("bucket_name").HasMaxLength(128).IsRequired();
        builder.Property(item => item.ObjectKey).HasColumnName("object_key").HasMaxLength(512).IsRequired();
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(item => item.AttemptCount).HasColumnName("attempt_count");
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.LastFailureCategory).HasColumnName("last_failure_category").HasMaxLength(64);
        builder.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => new { item.State, item.NextAttemptAt, item.Id })
            .HasDatabaseName("ix_document_object_cleanup_due");
        builder.HasIndex(item => new { item.BucketName, item.ObjectKey })
            .IsUnique()
            .HasDatabaseName("ux_document_object_cleanup_storage_object");
    }
}
