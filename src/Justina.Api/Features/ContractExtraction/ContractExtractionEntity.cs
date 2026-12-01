using Justina.Api.Features.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.ContractExtraction;

public sealed class ContractExtractionEntity
{
    public const string Pending = "pending";
    public const string Processing = "processing";
    public const string Ready = "ready_for_review";
    public const string Failed = "failed";

    public ContractExtractionEntity(Guid documentId) => DocumentId = documentId;

    public Guid DocumentId { get; private set; }
    public DocumentEntity Document { get; private set; } = null!;
    public string Status { get; set; } = Pending;
    public int Attempt { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public string? ResultJson { get; set; }
    public string? BacenReferenceJson { get; set; }
    public string? FailureCode { get; set; }
}

internal sealed class ContractExtractionConfiguration : IEntityTypeConfiguration<ContractExtractionEntity>
{
    public void Configure(EntityTypeBuilder<ContractExtractionEntity> builder)
    {
        builder.ToTable("contract_extractions", table =>
        {
            table.HasCheckConstraint("ck_contract_extractions_status",
                """
                attempt >= 0 AND (
                    (status = 'pending' AND lease_until IS NULL AND result IS NULL AND failure_code IS NULL) OR
                    (status = 'processing' AND lease_until IS NOT NULL AND result IS NULL AND failure_code IS NULL) OR
                    (status = 'ready_for_review' AND lease_until IS NULL AND result IS NOT NULL AND failure_code IS NULL) OR
                    (status = 'failed' AND lease_until IS NULL AND result IS NULL AND failure_code IS NOT NULL)
                )
                """);
        });
        builder.HasKey(row => row.DocumentId);
        builder.Property(row => row.DocumentId).HasColumnName("document_id").ValueGeneratedNever();
        builder.Property(row => row.Status).HasColumnName("status").HasMaxLength(24);
        builder.Property(row => row.Attempt).HasColumnName("attempt");
        builder.Property(row => row.LeaseUntil).HasColumnName("lease_until");
        builder.Property(row => row.ResultJson).HasColumnName("result").HasColumnType("jsonb");
        builder.Property(row => row.BacenReferenceJson).HasColumnName("bacen_reference").HasColumnType("jsonb");
        builder.Property(row => row.FailureCode).HasColumnName("failure_code").HasMaxLength(48);
        builder.HasIndex(row => new { row.Status, row.LeaseUntil });
        builder.HasOne(row => row.Document).WithOne().HasForeignKey<ContractExtractionEntity>(row => row.DocumentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
