using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Minutes;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.PreContracts;

public static class PreContractStates
{
    public const string Pending = "pending";
    public const string Processing = "processing";
    public const string Generated = "generated";
}

public static class PreContractOperation
{
    public const string Type = "precontract.generate";
    public const string ResourceType = "minute-version";
}

/// <summary>One durable generation identity for an attendance and confirmed minute version.</summary>
public sealed class PreContract
{
    private PreContract()
    {
    }

    public PreContract(
        Guid id,
        Guid attendanceId,
        MinuteVersion confirmedMinuteVersion,
        ExternalOperation operation,
        DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(confirmedMinuteVersion);
        ArgumentNullException.ThrowIfNull(operation);
        if (confirmedMinuteVersion.State != MinuteVersionStates.Confirmed)
        {
            throw new ArgumentException("A pre-contract generation requires a confirmed minute version.", nameof(confirmedMinuteVersion));
        }

        Id = PersistenceValue.RequiredId(id, nameof(id));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        if (confirmedMinuteVersion.AttendanceId != AttendanceId)
        {
            throw new ArgumentException("The minute version must belong to the same attendance.", nameof(confirmedMinuteVersion));
        }

        MinuteVersionId = confirmedMinuteVersion.Id;
        MinuteVersionNumber = confirmedMinuteVersion.Number;
        MinuteVersionState = MinuteVersionStates.Confirmed;
        if (operation.AttendanceId != AttendanceId
            || operation.OperationType != PreContractOperation.Type
            || operation.ResourceType != PreContractOperation.ResourceType
            || operation.ResourceId != MinuteVersionId
            || operation.ResourceVersion != MinuteVersionNumber)
        {
            throw new ArgumentException("The external operation must identify this attendance and confirmed minute version.", nameof(operation));
        }

        ExternalOperationId = operation.Id;
        OperationType = operation.OperationType;
        OperationResourceType = operation.ResourceType;
        OperationResourceId = operation.ResourceId;
        OperationResourceVersion = operation.ResourceVersion;
        State = PreContractStates.Pending;
        CreatedAt = createdAt.ToUniversalTime();
        UpdatedAt = CreatedAt;
        Revision = 1;
    }

    public Guid Id { get; private set; }
    public Guid AttendanceId { get; private set; }
    public Guid MinuteVersionId { get; private set; }
    public int MinuteVersionNumber { get; private set; }
    public string MinuteVersionState { get; private set; } = MinuteVersionStates.Confirmed;
    public Guid ExternalOperationId { get; private set; }
    public string OperationType { get; private set; } = PreContractOperation.Type;
    public string OperationResourceType { get; private set; } = PreContractOperation.ResourceType;
    public Guid OperationResourceId { get; private set; }
    public long OperationResourceVersion { get; private set; }
    public string State { get; private set; } = PreContractStates.Pending;
    public string? PendingReasonCode { get; private set; }
    public Guid? SelectedTemplateId { get; private set; }
    public int? SelectedTemplateVersionNumber { get; private set; }
    public string? SelectionReason { get; private set; }
    public Guid? SelectedByAdminUserId { get; private set; }
    public DateTimeOffset? SelectedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public long Revision { get; private set; }
    public ICollection<PreContractVersion> Versions { get; } = new List<PreContractVersion>();

    public PreContractVersion AddGeneratedVersion(
        TemplateVersionEntity templateVersion,
        string generatedContentReference,
        Guid generatedByUserId,
        DateTimeOffset generatedAt,
        IEnumerable<MinuteField> usedFields,
        IEnumerable<PreContractGapInput>? gaps = null)
    {
        ArgumentNullException.ThrowIfNull(templateVersion);
        ArgumentNullException.ThrowIfNull(usedFields);
        if (State == PreContractStates.Generated)
        {
            throw new InvalidOperationException("A generated pre-contract already exists for this operation.");
        }

        var fieldSet = usedFields.ToArray();
        if (fieldSet.Any(field => field.State != MinuteFieldStates.Confirmed
            || field.MinuteVersionId != MinuteVersionId))
        {
            throw new ArgumentException("Only confirmed fields from the operation's minute version can be recorded as inputs.", nameof(usedFields));
        }

        var utcGeneratedAt = generatedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(utcGeneratedAt, UpdatedAt);
        var nextNumber = Versions.Count == 0 ? 1 : checked(Versions.Max(version => version.Number) + 1);
        var version = new PreContractVersion(
            Guid.NewGuid(),
            Id,
            AttendanceId,
            MinuteVersionId,
            nextNumber,
            templateVersion.TemplateId,
            templateVersion.Version,
            generatedContentReference,
            generatedByUserId,
            utcGeneratedAt,
            fieldSet,
            gaps ?? []);
        Versions.Add(version);
        State = PreContractStates.Generated;
        UpdatedAt = utcGeneratedAt;
        Revision = checked(Revision + 1);
        return version;
    }

