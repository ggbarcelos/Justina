using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.PreContracts;

/// <summary>Durable HTTP idempotency record for one authorized pre-contract resume request.</summary>
public sealed class PreContractResumeReceipt
{
    private PreContractResumeReceipt()
    {
    }

    public PreContractResumeReceipt(
        Guid id,
        Guid actorUserId,
        Guid externalOperationId,
        string idempotencyKeyHash,
        string requestFingerprint,
        DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        ActorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        ExternalOperationId = PersistenceValue.RequiredId(externalOperationId, nameof(externalOperationId));
        IdempotencyKeyHash = RequiredHash(idempotencyKeyHash, nameof(idempotencyKeyHash));
        RequestFingerprint = RequiredHash(requestFingerprint, nameof(requestFingerprint));
        CreatedAt = createdAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid ActorUserId { get; private set; }
    public Guid ExternalOperationId { get; private set; }
    public string IdempotencyKeyHash { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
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

internal sealed class PreContractResumeReceiptConfiguration : IEntityTypeConfiguration<PreContractResumeReceipt>
{
    public void Configure(EntityTypeBuilder<PreContractResumeReceipt> builder)
    {
        builder.ToTable("pre_contract_resume_receipts", table =>
            table.HasCheckConstraint(
                "ck_pre_contract_resume_receipts_hashes",
                "idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$'"));
        builder.HasKey(item => item.Id).HasName("pk_pre_contract_resume_receipts");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(item => item.ExternalOperationId).HasColumnName("external_operation_id");
        builder.Property(item => item.IdempotencyKeyHash).HasColumnName("idempotency_key_hash").HasMaxLength(64).IsRequired();
        builder.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").HasMaxLength(64).IsRequired();
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(item => new { item.ActorUserId, item.IdempotencyKeyHash })
            .IsUnique()
            .HasDatabaseName("ux_pre_contract_resume_receipts_actor_key");
        builder.HasIndex(item => item.ExternalOperationId)
            .HasDatabaseName("ix_pre_contract_resume_receipts_external_operation");
        builder.HasOne<ExternalOperation>()
            .WithMany()
            .HasForeignKey(item => item.ExternalOperationId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contract_resume_receipts_external_operation");
    }
}
