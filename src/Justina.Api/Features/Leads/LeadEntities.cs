using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Leads;

public static class AttendanceStates
{
    public const string New = "new";
    public const string AwaitingAssignment = "awaiting_assignment";
    public const string Assigned = "assigned";
}

public static class LeadSources
{
    public const string Unspecified = "unspecified";
    public const string Referral = "referral";
    public const string WhatsApp = "whatsapp";
    public const string Website = "website";
    public const string SocialMedia = "social_media";
    public const string Event = "event";
    public const string Other = "other";

    public static bool IsValid(string? value) => value is Unspecified or Referral or WhatsApp or Website or SocialMedia or Event or Other;
}

public static class LeadPartyKinds
{
    public const string Unknown = "unknown";
    public const string Individual = "individual";
    public const string Company = "company";

    public static bool IsValid(string? value) => value is Unknown or Individual or Company;
}

public static class LeadTemperatures
{
    public const string Unclassified = "unclassified";
    public const string Cold = "cold";
    public const string Warm = "warm";
    public const string Hot = "hot";

    public static bool IsValid(string? value) => value is Unclassified or Cold or Warm or Hot;
}

public static class LeadNextActions
{
    public const string None = "none";
    public const string Contact = "contact";
    public const string ScheduleMeeting = "schedule_meeting";
    public const string RequestDocuments = "request_documents";
    public const string FollowUp = "follow_up";

    public static bool IsValid(string? value) => value is None or Contact or ScheduleMeeting or RequestDocuments or FollowUp;
}

/// <summary>Client contact data submitted as a lead. The email is contact information, never an identity.</summary>
public sealed class LeadEntity
{
    private LeadEntity()
    {
    }

    public LeadEntity(
        Guid id,
        Guid partnerId,
        Guid createdByUserId,
        string name,
        string contact,
        string email,
        string reason,
        string origin,
        DateTimeOffset createdAt,
        string source = LeadSources.Unspecified,
        string partyKind = LeadPartyKinds.Unknown)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        PartnerId = PersistenceValue.RequiredId(partnerId, nameof(partnerId));
        CreatedByUserId = PersistenceValue.RequiredId(createdByUserId, nameof(createdByUserId));
        Name = RequiredText(name, nameof(name), 256);
        Contact = RequiredText(contact, nameof(contact), 256);
        Email = RequiredText(email, nameof(email), 320);
        Reason = RequiredText(reason, nameof(reason), 4000);
        Origin = ValidateOrigin(origin);
        Source = ValidateSource(source);
        PartyKind = ValidatePartyKind(partyKind);
        CreatedAt = createdAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid PartnerId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Contact { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public string Origin { get; private set; } = string.Empty;
    public string Source { get; private set; } = LeadSources.Unspecified;
    public string PartyKind { get; private set; } = LeadPartyKinds.Unknown;
    public DateTimeOffset CreatedAt { get; private set; }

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

    private static string ValidateOrigin(string value)
    {
        if (value is not "internal" and not "partner")
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Lead origin must be internal or partner.");
        }

        return value;
    }