    public void MarkProcessing(DateTimeOffset processingAt)
    {
        if (State == PreContractStates.Generated)
        {
            throw new InvalidOperationException("A generated pre-contract cannot return to processing.");
        }

        processingAt = processingAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(processingAt, UpdatedAt);
        State = PreContractStates.Processing;
        PendingReasonCode = null;
        UpdatedAt = processingAt;
        Revision = checked(Revision + 1);
    }

    public void ReturnToPending(DateTimeOffset pendingAt, string reasonCode)
    {
        if (State == PreContractStates.Generated)
        {
            throw new InvalidOperationException("A generated pre-contract cannot return to pending.");
        }

        pendingAt = pendingAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(pendingAt, UpdatedAt);
        State = PreContractStates.Pending;
        PendingReasonCode = PersistenceValue.TechnicalCode(reasonCode, nameof(reasonCode));
        UpdatedAt = pendingAt;
        Revision = checked(Revision + 1);
    }

    public void RecordTemplateSelection(
        TemplateVersionEntity templateVersion,
        string reason,
        Guid selectedByAdminUserId,
        DateTimeOffset selectedAt)
    {
        ArgumentNullException.ThrowIfNull(templateVersion);
        if (State == PreContractStates.Generated)
        {
            throw new InvalidOperationException("A generated pre-contract cannot change its template selection.");
        }

        if (templateVersion.State != TemplateVersionStates.Approved)
        {
            throw new ArgumentException("Only an approved template version can be selected.", nameof(templateVersion));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        reason = reason.Trim();
        if (reason.Length > 256)
        {
            throw new ArgumentException("The selection reason must not exceed 256 characters.", nameof(reason));
        }

        selectedByAdminUserId = PersistenceValue.RequiredId(selectedByAdminUserId, nameof(selectedByAdminUserId));
        selectedAt = selectedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(selectedAt, UpdatedAt);

        SelectedTemplateId = templateVersion.TemplateId;
        SelectedTemplateVersionNumber = templateVersion.Version;
        SelectionReason = reason;
        SelectedByAdminUserId = selectedByAdminUserId;
        SelectedAt = selectedAt;
        PendingReasonCode = null;
        UpdatedAt = selectedAt;
        Revision = checked(Revision + 1);
    }

    public void SetPendingReason(string reasonCode, DateTimeOffset occurredAt)
    {
        if (State == PreContractStates.Generated || State == PreContractStates.Processing)
        {
            return;
        }

        occurredAt = occurredAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(occurredAt, UpdatedAt);
        PendingReasonCode = PersistenceValue.TechnicalCode(reasonCode, nameof(reasonCode));
        UpdatedAt = occurredAt;
        Revision = checked(Revision + 1);
    }
}

/// <summary>Immutable generated artifact and the exact confirmed inputs/template version it used.</summary>
public sealed class PreContractVersion
{
    private PreContractVersion()
    {
    }

