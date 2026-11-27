using System.Security.Cryptography;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Documents;

/// <summary>Metadata for a PDF stored in the private Storage bucket; no URL or client credential is persisted.</summary>
public sealed class DocumentEntity
{
    public const string ReceivedState = "received";

    private DocumentEntity()
    {
    }

    public DocumentEntity(
        Guid id,
        Guid attendanceId,
        Guid? itemId,
        Guid uploadedByUserId,
        DateTimeOffset uploadedAt,
        string bucketName,
        string objectKey,
        string contentType,
        long sizeBytes,
        string sha256Checksum,
        string idempotencyKeyHash,
        string requestFingerprint,
        string category = "other")
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        ItemId = itemId is null ? null : PersistenceValue.RequiredId(itemId.Value, nameof(itemId));
        UploadedByUserId = PersistenceValue.RequiredId(uploadedByUserId, nameof(uploadedByUserId));
        ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);
        if (bucketName.Length > 128 || bucketName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new ArgumentException("Bucket must be a bounded storage identifier.", nameof(bucketName));
        }

        BucketName = bucketName;
        ObjectKey = ValidateObjectKey(objectKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        if (!string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Only PDF documents are accepted.", nameof(contentType));
        }

        ContentType = "application/pdf";
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sizeBytes);
        SizeBytes = sizeBytes;
        Sha256Checksum = ValidateSha256(sha256Checksum, nameof(sha256Checksum));
        IdempotencyKeyHash = ValidateSha256(idempotencyKeyHash, nameof(idempotencyKeyHash));
        RequestFingerprint = ValidateSha256(requestFingerprint, nameof(requestFingerprint));
        Category = category;
        State = ReceivedState;
        UploadedAt = uploadedAt.ToUniversalTime();
        Revision = 1;
    }

    public Guid Id { get; private set; }
    public Guid AttendanceId { get; private set; }
    public Guid? ItemId { get; private set; }
    public Guid UploadedByUserId { get; private set; }
    public DateTimeOffset UploadedAt { get; private set; }
    public string BucketName { get; private set; } = string.Empty;
    public string ObjectKey { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string Sha256Checksum { get; private set; } = string.Empty;
    public string IdempotencyKeyHash { get; private set; } = string.Empty;
    public string RequestFingerprint { get; private set; } = string.Empty;
    public string Category { get; private set; } = "other";
    public string State { get; private set; } = ReceivedState;
    public long Revision { get; private set; }

    public static string HashIdempotencyKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > 512)
        {
            throw new ArgumentException("Idempotency key is too long.", nameof(key));
        }

        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
    }

    public static string ComputeRequestFingerprint(Guid attendanceId, string contentType, long sizeBytes, string sha256Checksum)
    {
        if (attendanceId == Guid.Empty)
        {
            throw new ArgumentException("Attendance is required for upload idempotency.", nameof(attendanceId));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sizeBytes);
        var checksum = ValidateSha256(sha256Checksum, nameof(sha256Checksum));
        var canonical = $"{attendanceId:D}\n{contentType.Trim().ToLowerInvariant()}\n{sizeBytes}\n{checksum}";
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
    }

    public void Classify(Guid? itemId)
    {
        ItemId = itemId is null ? null : PersistenceValue.RequiredId(itemId.Value, nameof(itemId));
        Revision = checked(Revision + 1);
        State = ItemId is null ? ReceivedState : "classified";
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

    private static string ValidateSha256(string value, string parameterName)
    {
        if (value is null || value.Length != 64 || value.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new ArgumentException("Supply a SHA-256 digest in hexadecimal form.", parameterName);
        }

        return value.ToLowerInvariant();
    }
}

internal sealed class DocumentEntityConfiguration : IEntityTypeConfiguration<DocumentEntity>
{
    public void Configure(EntityTypeBuilder<DocumentEntity> builder)
    {
        builder.ToTable("documents", table =>
        {
            table.HasCheckConstraint("ck_documents_size_and_revision", "size_bytes > 0 AND revision > 0");
            table.HasCheckConstraint("ck_documents_pdf_state", "content_type = 'application/pdf' AND state IN ('received', 'classified')");
            table.HasCheckConstraint("ck_documents_hashes", "sha256_checksum ~ '^[0-9a-f]{64}$' AND idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_documents_storage_reference", "length(btrim(bucket_name)) > 0 AND length(btrim(object_key)) > 0 AND object_key !~ '(^/|(^|/)\\.\\.?(/|$))'");
        });
        builder.HasKey(item => item.Id).HasName("pk_documents");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.ItemId).HasColumnName("item_id");
        builder.Property(item => item.UploadedByUserId).HasColumnName("uploaded_by_user_id");
        builder.Property(item => item.UploadedAt).HasColumnName("uploaded_at");
        builder.Property(item => item.BucketName).HasColumnName("bucket_name").HasMaxLength(128).IsRequired();
        builder.Property(item => item.ObjectKey).HasColumnName("object_key").HasMaxLength(512).IsRequired();
        builder.Property(item => item.ContentType).HasColumnName("content_type").HasMaxLength(128).IsRequired();
        builder.Property(item => item.SizeBytes).HasColumnName("size_bytes");
        builder.Property(item => item.Sha256Checksum).HasColumnName("sha256_checksum").HasMaxLength(64).IsRequired();
        builder.Property(item => item.IdempotencyKeyHash).HasColumnName("idempotency_key_hash").HasMaxLength(64).IsRequired();
        builder.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Category).HasColumnName("category").HasMaxLength(24).HasDefaultValue("other").IsRequired();
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => new { item.UploadedByUserId, item.IdempotencyKeyHash })
            .IsUnique()
            .HasDatabaseName("ux_documents_uploader_idempotency");
        builder.HasIndex(item => new { item.BucketName, item.ObjectKey })
            .IsUnique()
            .HasDatabaseName("ux_documents_storage_object");
        builder.HasIndex(item => new { item.AttendanceId, item.UploadedAt, item.Id })
            .HasDatabaseName("ix_documents_attendance_history");
        builder.HasIndex(item => item.ItemId).HasDatabaseName("ix_documents_item_id");
        builder.HasOne<AttendanceEntity>()
            .WithMany()
            .HasForeignKey(item => item.AttendanceId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_documents_attendances_attendance_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.UploadedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_documents_admin_users_uploaded_by_user_id");
    }
}
