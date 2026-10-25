using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Minutes;

/// <summary>Durable HTTP idempotency receipt for confirming one immutable minute version.</summary>
public sealed class MinuteConfirmationReceipt
{
    private MinuteConfirmationReceipt()
    {
    }

    public MinuteConfirmationReceipt(
        Guid id,
        Guid actorUserId,
        Guid attendanceId,
        Guid minuteVersionId,
        int minuteVersionNumber,
        string idempotencyKeyHash,
        string requestFingerprint,
        bool advanceToProposal,
        Guid? externalOperationId,
        DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        ActorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        MinuteVersionId = PersistenceValue.RequiredId(minuteVersionId, nameof(minuteVersionId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minuteVersionNumber);
        MinuteVersionNumber = minuteVersionNumber;
        IdempotencyKeyHash = RequiredHash(idempotencyKeyHash, nameof(idempotencyKeyHash));
        RequestFingerprint = RequiredHash(requestFingerprint, nameof(requestFingerprint));
        AdvanceToProposal = advanceToProposal;
        if (advanceToProposal != externalOperationId.HasValue)
        {
            throw new ArgumentException("Only an advanced confirmation may reference a pre-contract operation.", nameof(externalOperationId));
        }

        ExternalOperationId = externalOperationId;
        CreatedAt = createdAt.ToUniversalTime();
        MinuteVersionState = MinuteVersionStates.Confirmed;
    }

    public Guid Id { get; private set; }
    public Guid ActorUserId { get; private set; }
    public Guid AttendanceId { get; private set; }
    public Guid MinuteVersionId { get; private set; }
    public int MinuteVersionNumber { get; private set; }
    public string MinuteVersionState { get; private set; } = MinuteVersionStates.Confirmed;
    public string IdempotencyKeyHash { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public bool AdvanceToProposal { get; private set; }
    public Guid? ExternalOperationId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private static string RequiredHash(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length != 64 || !value.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Value must be a 64-character SHA-256 hex digest.", parameterName);
        }

        return value.ToLowerInvariant();
    }
}

internal sealed class MinuteConfirmationReceiptConfiguration : IEntityTypeConfiguration<MinuteConfirmationReceipt>
{
    public void Configure(EntityTypeBuilder<MinuteConfirmationReceipt> builder)
    {
        builder.ToTable("minute_confirmation_receipts", table =>
            table.HasCheckConstraint(
                "ck_minute_confirmation_receipts_operation",
                "minute_version_state = 'confirmed' AND " +
                "idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$' AND " +
                "((advance_to_proposal AND external_operation_id IS NOT NULL) OR " +
                "(NOT advance_to_proposal AND external_operation_id IS NULL))"));
        builder.HasKey(item => item.Id).HasName("pk_minute_confirmation_receipts");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.MinuteVersionId).HasColumnName("minute_version_id");
        builder.Property(item => item.MinuteVersionNumber).HasColumnName("minute_version_number");
        builder.Property(item => item.MinuteVersionState).HasColumnName("minute_version_state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.IdempotencyKeyHash).HasColumnName("idempotency_key_hash").HasMaxLength(64).IsRequired();
        builder.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").HasMaxLength(64).IsRequired();
        builder.Property(item => item.AdvanceToProposal).HasColumnName("advance_to_proposal");
        builder.Property(item => item.ExternalOperationId).HasColumnName("external_operation_id");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(item => new { item.ActorUserId, item.IdempotencyKeyHash })
            .IsUnique()
            .HasDatabaseName("ux_minute_confirmation_receipts_actor_key");
        builder.HasIndex(item => item.ExternalOperationId)
            .HasDatabaseName("ix_minute_confirmation_receipts_external_operation");
        builder.HasIndex(item => new
            {
                item.MinuteVersionId,
                item.AttendanceId,
                item.MinuteVersionNumber,
                item.MinuteVersionState
            })
            .HasDatabaseName("ix_minute_confirmation_receipts_minute_version");
        builder.HasOne<MinuteVersion>()
            .WithMany()
            .HasForeignKey(item => new
            {
                item.MinuteVersionId,
                item.AttendanceId,
                item.MinuteVersionNumber,
                item.MinuteVersionState
            })
            .HasPrincipalKey(item => new { item.Id, item.AttendanceId, item.Number, item.State })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_confirmation_receipts_confirmed_version");
        builder.HasOne<ExternalOperation>()
            .WithMany()
            .HasForeignKey(item => item.ExternalOperationId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_confirmation_receipts_external_operation");
    }
}