    private static string ValidateSource(string value)
    {
        if (!LeadSources.IsValid(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Lead source is not supported.");
        }

        return value;
    }

    private static string ValidatePartyKind(string value)
    {
        if (!LeadPartyKinds.IsValid(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Lead party kind is not supported.");
        }

        return value;
    }
}

/// <summary>Partner-owned commercial request and its current workflow state.</summary>
public sealed class AttendanceEntity
{
    private AttendanceEntity()
    {
    }

    public AttendanceEntity(
        Guid id,
        Guid leadId,
        Guid partnerId,
        Guid createdByUserId,
        Guid? assignedToUserId,
        DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        LeadId = PersistenceValue.RequiredId(leadId, nameof(leadId));
        PartnerId = PersistenceValue.RequiredId(partnerId, nameof(partnerId));
        CreatedByUserId = PersistenceValue.RequiredId(createdByUserId, nameof(createdByUserId));
        AssignedToUserId = assignedToUserId is null
            ? null
            : PersistenceValue.RequiredId(assignedToUserId.Value, nameof(assignedToUserId));
        Stage = AttendanceStates.New;
        Status = AssignedToUserId is null ? AttendanceStates.AwaitingAssignment : AttendanceStates.Assigned;
        Temperature = LeadTemperatures.Unclassified;
        NextAction = LeadNextActions.None;
        PendingCount = 0;
        CreatedAt = createdAt.ToUniversalTime();
        UpdatedAt = CreatedAt;
        Revision = 1;
    }

    public Guid Id { get; private set; }
    public Guid LeadId { get; private set; }
    public Guid PartnerId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public Guid? AssignedToUserId { get; private set; }
    public string Stage { get; private set; } = AttendanceStates.New;
    public string Status { get; private set; } = AttendanceStates.AwaitingAssignment;
    public string Temperature { get; private set; } = LeadTemperatures.Unclassified;
    public string NextAction { get; private set; } = LeadNextActions.None;
    public DateTimeOffset? NextActionAt { get; private set; }
    public int PendingCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public long Revision { get; private set; }

    /// <summary>Assigns or reassigns the commercial owner and advances the optimistic concurrency revision.</summary>
    public void Assign(Guid commercialUserId, DateTimeOffset changedAt)
    {
        AssignedToUserId = PersistenceValue.RequiredId(commercialUserId, nameof(commercialUserId));
        Status = AttendanceStates.Assigned;
        Touch(changedAt);
    }

    public void UpdateCommercialFollowUp(
        string temperature,
        string nextAction,
        DateTimeOffset? nextActionAt,
        DateTimeOffset changedAt)
    {
        if (!LeadTemperatures.IsValid(temperature))
        {
            throw new ArgumentOutOfRangeException(nameof(temperature), "Lead temperature is not supported.");
        }

        if (!LeadNextActions.IsValid(nextAction))
        {
            throw new ArgumentOutOfRangeException(nameof(nextAction), "Lead next action is not supported.");
        }

        if ((nextAction == LeadNextActions.None) != (nextActionAt is null))
        {
            throw new ArgumentException("A next-action date is required only when an action is selected.", nameof(nextActionAt));
        }

        Temperature = temperature;
        NextAction = nextAction;
        NextActionAt = nextActionAt?.ToUniversalTime();
        Touch(changedAt);
    }

    private void Touch(DateTimeOffset changedAt)
    {
        var utcChangedAt = changedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(utcChangedAt, UpdatedAt);
        UpdatedAt = utcChangedAt;
        Revision = checked(Revision + 1);
    }
}

/// <summary>Singleton policy for new lead assignments; changing it never rewrites existing attendances.</summary>
public sealed class AssignmentPolicyEntity
{
    public const string GlobalId = "global";
    public const string ManualMode = "manual";
    public const string RotationMode = "rotation";

    private AssignmentPolicyEntity()
    {
    }

    public AssignmentPolicyEntity(DateTimeOffset createdAt)
    {
        Id = GlobalId;
        Mode = ManualMode;
        UpdatedAt = createdAt.ToUniversalTime();
        Revision = 1;
    }

    public string Id { get; private set; } = GlobalId;
    public string Mode { get; private set; } = ManualMode;
    public Guid? CursorUserId { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public long Revision { get; private set; }

    public void Configure(string mode, Guid actorUserId, DateTimeOffset changedAt)
    {
        Mode = ValidateMode(mode);
        UpdatedByUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        Touch(changedAt);
    }

    public void AdvanceCursor(Guid commercialUserId, Guid actorUserId, DateTimeOffset changedAt)
    {
        if (Mode != RotationMode)
        {
            throw new InvalidOperationException("The assignment cursor is only used by rotation mode.");
        }

        CursorUserId = PersistenceValue.RequiredId(commercialUserId, nameof(commercialUserId));
        UpdatedByUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        Touch(changedAt);
    }

    public static string ValidateMode(string mode) => mode switch
    {
        ManualMode => ManualMode,
        RotationMode => RotationMode,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), "Assignment mode must be manual or rotation.")
    };

    private void Touch(DateTimeOffset changedAt)
    {
        var utcChangedAt = changedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(utcChangedAt, UpdatedAt);
        UpdatedAt = utcChangedAt;
        Revision = checked(Revision + 1);
    }
}

/// <summary>Append-only assignment history. Actor and aggregate IDs are references, not cascading FKs.</summary>
public sealed class AssignmentEventEntity
{
    private AssignmentEventEntity()
    {
    }

