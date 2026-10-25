using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Infrastructure.Persistence;

public enum ExternalOperationState
{
    Pending,
    Processing,
    Succeeded,
    Failed,
    Unknown
}

public readonly record struct ExternalOperationLease(Guid Id, long Generation);

/// <summary>
/// Durable intent. The executor must load the referenced data and reauthorize the stored actor/action/resource
/// immediately before an external effect. No authorization decision or legal payload is retained here.
/// </summary>
public sealed class ExternalOperation
{
    private ExternalOperation()
    {
    }

    public ExternalOperation(
        Guid attendanceId,
        string operationType,
        Guid requestedByUserId,
        string action,
        string resourceType,
        Guid resourceId,
        long resourceVersion,
        string idempotencyKey,
        string requestFingerprint,
        DateTimeOffset requestedAt)
    {
        Id = Guid.NewGuid();
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        OperationType = PersistenceValue.TechnicalCode(operationType, nameof(operationType));
        RequestedByUserId = PersistenceValue.RequiredId(requestedByUserId, nameof(requestedByUserId));
        Action = PersistenceValue.TechnicalCode(action, nameof(action));
        ResourceType = PersistenceValue.TechnicalCode(resourceType, nameof(resourceType));
        ResourceId = PersistenceValue.RequiredId(resourceId, nameof(resourceId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resourceVersion);
        ResourceVersion = resourceVersion;
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (idempotencyKey.Length > 512)
        {
            throw new ArgumentException("The replay key is too long.", nameof(idempotencyKey));
        }

        IdempotencyKeyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)));
        RequestFingerprint = ValidateFingerprint(requestFingerprint);
        State = ExternalOperationState.Pending;
        CreatedAt = requestedAt.ToUniversalTime();
        UpdatedAt = CreatedAt;
        NextAttemptAt = CreatedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid AttendanceId { get; private set; }
    public string OperationType { get; private set; } = string.Empty;
    public Guid RequestedByUserId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string ResourceType { get; private set; } = string.Empty;
    public Guid ResourceId { get; private set; }
    public long ResourceVersion { get; private set; }
    public string IdempotencyKeyHash { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public ExternalOperationState State { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public Guid? LeaseId { get; private set; }
    public long LeaseGeneration { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public string? LastFailureCode { get; private set; }
    public long Version { get; private set; }

    public bool MatchesRequestFingerprint(string fingerprint) =>
        string.Equals(RequestFingerprint, ValidateFingerprint(fingerprint), StringComparison.Ordinal);

    /// <summary>Claim and save this version before performing work; a concurrent save must fail.</summary>
    public ExternalOperationLease BeginAttempt(Guid leaseId, DateTimeOffset now, TimeSpan leaseDuration)
    {
        PersistenceValue.RequiredId(leaseId, nameof(leaseId));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);
        now = ValidateTime(now);
        if (State is ExternalOperationState.Succeeded or ExternalOperationState.Failed
            || State == ExternalOperationState.Processing && LeaseExpiresAt > now
            || NextAttemptAt > now)
        {
            throw new InvalidOperationException("This operation cannot be claimed at this time.");
        }

        var leaseExpiresAt = now.Add(leaseDuration);
        var nextGeneration = checked(LeaseGeneration + 1);
        var nextAttemptCount = checked(AttemptCount + 1);
        LeaseId = leaseId;
        LeaseGeneration = nextGeneration;
        LeaseExpiresAt = leaseExpiresAt;
        AttemptCount = nextAttemptCount;
        LastAttemptAt = now;
        NextAttemptAt = null;
        State = ExternalOperationState.Processing;
        Touch(now);
        return new ExternalOperationLease(leaseId, LeaseGeneration);
    }

    public void Complete(ExternalOperationLease lease, DateTimeOffset now)
    {
        now = RequireLease(lease, now);
        State = ExternalOperationState.Succeeded;
        FinishedAt = now;
        ClearLease();
        Touch(now);
    }

    public void ScheduleRetry(
        ExternalOperationLease lease,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        string failureCode,
        bool outcomeUnknown = false)
    {
        now = RequireLease(lease, now);
        nextAttemptAt = nextAttemptAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(nextAttemptAt, now);
        LastFailureCode = PersistenceValue.TechnicalCode(failureCode, nameof(failureCode));
        State = outcomeUnknown ? ExternalOperationState.Unknown : ExternalOperationState.Pending;
        NextAttemptAt = nextAttemptAt;
        ClearLease();
        Touch(now);
    }

    /// <summary>Brings an authorized, pending retry forward without weakening the lease fence.</summary>
    public bool RequestRetry(DateTimeOffset now)
    {
        now = ValidateTime(now);
        if (State != ExternalOperationState.Pending
            || LeaseId is not null
            || LeaseExpiresAt is not null
            || FinishedAt is not null
            || NextAttemptAt is null)
        {
            throw new InvalidOperationException("Only a pending operation without a lease can be resumed.");
        }

        if (NextAttemptAt <= now)
        {
            return false;
        }

        NextAttemptAt = now;
        Touch(now);
        return true;
    }

    public void Fail(ExternalOperationLease lease, DateTimeOffset now, string failureCode)
    {
        now = RequireLease(lease, now);
        LastFailureCode = PersistenceValue.TechnicalCode(failureCode, nameof(failureCode));
        State = ExternalOperationState.Failed;
        FinishedAt = now;
        ClearLease();
        Touch(now);
    }

    private DateTimeOffset RequireLease(ExternalOperationLease lease, DateTimeOffset now)
    {
        now = ValidateTime(now);
        if (State != ExternalOperationState.Processing || LeaseId != lease.Id || LeaseGeneration != lease.Generation
            || LeaseExpiresAt is null || LeaseExpiresAt <= now)
        {
            throw new InvalidOperationException("The operation lease is missing, expired or owned by another attempt.");
        }

        return now;
    }

    private DateTimeOffset ValidateTime(DateTimeOffset now)
    {
        now = now.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(now, UpdatedAt);
        return now;
    }

    private void ClearLease()
    {
        LeaseId = null;
        LeaseExpiresAt = null;
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version = checked(Version + 1);
    }

    private static string ValidateFingerprint(string value)
    {
        if (value is null || value.Length != 64 || value.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new ArgumentException("Supply the SHA-256 fingerprint of the canonical request.", nameof(value));
        }

        return value.ToLowerInvariant();
    }
}

internal sealed class ExternalOperationConfiguration : IEntityTypeConfiguration<ExternalOperation>
{
    public void Configure(EntityTypeBuilder<ExternalOperation> builder)
    {
        builder.ToTable("external_operations", table =>
        {
            table.HasCheckConstraint("ck_external_operations_versions", "resource_version > 0 AND version > 0 AND attempt_count >= 0 AND lease_generation >= 0");
            table.HasCheckConstraint("ck_external_operations_fingerprints", "idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_external_operations_codes",
                "operation_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND action ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                "AND resource_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                "AND (last_failure_code IS NULL OR last_failure_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
            table.HasCheckConstraint("ck_external_operations_state",
                "(state = 'Processing' AND lease_id IS NOT NULL AND lease_expires_at IS NOT NULL AND next_attempt_at IS NULL AND finished_at IS NULL) " +
                "OR (state IN ('Pending', 'Unknown') AND lease_id IS NULL AND lease_expires_at IS NULL AND next_attempt_at IS NOT NULL AND finished_at IS NULL) " +
                "OR (state IN ('Succeeded', 'Failed') AND lease_id IS NULL AND lease_expires_at IS NULL AND next_attempt_at IS NULL AND finished_at IS NOT NULL)");
            table.HasCheckConstraint("ck_external_operations_times",
                "updated_at >= created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) " +
                "AND (next_attempt_at IS NULL OR next_attempt_at >= updated_at) " +
                "AND (lease_expires_at IS NULL OR lease_expires_at > updated_at) " +
                "AND (finished_at IS NULL OR finished_at >= created_at)");
        });
        builder.HasKey(item => item.Id).HasName("pk_external_operations");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.OperationType).HasColumnName("operation_type").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.RequestedByUserId).HasColumnName("requested_by_user_id");
        builder.Property(item => item.Action).HasColumnName("action").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.ResourceType).HasColumnName("resource_type").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.ResourceId).HasColumnName("resource_id");
        builder.Property(item => item.ResourceVersion).HasColumnName("resource_version");
        builder.Property(item => item.IdempotencyKeyHash).HasColumnName("idempotency_key_hash").HasMaxLength(64);
        builder.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").HasMaxLength(64);
        builder.Property(item => item.State).HasColumnName("state").HasConversion<string>().HasMaxLength(24);
        builder.Property(item => item.AttemptCount).HasColumnName("attempt_count");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.LastAttemptAt).HasColumnName("last_attempt_at");
        builder.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(item => item.FinishedAt).HasColumnName("finished_at");
        builder.Property(item => item.LeaseId).HasColumnName("lease_id");
        builder.Property(item => item.LeaseGeneration).HasColumnName("lease_generation");
        builder.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
        builder.Property(item => item.LastFailureCode).HasColumnName("last_failure_code").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => new { item.OperationType, item.ResourceType, item.ResourceId, item.ResourceVersion })
            .IsUnique().HasDatabaseName("ux_external_operations_business");
        builder.HasIndex(item => new { item.RequestedByUserId, item.Action, item.IdempotencyKeyHash })
            .IsUnique().HasDatabaseName("ux_external_operations_replay");
        builder.HasIndex(item => new { item.State, item.NextAttemptAt }).HasDatabaseName("ix_external_operations_due");
        builder.HasIndex(item => new { item.State, item.LeaseExpiresAt }).HasDatabaseName("ix_external_operations_lease");
    }
}