    internal PreContractVersion(
        Guid id,
        Guid preContractId,
        Guid attendanceId,
        Guid minuteVersionId,
        int number,
        Guid templateId,
        int templateVersionNumber,
        string generatedContentReference,
        Guid generatedByUserId,
        DateTimeOffset generatedAt,
        IEnumerable<MinuteField> usedFields,
        IEnumerable<PreContractGapInput> gaps)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        PreContractId = PersistenceValue.RequiredId(preContractId, nameof(preContractId));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        MinuteVersionId = PersistenceValue.RequiredId(minuteVersionId, nameof(minuteVersionId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        Number = number;
        TemplateId = PersistenceValue.RequiredId(templateId, nameof(templateId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(templateVersionNumber);
        TemplateVersionNumber = templateVersionNumber;
        GeneratedContentReference = RequiredText(generatedContentReference, nameof(generatedContentReference), 1024);
        GeneratedByUserId = PersistenceValue.RequiredId(generatedByUserId, nameof(generatedByUserId));
        GeneratedAt = generatedAt.ToUniversalTime();
        State = PreContractStates.Generated;

        foreach (var field in usedFields)
        {
            UsedFields.Add(new PreContractUsedField(Id, MinuteVersionId, field));
        }

        foreach (var gap in gaps)
        {
            Gaps.Add(new PreContractGap(Id, gap.FieldKey, gap.ReasonCode));
        }
    }

    public Guid Id { get; private set; }
    public Guid PreContractId { get; private set; }
    public Guid AttendanceId { get; private set; }
    public Guid MinuteVersionId { get; private set; }
    public int Number { get; private set; }
    public Guid TemplateId { get; private set; }
    public int TemplateVersionNumber { get; private set; }
    public string GeneratedContentReference { get; private set; } = string.Empty;
    public Guid GeneratedByUserId { get; private set; }
    public DateTimeOffset GeneratedAt { get; private set; }
    public string State { get; private set; } = PreContractStates.Generated;
    public ICollection<PreContractUsedField> UsedFields { get; } = new List<PreContractUsedField>();
    public ICollection<PreContractGap> Gaps { get; } = new List<PreContractGap>();

    private static string RequiredText(string value, string parameterName, int maxLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Value must not exceed {maxLength} characters.", parameterName);
        }

        return normalized;
    }
}

public sealed record PreContractGapInput(string FieldKey, string ReasonCode);

/// <summary>Reference from a generated version to one confirmed source field.</summary>
public sealed class PreContractUsedField
{
    private PreContractUsedField()
    {
    }

    internal PreContractUsedField(Guid preContractVersionId, Guid minuteVersionId, MinuteField field)
    {
        Id = Guid.NewGuid();
        PreContractVersionId = PersistenceValue.RequiredId(preContractVersionId, nameof(preContractVersionId));
        MinuteVersionId = PersistenceValue.RequiredId(minuteVersionId, nameof(minuteVersionId));
        MinuteFieldId = PersistenceValue.RequiredId(field.Id, nameof(field));
        FieldName = field.Name;
        FieldState = MinuteFieldStates.Confirmed;
    }

    public Guid Id { get; private set; }
    public Guid PreContractVersionId { get; private set; }
    public Guid MinuteVersionId { get; private set; }
    public Guid MinuteFieldId { get; private set; }
    public string FieldName { get; private set; } = string.Empty;
    public string FieldState { get; private set; } = MinuteFieldStates.Confirmed;
}

public sealed class PreContractGap
{
    private PreContractGap()
    {
    }

    internal PreContractGap(Guid preContractVersionId, string fieldKey, string reasonCode)
    {
        Id = Guid.NewGuid();
        PreContractVersionId = PersistenceValue.RequiredId(preContractVersionId, nameof(preContractVersionId));
        FieldKey = PersistenceValue.TechnicalCode(fieldKey, nameof(fieldKey));
        ReasonCode = PersistenceValue.TechnicalCode(reasonCode, nameof(reasonCode));
    }

    public Guid Id { get; private set; }
    public Guid PreContractVersionId { get; private set; }
    public string FieldKey { get; private set; } = string.Empty;
    public string ReasonCode { get; private set; } = string.Empty;
}

internal sealed class PreContractConfiguration : IEntityTypeConfiguration<PreContract>
{
    public void Configure(EntityTypeBuilder<PreContract> builder)
    {
        builder.ToTable("pre_contracts", table =>
        {
            table.HasCheckConstraint("ck_pre_contracts_minute_version",
                "minute_version_number > 0 AND minute_version_state = 'confirmed'");
            table.HasCheckConstraint("ck_pre_contracts_operation_scope",
                "operation_type = 'precontract.generate' AND operation_resource_type = 'minute-version' " +
                "AND operation_resource_id = minute_version_id AND operation_resource_version = minute_version_number");
            table.HasCheckConstraint("ck_pre_contracts_state_revision",
                "state IN ('pending', 'processing', 'generated') AND revision > 0 AND updated_at >= created_at");
            table.HasCheckConstraint("ck_pre_contracts_template_selection",
                "(selected_template_id IS NULL AND selected_template_version_number IS NULL AND selection_reason IS NULL " +
                "AND selected_by_admin_user_id IS NULL AND selected_at IS NULL) OR " +
                "(selected_template_id IS NOT NULL AND selected_template_version_number IS NOT NULL " +
                "AND selected_template_version_number > 0 AND selection_reason IS NOT NULL AND length(btrim(selection_reason)) > 0 " +
                "AND selected_by_admin_user_id IS NOT NULL AND selected_at IS NOT NULL)");
            table.HasCheckConstraint("ck_pre_contracts_pending_reason_code",
                "pending_reason_code IS NULL OR pending_reason_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
        });
        builder.HasKey(item => item.Id).HasName("pk_pre_contracts");
        builder.HasAlternateKey(item => new { item.Id, item.AttendanceId, item.MinuteVersionId })
            .HasName("ak_pre_contracts_id_attendance_minute_version");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.MinuteVersionId).HasColumnName("minute_version_id");
        builder.Property(item => item.MinuteVersionNumber).HasColumnName("minute_version_number");
        builder.Property(item => item.MinuteVersionState).HasColumnName("minute_version_state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.ExternalOperationId).HasColumnName("external_operation_id");
        builder.Property(item => item.OperationType).HasColumnName("operation_type").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.OperationResourceType).HasColumnName("operation_resource_type").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.OperationResourceId).HasColumnName("operation_resource_id");
        builder.Property(item => item.OperationResourceVersion).HasColumnName("operation_resource_version");
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.PendingReasonCode).HasColumnName("pending_reason_code").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.SelectedTemplateId).HasColumnName("selected_template_id");
        builder.Property(item => item.SelectedTemplateVersionNumber).HasColumnName("selected_template_version_number");
        builder.Property(item => item.SelectionReason).HasColumnName("selection_reason").HasMaxLength(256);
        builder.Property(item => item.SelectedByAdminUserId).HasColumnName("selected_by_admin_user_id");
        builder.Property(item => item.SelectedAt).HasColumnName("selected_at");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => new { item.AttendanceId, item.MinuteVersionId })
            .IsUnique()
            .HasDatabaseName("ux_pre_contracts_attendance_minute_version");
        builder.HasIndex(item => new { item.AttendanceId, item.MinuteVersionNumber })
            .IsUnique()
            .HasDatabaseName("ux_pre_contracts_attendance_version_number");
        builder.HasIndex(item => item.ExternalOperationId).IsUnique().HasDatabaseName("ux_pre_contracts_external_operation_id");
        builder.HasIndex(item => new { item.State, item.UpdatedAt }).HasDatabaseName("ix_pre_contracts_state_updated_at");
        builder.HasOne<AttendanceEntity>()
            .WithMany()
            .HasForeignKey(item => item.AttendanceId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contracts_attendances_attendance_id");
        builder.HasOne<MinuteVersion>()
            .WithMany()
            .HasForeignKey(item => new { item.MinuteVersionId, item.AttendanceId, item.MinuteVersionNumber, item.MinuteVersionState })
            .HasPrincipalKey(item => new { item.Id, item.AttendanceId, item.Number, item.State })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contracts_minute_versions_confirmed_scope");
        builder.HasOne<ExternalOperation>()
            .WithMany()
            .HasForeignKey(item => new
            {
                item.ExternalOperationId,
                item.AttendanceId,
                item.OperationType,
                item.OperationResourceType,
                item.OperationResourceId,
                item.OperationResourceVersion
            })
            .HasPrincipalKey(item => new
            {
                item.Id,
                item.AttendanceId,
                item.OperationType,
                item.ResourceType,
                item.ResourceId,
                item.ResourceVersion
            })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contracts_external_operations_business_scope");
        builder.HasOne<TemplateVersionEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.SelectedTemplateId, item.SelectedTemplateVersionNumber })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contracts_selected_template_version");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.SelectedByAdminUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contracts_admin_users_selected_by_admin_user_id");
        builder.HasMany(item => item.Versions)
            .WithOne()
            .HasForeignKey(item => new { item.PreContractId, item.AttendanceId, item.MinuteVersionId })
            .HasPrincipalKey(item => new { item.Id, item.AttendanceId, item.MinuteVersionId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contract_versions_pre_contracts_scope");
    }
}