    public AssignmentEventEntity(
        Guid attendanceId,
        string mode,
        Guid? previousUserId,
        Guid? assignedUserId,
        Guid actorUserId,
        long attendanceRevision,
        DateTimeOffset occurredAt)
    {
        Id = Guid.NewGuid();
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        Mode = AssignmentPolicyEntity.ValidateMode(mode);
        PreviousUserId = previousUserId is null
            ? null
            : PersistenceValue.RequiredId(previousUserId.Value, nameof(previousUserId));
        AssignedUserId = assignedUserId is null
            ? null
            : PersistenceValue.RequiredId(assignedUserId.Value, nameof(assignedUserId));
        ActorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attendanceRevision);
        AttendanceRevision = attendanceRevision;
        OccurredAt = occurredAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid AttendanceId { get; private set; }
    public string Mode { get; private set; } = string.Empty;
    public Guid? PreviousUserId { get; private set; }
    public Guid? AssignedUserId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public long AttendanceRevision { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
}

public static class AssignmentRules
{
    /// <summary>
    /// Selects the next user in the caller-provided stable eligibility order.
    /// The caller should order active commercial IDs deterministically (for example by ID).
    /// </summary>
    public static Guid? SelectNext(string mode, IReadOnlyCollection<Guid> eligibleUserIds, Guid? cursor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        ArgumentNullException.ThrowIfNull(eligibleUserIds);

        if (string.Equals(mode, AssignmentPolicyEntity.ManualMode, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!string.Equals(mode, AssignmentPolicyEntity.RotationMode, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Assignment mode must be manual or rotation.");
        }

        var eligible = eligibleUserIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (eligible.Length == 0)
        {
            return null;
        }

        var cursorIndex = cursor is null ? -1 : Array.IndexOf(eligible, cursor.Value);
        return eligible[(cursorIndex + 1) % eligible.Length];
    }
}

internal sealed class LeadEntityConfiguration : IEntityTypeConfiguration<LeadEntity>
{
    public void Configure(EntityTypeBuilder<LeadEntity> builder)
    {
        builder.ToTable("leads", table =>
        {
            table.HasCheckConstraint("ck_leads_origin", "origin IN ('internal', 'partner')");
            table.HasCheckConstraint("ck_leads_party_kind", "party_kind IN ('unknown', 'individual', 'company')");
            table.HasCheckConstraint("ck_leads_contact_text", "length(btrim(name)) > 0 AND length(btrim(contact)) > 0 AND length(btrim(email)) > 0 AND length(btrim(reason)) > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_leads");
        builder.HasAlternateKey(item => new { item.Id, item.PartnerId, item.CreatedByUserId })
            .HasName("ak_leads_id_partner_created_by");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.PartnerId).HasColumnName("partner_id").IsRequired();
        builder.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        builder.Property(item => item.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        builder.Property(item => item.Contact).HasColumnName("contact").HasMaxLength(256).IsRequired();
        builder.Property(item => item.Email).HasColumnName("email").HasMaxLength(320).IsRequired();
        builder.Property(item => item.Reason).HasColumnName("reason").HasMaxLength(4000).IsRequired();
        builder.Property(item => item.Origin).HasColumnName("origin").HasMaxLength(24).IsRequired();
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(32).HasDefaultValue(LeadSources.Unspecified).IsRequired();
        builder.Property(item => item.PartyKind).HasColumnName("party_kind").HasMaxLength(24).HasDefaultValue(LeadPartyKinds.Unknown).IsRequired();
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(item => new { item.PartnerId, item.CreatedAt, item.Id })
            .HasDatabaseName("ix_leads_partner_created_at");
        builder.HasIndex(item => item.CreatedByUserId).HasDatabaseName("ix_leads_created_by_user_id");
        builder.HasOne<PartnerEntity>()
            .WithMany()
            .HasForeignKey(item => item.PartnerId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_leads_partners_partner_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_leads_admin_users_created_by_user_id");
    }
}

internal sealed class AttendanceEntityConfiguration : IEntityTypeConfiguration<AttendanceEntity>
{
    public void Configure(EntityTypeBuilder<AttendanceEntity> builder)
    {
        builder.ToTable("attendances", table =>
        {
            table.HasCheckConstraint("ck_attendances_revision_and_pending", "revision > 0 AND pending_count >= 0");
            table.HasCheckConstraint("ck_attendances_codes", "stage ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND status ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
            table.HasCheckConstraint("ck_attendances_temperature", "temperature IN ('unclassified', 'cold', 'warm', 'hot')");
            table.HasCheckConstraint("ck_attendances_next_action", "next_action IN ('none', 'contact', 'schedule_meeting', 'request_documents', 'follow_up') AND ((next_action = 'none' AND next_action_at IS NULL) OR (next_action <> 'none' AND next_action_at IS NOT NULL))");
            table.HasCheckConstraint("ck_attendances_partner_creator", "partner_id <> created_by_user_id");
        });
        builder.HasKey(item => item.Id).HasName("pk_attendances");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.LeadId).HasColumnName("lead_id").IsRequired();
        builder.Property(item => item.PartnerId).HasColumnName("partner_id").IsRequired();
        builder.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        builder.Property(item => item.AssignedToUserId).HasColumnName("assigned_to_user_id");
        builder.Property(item => item.Stage).HasColumnName("stage").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Status).HasColumnName("status").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Temperature).HasColumnName("temperature").HasMaxLength(24).HasDefaultValue(LeadTemperatures.Unclassified).IsRequired();
        builder.Property(item => item.NextAction).HasColumnName("next_action").HasMaxLength(32).HasDefaultValue(LeadNextActions.None).IsRequired();
        builder.Property(item => item.NextActionAt).HasColumnName("next_action_at");
        builder.Property(item => item.PendingCount).HasColumnName("pending_count");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => item.LeadId).IsUnique().HasDatabaseName("ux_attendances_lead_id");
        builder.HasIndex(item => new { item.PartnerId, item.Status, item.UpdatedAt, item.Id })
            .HasDatabaseName("ix_attendances_partner_queue");
        builder.HasIndex(item => new { item.AssignedToUserId, item.Status, item.UpdatedAt })
            .HasDatabaseName("ix_attendances_assignment_queue");
        builder.HasOne<LeadEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.LeadId, item.PartnerId, item.CreatedByUserId })
            .HasPrincipalKey(item => new { item.Id, item.PartnerId, item.CreatedByUserId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_attendances_leads_lead_partner_creator");
        builder.HasOne<PartnerEntity>()
            .WithMany()
            .HasForeignKey(item => item.PartnerId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_attendances_partners_partner_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_attendances_admin_users_created_by_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.AssignedToUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_attendances_admin_users_assigned_to_user_id");
    }
}

internal sealed class AssignmentPolicyEntityConfiguration : IEntityTypeConfiguration<AssignmentPolicyEntity>
{
    public void Configure(EntityTypeBuilder<AssignmentPolicyEntity> builder)
    {
        builder.ToTable("assignment_policies", table =>
        {
            table.HasCheckConstraint("ck_assignment_policies_singleton", "id = 'global'");
            table.HasCheckConstraint("ck_assignment_policies_mode_and_revision", "mode IN ('manual', 'rotation') AND revision > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_assignment_policies");
        builder.Property(item => item.Id).HasColumnName("id").HasMaxLength(16).ValueGeneratedNever();
        builder.Property(item => item.Mode).HasColumnName("mode").HasMaxLength(24).IsRequired();
        builder.Property(item => item.CursorUserId).HasColumnName("cursor_user_id");
        builder.Property(item => item.UpdatedByUserId).HasColumnName("updated_by_user_id");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => item.CursorUserId).HasDatabaseName("ix_assignment_policies_cursor_user_id");
        builder.HasIndex(item => item.UpdatedByUserId).HasDatabaseName("ix_assignment_policies_updated_by_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.CursorUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assignment_policies_admin_users_cursor_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assignment_policies_admin_users_updated_by_user_id");
    }
}

internal sealed class AssignmentEventEntityConfiguration : IEntityTypeConfiguration<AssignmentEventEntity>
{
    public void Configure(EntityTypeBuilder<AssignmentEventEntity> builder)
    {
        builder.ToTable("assignment_events", table =>
        {
            table.HasCheckConstraint("ck_assignment_events_mode_and_revision", "mode IN ('manual', 'rotation') AND attendance_revision > 0");
            table.HasCheckConstraint("ck_assignment_events_has_owner", "assigned_user_id IS NOT NULL OR previous_user_id IS NULL");
        });
        builder.HasKey(item => item.Id).HasName("pk_assignment_events");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.Mode).HasColumnName("mode").HasMaxLength(24).IsRequired();
        builder.Property(item => item.PreviousUserId).HasColumnName("previous_user_id");
        builder.Property(item => item.AssignedUserId).HasColumnName("assigned_user_id");
        builder.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(item => item.AttendanceRevision).HasColumnName("attendance_revision");
        builder.Property(item => item.OccurredAt).HasColumnName("occurred_at");
        builder.HasIndex(item => new { item.AttendanceId, item.OccurredAt, item.Id })
            .HasDatabaseName("ix_assignment_events_attendance_history");
        builder.HasIndex(item => item.ActorUserId).HasDatabaseName("ix_assignment_events_actor_user_id");
        builder.HasIndex(item => item.PreviousUserId).HasDatabaseName("ix_assignment_events_previous_user_id");
        builder.HasIndex(item => item.AssignedUserId).HasDatabaseName("ix_assignment_events_assigned_user_id");
        builder.HasOne<AttendanceEntity>()
            .WithMany()
            .HasForeignKey(item => item.AttendanceId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assignment_events_attendances_attendance_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assignment_events_admin_users_actor_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.PreviousUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assignment_events_admin_users_previous_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.AssignedUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assignment_events_admin_users_assigned_user_id");
    }
}
