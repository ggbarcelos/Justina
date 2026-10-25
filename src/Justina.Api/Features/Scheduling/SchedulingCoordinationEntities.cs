using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Scheduling;

public static class SchedulingOperationTypes
{
    public const string CreateMeeting = "create";
    public const string RescheduleMeeting = "reschedule";
}

public static class SchedulingOperationActions
{
    public const string CreateMeeting = "meeting.create";
    public const string RescheduleMeeting = "meeting.reschedule";
}

public static class SchedulingOperationStates
{
    public const string Pending = "pending";
    public const string Processing = "processing";
    public const string Reconciling = "reconciling";
    public const string Succeeded = "succeeded";
    public const string Conflict = "conflict";
    public const string Failed = "failed";

    public static bool IsActive(string state) => state is Pending or Processing or Reconciling;
}

public static class MeetingReservationKinds
{
    public const string Current = "current";
    public const string Proposed = "proposed";
}

public static class MeetingReservationStates
{
    public const string Active = "active";
    public const string Released = "released";
}

/// <summary>Canonical lock row for an organizer calendar, shared across partners in a tenant.</summary>
public sealed class OrganizerSchedule
{
    private OrganizerSchedule()
    {
    }

    public OrganizerSchedule(Guid id, string tenantId, string organizerMailbox, DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        TenantId = RequiredText(tenantId, nameof(tenantId), 128);
        OrganizerMailbox = RequiredText(organizerMailbox, nameof(organizerMailbox), 320).ToLowerInvariant();
        CreatedAt = createdAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string TenantId { get; private set; } = string.Empty;
    public string OrganizerMailbox { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public ICollection<MeetingReservationEntity> Reservations { get; } = new List<MeetingReservationEntity>();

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

/// <summary>Durable interval claim; worker lease expiry never changes this reservation.</summary>
public sealed class MeetingReservationEntity
{
    private MeetingReservationEntity()
    {
    }

    public MeetingReservationEntity(
        Guid id,
        Guid organizerScheduleId,
        Guid meetingId,
        Guid schedulingOperationId,
        string organizerTenantId,
        string organizerMailbox,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string kind,
        long scheduleRevision,
        DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        OrganizerScheduleId = PersistenceValue.RequiredId(organizerScheduleId, nameof(organizerScheduleId));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        SchedulingOperationId = PersistenceValue.RequiredId(schedulingOperationId, nameof(schedulingOperationId));
        OrganizerTenantId = RequiredText(organizerTenantId, nameof(organizerTenantId), 128);
        OrganizerMailbox = RequiredText(organizerMailbox, nameof(organizerMailbox), 320).ToLowerInvariant();
        (StartAt, EndAt) = ValidateInterval(startAt, endAt);
        if (kind is not MeetingReservationKinds.Current and not MeetingReservationKinds.Proposed)
        {
            throw new ArgumentException("Reservation kind must be current or proposed.", nameof(kind));
        }

        Kind = kind;
        State = MeetingReservationStates.Active;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scheduleRevision);
        ScheduleRevision = scheduleRevision;
        CreatedAt = createdAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid OrganizerScheduleId { get; private set; }
    public Guid MeetingId { get; private set; }
    public Guid SchedulingOperationId { get; private set; }
    public string OrganizerTenantId { get; private set; } = string.Empty;
    public string OrganizerMailbox { get; private set; } = string.Empty;
    public DateTimeOffset StartAt { get; private set; }
    public DateTimeOffset EndAt { get; private set; }
    public string Kind { get; private set; } = MeetingReservationKinds.Proposed;
    public string State { get; private set; } = MeetingReservationStates.Active;
    public long ScheduleRevision { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ReleasedAt { get; private set; }

    public void Release(DateTimeOffset releasedAt)
    {
        if (State == MeetingReservationStates.Released)
        {
            return;
        }

        State = MeetingReservationStates.Released;
        ReleasedAt = releasedAt.ToUniversalTime();
    }

    private static (DateTimeOffset Start, DateTimeOffset End) ValidateInterval(DateTimeOffset startAt, DateTimeOffset endAt)
    {
        var start = startAt.ToUniversalTime();
        var end = endAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(start, end, nameof(startAt));
        return (start, end);
    }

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

/// <summary>Idempotent, durable work accepted for a meeting mutation.</summary>
public sealed class SchedulingOperationEntity
{
    private SchedulingOperationEntity()
    {
    }

    public SchedulingOperationEntity(
        Guid id,
        Guid attendanceId,
        Guid meetingId,
        Guid actorUserId,
        string type,
        string action,
        string payloadHash,
        string idempotencyKey,
        string graphTransactionId,
        string graphMarker,
        DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        ActorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        Type = ValidateOneOf(type, nameof(type), SchedulingOperationTypes.CreateMeeting, SchedulingOperationTypes.RescheduleMeeting);
        Action = ValidateOneOf(action, nameof(action), SchedulingOperationActions.CreateMeeting, SchedulingOperationActions.RescheduleMeeting);
        if (!HasMatchingAction(Type, Action))
        {
            throw new ArgumentException("Scheduling operation type and action must describe the same meeting mutation.", nameof(action));
        }
        PayloadHash = ValidateSha256(payloadHash, nameof(payloadHash));
        IdempotencyKey = RequiredText(idempotencyKey, nameof(idempotencyKey), 256);
        GraphTransactionId = RequiredText(graphTransactionId, nameof(graphTransactionId), 64);
        GraphMarker = RequiredText(graphMarker, nameof(graphMarker), 128);
        State = SchedulingOperationStates.Pending;
        CreatedAt = createdAt.ToUniversalTime();
        UpdatedAt = CreatedAt;
        Generation = 1;
    }

    public Guid Id { get; private set; }
    public Guid AttendanceId { get; private set; }
    public Guid MeetingId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string Type { get; private set; } = SchedulingOperationTypes.CreateMeeting;
    public string Action { get; private set; } = SchedulingOperationActions.CreateMeeting;
    public string PayloadHash { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string GraphTransactionId { get; private set; } = string.Empty;
    public string GraphMarker { get; private set; } = string.Empty;
    public string State { get; private set; } = SchedulingOperationStates.Pending;
    public string? LeaseOwner { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public long Generation { get; private set; }
    public int AttemptCount { get; private set; }
    /// <summary>Bounded public reason code; raw exception text and Graph payloads are never stored here.</summary>
    public string? ReasonCode { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private static bool HasMatchingAction(string type, string action) =>
        (type == SchedulingOperationTypes.CreateMeeting && action == SchedulingOperationActions.CreateMeeting)
        || (type == SchedulingOperationTypes.RescheduleMeeting && action == SchedulingOperationActions.RescheduleMeeting);

    private static string ValidateSha256(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length != 64 || value.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new ArgumentException("Payload hash must be a 64-character SHA-256 hex digest.", parameterName);
        }

        return value.ToLowerInvariant();
    }

    private static string ValidateOneOf(string value, string parameterName, string first, string second)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var normalized = value.Trim();
        if (normalized != first && normalized != second)
        {
            throw new ArgumentException("Value is not a supported scheduling operation code.", parameterName);
        }

        return normalized;
    }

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

internal sealed class OrganizerScheduleConfiguration : IEntityTypeConfiguration<OrganizerSchedule>
{
    public void Configure(EntityTypeBuilder<OrganizerSchedule> builder)
    {
        // Match String.Trim's whitespace set for both parts of the canonical organizer identity.
        builder.ToTable("organizer_schedules", table => table.HasCheckConstraint(
            "ck_organizer_schedules_identity",
            "tenant_id = btrim(tenant_id, U&'\\0009\\000A\\000B\\000C\\000D\\0020\\0085\\00A0\\1680\\2000\\2001\\2002\\2003\\2004\\2005\\2006\\2007\\2008\\2009\\200A\\2028\\2029\\202F\\205F\\3000') AND length(tenant_id) > 0 AND organizer_mailbox = lower(btrim(organizer_mailbox, U&'\\0009\\000A\\000B\\000C\\000D\\0020\\0085\\00A0\\1680\\2000\\2001\\2002\\2003\\2004\\2005\\2006\\2007\\2008\\2009\\200A\\2028\\2029\\202F\\205F\\3000')) AND length(organizer_mailbox) > 0"));
        builder.HasKey(item => item.Id).HasName("pk_organizer_schedules");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.TenantId).HasColumnName("tenant_id").HasMaxLength(128).IsRequired();
        builder.Property(item => item.OrganizerMailbox).HasColumnName("organizer_mailbox").HasMaxLength(320).IsRequired();
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(item => new { item.TenantId, item.OrganizerMailbox }).IsUnique().HasDatabaseName("ux_organizer_schedules_tenant_mailbox");
        builder.HasAlternateKey(item => new { item.Id, item.TenantId, item.OrganizerMailbox })
            .HasName("ak_organizer_schedules_id_identity");
        builder.HasMany(item => item.Reservations).WithOne().HasForeignKey(item => new
            { item.OrganizerScheduleId, item.OrganizerTenantId, item.OrganizerMailbox })
            .HasPrincipalKey(item => new { item.Id, item.TenantId, item.OrganizerMailbox })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_meeting_reservations_organizer_schedules_schedule_id");
    }
}

internal sealed class MeetingReservationConfiguration : IEntityTypeConfiguration<MeetingReservationEntity>
{
    public void Configure(EntityTypeBuilder<MeetingReservationEntity> builder)
    {
        builder.ToTable("meeting_reservations", table =>
        {
            table.HasCheckConstraint("ck_meeting_reservations_interval", "start_at < end_at AND schedule_revision > 0");
            table.HasCheckConstraint("ck_meeting_reservations_codes", "kind IN ('current', 'proposed') AND state IN ('active', 'released')");
            table.HasCheckConstraint("ck_meeting_reservations_release", "(state = 'active' AND released_at IS NULL) OR (state = 'released' AND released_at IS NOT NULL)");
        });
        builder.HasKey(item => item.Id).HasName("pk_meeting_reservations");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.OrganizerScheduleId).HasColumnName("organizer_schedule_id");
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.SchedulingOperationId).HasColumnName("scheduling_operation_id");
        builder.Property(item => item.OrganizerTenantId).HasColumnName("organizer_tenant_id").HasMaxLength(128).IsRequired();
        builder.Property(item => item.OrganizerMailbox).HasColumnName("organizer_mailbox").HasMaxLength(320).IsRequired();
        builder.Property(item => item.StartAt).HasColumnName("start_at");
        builder.Property(item => item.EndAt).HasColumnName("end_at");
        builder.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(16).IsRequired();
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(16).IsRequired();
        builder.Property(item => item.ScheduleRevision).HasColumnName("schedule_revision");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.ReleasedAt).HasColumnName("released_at");
        builder.HasIndex(item => new { item.OrganizerScheduleId, item.State, item.StartAt, item.EndAt }).HasDatabaseName("ix_meeting_reservations_schedule_interval");
        builder.HasIndex(item => new { item.MeetingId, item.Kind }).IsUnique().HasFilter("state = 'active'").HasDatabaseName("ux_meeting_reservations_active_meeting_kind");
        builder.HasIndex(item => item.SchedulingOperationId).HasDatabaseName("ix_meeting_reservations_scheduling_operation_id");
        builder.HasOne<MeetingEntity>().WithMany().HasForeignKey(item => new
            { item.MeetingId, item.OrganizerTenantId, item.OrganizerMailbox })
            .HasPrincipalKey(item => new { item.Id, item.OrganizerTenantId, item.OrganizerMailbox })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_meeting_reservations_meetings_meeting_id");
        builder.HasOne<SchedulingOperationEntity>().WithMany().HasForeignKey(item => new
            { item.SchedulingOperationId, item.MeetingId })
            .HasPrincipalKey(item => new { item.Id, item.MeetingId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_meeting_reservations_scheduling_operations_operation_id");
    }
}

internal sealed class SchedulingOperationConfiguration : IEntityTypeConfiguration<SchedulingOperationEntity>
{
    public void Configure(EntityTypeBuilder<SchedulingOperationEntity> builder)
    {
        builder.ToTable("scheduling_operations", table =>
        {
            table.HasCheckConstraint("ck_scheduling_operations_codes", "((type = 'create' AND action = 'meeting.create') OR (type = 'reschedule' AND action = 'meeting.reschedule')) AND state IN ('pending', 'processing', 'reconciling', 'succeeded', 'conflict', 'failed')");
            table.HasCheckConstraint("ck_scheduling_operations_hash", "payload_hash ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_scheduling_operations_attempts_generation", "generation > 0 AND attempt_count >= 0");
            table.HasCheckConstraint("ck_scheduling_operations_lease", "(state = 'processing' AND lease_owner IS NOT NULL AND length(btrim(lease_owner)) > 0 AND lease_expires_at IS NOT NULL) OR (state <> 'processing' AND lease_owner IS NULL AND lease_expires_at IS NULL)");
            table.HasCheckConstraint("ck_scheduling_operations_reason", "reason_code IS NULL OR reason_code IN ('calendar_unavailable', 'external_conflict', 'permission_revoked', 'verification_failed', 'retry_limit_reached', 'external_result_uncertain', 'operation_cancelled')");
        });
        builder.HasKey(item => item.Id).HasName("pk_scheduling_operations");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(item => item.Type).HasColumnName("type").HasMaxLength(32).IsRequired();
        builder.Property(item => item.Action).HasColumnName("action").HasMaxLength(64).IsRequired();
        builder.Property(item => item.PayloadHash).HasColumnName("payload_hash").HasMaxLength(64).IsRequired();
        builder.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(256).IsRequired();
        builder.Property(item => item.GraphTransactionId).HasColumnName("graph_transaction_id").HasMaxLength(64).IsRequired();
        builder.Property(item => item.GraphMarker).HasColumnName("graph_marker").HasMaxLength(128).IsRequired();
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.LeaseOwner).HasColumnName("lease_owner").HasMaxLength(128);
        builder.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
        builder.Property(item => item.Generation).HasColumnName("generation");
        builder.Property(item => item.AttemptCount).HasColumnName("attempt_count");
        builder.Property(item => item.ReasonCode).HasColumnName("reason_code").HasMaxLength(64);
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(item => new { item.AttendanceId, item.Action, item.IdempotencyKey }).IsUnique().HasDatabaseName("ux_scheduling_operations_attendance_action_idempotency");
        builder.HasAlternateKey(item => new { item.Id, item.MeetingId }).HasName("ak_scheduling_operations_id_meeting_id");
        builder.HasIndex(item => item.MeetingId).IsUnique().HasFilter("state IN ('pending', 'processing', 'reconciling')").HasDatabaseName("ux_scheduling_operations_active_meeting");
        builder.HasIndex(item => new { item.State, item.LeaseExpiresAt, item.CreatedAt }).HasDatabaseName("ix_scheduling_operations_worker_claim");
        builder.HasOne<MeetingEntity>().WithMany().HasForeignKey(item => new { item.MeetingId, item.AttendanceId })
            .HasPrincipalKey(item => new { item.Id, item.AttendanceId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_scheduling_operations_meetings_business_scope");
        builder.HasOne<AppIdentityUser>().WithMany().HasForeignKey(item => item.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_scheduling_operations_identity_users_actor_user_id");
    }
}