internal sealed class PreContractVersionConfiguration : IEntityTypeConfiguration<PreContractVersion>
{
    public void Configure(EntityTypeBuilder<PreContractVersion> builder)
    {
        builder.ToTable("pre_contract_versions", table =>
        {
            table.HasCheckConstraint("ck_pre_contract_versions_state", "number > 0 AND state = 'generated'");
            table.HasCheckConstraint("ck_pre_contract_versions_artifact", "length(btrim(generated_content_reference)) > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_pre_contract_versions");
        builder.HasAlternateKey(item => new { item.Id, item.MinuteVersionId }).HasName("ak_pre_contract_versions_id_minute_version");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.PreContractId).HasColumnName("pre_contract_id");
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.MinuteVersionId).HasColumnName("minute_version_id");
        builder.Property(item => item.Number).HasColumnName("number");
        builder.Property(item => item.TemplateId).HasColumnName("template_id");
        builder.Property(item => item.TemplateVersionNumber).HasColumnName("template_version_number");
        builder.Property(item => item.GeneratedContentReference).HasColumnName("generated_content_reference").HasMaxLength(1024).IsRequired();
        builder.Property(item => item.GeneratedByUserId).HasColumnName("generated_by_user_id");
        builder.Property(item => item.GeneratedAt).HasColumnName("generated_at");
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        builder.HasIndex(item => new { item.PreContractId, item.Number }).IsUnique().HasDatabaseName("ux_pre_contract_versions_number");
        builder.HasIndex(item => new { item.AttendanceId, item.MinuteVersionId, item.GeneratedAt }).HasDatabaseName("ix_pre_contract_versions_provenance");
        builder.HasOne<TemplateVersionEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.TemplateId, item.TemplateVersionNumber })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contract_versions_template_versions_template_version");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.GeneratedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contract_versions_admin_users_generated_by_user_id");
        builder.HasMany(item => item.UsedFields)
            .WithOne()
            .HasForeignKey(item => new { item.PreContractVersionId, item.MinuteVersionId })
            .HasPrincipalKey(item => new { item.Id, item.MinuteVersionId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contract_used_fields_versions_minute_scope");
        builder.HasMany(item => item.Gaps)
            .WithOne()
            .HasForeignKey(item => item.PreContractVersionId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contract_gaps_versions_pre_contract_version_id");
    }
}

internal sealed class PreContractUsedFieldConfiguration : IEntityTypeConfiguration<PreContractUsedField>
{
    public void Configure(EntityTypeBuilder<PreContractUsedField> builder)
    {
        builder.ToTable("pre_contract_used_fields", table =>
        {
            table.HasCheckConstraint("ck_pre_contract_used_fields_confirmed", "field_state = 'confirmed' AND length(btrim(field_name)) > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_pre_contract_used_fields");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.PreContractVersionId).HasColumnName("pre_contract_version_id");
        builder.Property(item => item.MinuteVersionId).HasColumnName("minute_version_id");
        builder.Property(item => item.MinuteFieldId).HasColumnName("minute_field_id");
        builder.Property(item => item.FieldName).HasColumnName("field_name").HasMaxLength(128).IsRequired();
        builder.Property(item => item.FieldState).HasColumnName("field_state").HasMaxLength(24).IsRequired();
        builder.HasIndex(item => new { item.PreContractVersionId, item.MinuteFieldId })
            .IsUnique()
            .HasDatabaseName("ux_pre_contract_used_fields_version_source");
        builder.HasOne<MinuteField>()
            .WithMany()
            .HasForeignKey(item => new { item.MinuteFieldId, item.MinuteVersionId, item.FieldState })
            .HasPrincipalKey(item => new { item.Id, item.MinuteVersionId, item.State })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_pre_contract_used_fields_minute_fields_source_version");
    }
}

internal sealed class PreContractGapConfiguration : IEntityTypeConfiguration<PreContractGap>
{
    public void Configure(EntityTypeBuilder<PreContractGap> builder)
    {
        builder.ToTable("pre_contract_gaps", table =>
            table.HasCheckConstraint("ck_pre_contract_gaps_codes",
                "field_key ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND reason_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'"));
        builder.HasKey(item => item.Id).HasName("pk_pre_contract_gaps");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.PreContractVersionId).HasColumnName("pre_contract_version_id");
        builder.Property(item => item.FieldKey).HasColumnName("field_key").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.ReasonCode).HasColumnName("reason_code").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.HasIndex(item => new { item.PreContractVersionId, item.FieldKey }).IsUnique().HasDatabaseName("ux_pre_contract_gaps_version_field");
    }
}

\n