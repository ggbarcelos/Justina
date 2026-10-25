using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Scheduling;

public static class MeetingStates
{
    public const string Proposed = "proposed";
    public const string ConfirmationPending = "confirmation_pending";
    public const string Confirmed = "confirmed";
    public const string Held = "held";
}

/// <summary>
/// Locally allocated meeting identity and the current requested and verified intervals.
/// The requested interval can advance while the last confirmed interval remains intact.
/// </summary>
public sealed class MeetingEntity
{
    private MeetingEntity()
    {
    }

    public MeetingEntity(
        Guid id,
        Guid attendanceId,
        Guid createdByUserId,
        string organizerTenantId,
        string organizerMailbox,
        DateTimeOffset requestedStartAt,
        DateTimeOffset requestedEndAt,
        string requestedTimeZoneId,
        DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        CreatedByUserId = PersistenceValue.RequiredId(createdByUserId, nameof(createdByUserId));
        OrganizerTenantId = RequiredText(organizerTenantId, nameof(organizerTenantId), 128);
        OrganizerMailbox = RequiredText(organizerMailbox, nameof(organizerMailbox), 320).ToLowerInvariant();
        (RequestedStartAt, RequestedEndAt) = ValidateInterval(requestedStartAt, requestedEndAt);
        RequestedTimeZoneId = RequiredText(requestedTimeZoneId, nameof(requestedTimeZoneId), 128);
        State = MeetingStates.Proposed;
        GraphTransactionId = Guid.NewGuid().ToString("N");
        GraphMarker = Id.ToString("N");
        CreatedAt = createdAt.ToUniversalTime();
        UpdatedAt = CreatedAt;
        UpdatedByUserId = CreatedByUserId;
        ScheduleRevision = 1;
        Revision = 1;

        Revisions.Add(new MeetingRevisionEntity(
            Guid.NewGuid(),
            Id,
            revision: 1,
            RequestedStartAt,
            RequestedEndAt,
            RequestedTimeZoneId,
            confirmedStartAt: null,
            confirmedEndAt: null,
            confirmedTimeZoneId: null,
            CreatedByUserId,
            CreatedAt));
    }

    public Guid Id { get; private set; }
    public Guid AttendanceId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public Guid UpdatedByUserId { get; private set; }
    public string OrganizerTenantId { get; private set; } = string.Empty;
    public string OrganizerMailbox { get; private set; } = string.Empty;
    public string State { get; private set; } = MeetingStates.Proposed;
    public DateTimeOffset RequestedStartAt { get; private set; }
    public DateTimeOffset RequestedEndAt { get; private set; }
    public string RequestedTimeZoneId { get; private set; } = string.Empty;
    public DateTimeOffset? ConfirmedStartAt { get; private set; }
    public DateTimeOffset? ConfirmedEndAt { get; private set; }
    public string? ConfirmedTimeZoneId { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public string? GraphEventId { get; private set; }
    public string? GraphChangeKey { get; private set; }
    public string GraphTransactionId { get; private set; } = string.Empty;
    public string GraphMarker { get; private set; } = string.Empty;
    public string? TeamsJoinUrl { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    /// <summary>Concurrency version for any persisted meeting change.</summary>
    public long Revision { get; private set; }
    /// <summary>Sequence number of the current requested interval snapshot.</summary>
    public long ScheduleRevision { get; private set; }
    public ICollection<MeetingRevisionEntity> Revisions { get; } = new List<MeetingRevisionEntity>();

    /// <summary>Records a new requested interval while retaining the last confirmed interval.</summary>
    public MeetingRevisionEntity RequestReschedule(
        DateTimeOffset requestedStartAt,
        DateTimeOffset requestedEndAt,
        string requestedTimeZoneId,
        Guid requestedByUserId,
        DateTimeOffset requestedAt)
    {
        (requestedStartAt, requestedEndAt) = ValidateInterval(requestedStartAt, requestedEndAt);
        requestedTimeZoneId = RequiredText(requestedTimeZoneId, nameof(requestedTimeZoneId), 128);
        requestedByUserId = PersistenceValue.RequiredId(requestedByUserId, nameof(requestedByUserId));
        var utcRequestedAt = requestedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(utcRequestedAt, UpdatedAt);

        var nextScheduleRevision = checked(ScheduleRevision + 1);
        var revision = new MeetingRevisionEntity(
            Guid.NewGuid(),
            Id,
            nextScheduleRevision,
            requestedStartAt,
            requestedEndAt,
            requestedTimeZoneId,
            ConfirmedStartAt,
            ConfirmedEndAt,
            ConfirmedTimeZoneId,
            requestedByUserId,
            utcRequestedAt);

        RequestedStartAt = requestedStartAt;
        RequestedEndAt = requestedEndAt;
        RequestedTimeZoneId = requestedTimeZoneId;
        UpdatedByUserId = requestedByUserId;
        UpdatedAt = utcRequestedAt;
        State = MeetingStates.ConfirmationPending;
        ScheduleRevision = nextScheduleRevision;
        Revision = checked(Revision + 1);
        Revisions.Add(revision);
        return revision;
    }

    public void MarkConfirmationPending(DateTimeOffset acceptedAt)
    {
        if (State != MeetingStates.Proposed)
        {
            throw new InvalidOperationException("Only a newly proposed meeting can enter initial confirmation pending.");
        }

        var utcAcceptedAt = acceptedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(utcAcceptedAt, UpdatedAt);
        State = MeetingStates.ConfirmationPending;
        UpdatedAt = utcAcceptedAt;
        Revision = checked(Revision + 1);
    }

    /// <summary>Stores values only after the external event and Teams link have been verified.</summary>
    public void ConfirmVerified(
        DateTimeOffset confirmedStartAt,
        DateTimeOffset confirmedEndAt,
        string confirmedTimeZoneId,
        string graphEventId,
        string? graphChangeKey,
        string teamsJoinUrl,
        DateTimeOffset confirmedAt)
    {
        if (State != MeetingStates.ConfirmationPending)
        {
            throw new InvalidOperationException("A meeting can be confirmed only while a scheduling request is pending.");
        }

        (confirmedStartAt, confirmedEndAt) = ValidateInterval(confirmedStartAt, confirmedEndAt);
        confirmedTimeZoneId = RequiredText(confirmedTimeZoneId, nameof(confirmedTimeZoneId), 128);
        graphEventId = RequiredText(graphEventId, nameof(graphEventId), 512);
        graphChangeKey = OptionalText(graphChangeKey, nameof(graphChangeKey), 512);
        teamsJoinUrl = RequiredText(teamsJoinUrl, nameof(teamsJoinUrl), 2048);
        var utcConfirmedAt = confirmedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(utcConfirmedAt, UpdatedAt);

        ConfirmedStartAt = confirmedStartAt;
        ConfirmedEndAt = confirmedEndAt;
        ConfirmedTimeZoneId = confirmedTimeZoneId;
        GraphEventId = graphEventId;
        GraphChangeKey = graphChangeKey;
        TeamsJoinUrl = teamsJoinUrl;
        ConfirmedAt = utcConfirmedAt;
        UpdatedAt = utcConfirmedAt;
        State = MeetingStates.Confirmed;
        Revision = checked(Revision + 1);
    }

    private static (DateTimeOffset Start, DateTimeOffset End) ValidateInterval(
        DateTimeOffset startAt,
        DateTimeOffset endAt)
    {
        var utcStart = startAt.ToUniversalTime();
        var utcEnd = endAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(utcStart, utcEnd, nameof(startAt));
        return (utcStart, utcEnd);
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

    private static string? OptionalText(string? value, string parameterName, int maxLength)
    {
        if (value is null)
        {
            return null;
        }

        return RequiredText(value, parameterName, maxLength);
    }
}

/// <summary>Append-only snapshot of a requested interval and the confirmed interval it followed.</summary>
public sealed class MeetingRevisionEntity
{
    private MeetingRevisionEntity()
    {
    }

    internal MeetingRevisionEntity(
        Guid id,
        Guid meetingId,
        long revision,
        DateTimeOffset requestedStartAt,
        DateTimeOffset requestedEndAt,
        string requestedTimeZoneId,
        DateTimeOffset? confirmedStartAt,
        DateTimeOffset? confirmedEndAt,
        string? confirmedTimeZoneId,
        Guid requestedByUserId,
        DateTimeOffset requestedAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        Revision = revision;
        (RequestedStartAt, RequestedEndAt) = ValidateInterval(requestedStartAt, requestedEndAt);
        RequestedTimeZoneId = RequiredText(requestedTimeZoneId, nameof(requestedTimeZoneId), 128);
        if (confirmedStartAt.HasValue != confirmedEndAt.HasValue
            || confirmedStartAt.HasValue != (confirmedTimeZoneId is not null))
        {
            throw new ArgumentException("A confirmed interval must include both endpoints and its timezone.");
        }

        if (confirmedStartAt is not null && confirmedEndAt is not null)
        {
            (ConfirmedStartAt, ConfirmedEndAt) = ValidateInterval(confirmedStartAt.Value, confirmedEndAt.Value);
            ConfirmedTimeZoneId = RequiredText(confirmedTimeZoneId!, nameof(confirmedTimeZoneId), 128);
        }

        RequestedByUserId = PersistenceValue.RequiredId(requestedByUserId, nameof(requestedByUserId));
        RequestedAt = requestedAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid MeetingId { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset RequestedStartAt { get; private set; }
    public DateTimeOffset RequestedEndAt { get; private set; }
    public string RequestedTimeZoneId { get; private set; } = string.Empty;
    public DateTimeOffset? ConfirmedStartAt { get; private set; }
    public DateTimeOffset? ConfirmedEndAt { get; private set; }
    public string? ConfirmedTimeZoneId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public ICollection<ParticipantEntity> Participants { get; } = new List<ParticipantEntity>();

    public ParticipantEntity AddParticipant(string? displayName, string emailAddress)
    {
        var participant = new ParticipantEntity(Guid.NewGuid(), Id, displayName, emailAddress);
        if (Participants.Any(existing => string.Equals(existing.EmailAddress, participant.EmailAddress, StringComparison.Ordinal)))
        {
            throw new ArgumentException("A participant with this email is already included in the meeting revision.", nameof(emailAddress));
        }

        Participants.Add(participant);
        return participant;
    }

    private static (DateTimeOffset Start, DateTimeOffset End) ValidateInterval(
        DateTimeOffset startAt,
        DateTimeOffset endAt)
    {
        var utcStart = startAt.ToUniversalTime();
        var utcEnd = endAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(utcStart, utcEnd, nameof(startAt));
        return (utcStart, utcEnd);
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

/// <summary>One attendee in the participant snapshot for a requested meeting revision.</summary>
public sealed class ParticipantEntity
{
    private ParticipantEntity()
    {
    }

    internal ParticipantEntity(Guid id, Guid meetingRevisionId, string? displayName, string emailAddress)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        MeetingRevisionId = PersistenceValue.RequiredId(meetingRevisionId, nameof(meetingRevisionId));
        DisplayName = OptionalText(displayName, nameof(displayName), 256);
        EmailAddress = RequiredText(emailAddress, nameof(emailAddress), 320).ToLowerInvariant();
    }

    public Guid Id { get; private set; }
    public Guid MeetingRevisionId { get; private set; }
    public string? DisplayName { get; private set; }
    public string EmailAddress { get; private set; } = string.Empty;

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

    private static string? OptionalText(string? value, string parameterName, int maxLength) =>
        value is null ? null : RequiredText(value, parameterName, maxLength);
}

internal sealed class MeetingEntityConfiguration : IEntityTypeConfiguration<MeetingEntity>
{
    public void Configure(EntityTypeBuilder<MeetingEntity> builder)
    {
        builder.ToTable("meetings", table =>
        {
            table.HasCheckConstraint(
                "ck_meetings_requested_interval",
                "requested_start_at < requested_end_at AND revision > 0 AND schedule_revision > 0");
            table.HasCheckConstraint(
                "ck_meetings_confirmed_interval",
                "(confirmed_start_at IS NULL AND confirmed_end_at IS NULL AND confirmed_time_zone_id IS NULL AND confirmed_at IS NULL) " +
                "OR (confirmed_start_at IS NOT NULL AND confirmed_end_at IS NOT NULL AND confirmed_start_at < confirmed_end_at " +
                "AND confirmed_time_zone_id IS NOT NULL AND confirmed_at IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_meetings_state",
                "state IN ('proposed', 'confirmation_pending', 'confirmed', 'held') " +
                "AND (state NOT IN ('confirmed', 'held') OR " +
                "(confirmed_start_at IS NOT NULL AND graph_event_id IS NOT NULL AND length(btrim(graph_event_id)) > 0 " +
                "AND teams_join_url IS NOT NULL AND length(btrim(teams_join_url)) > 0))");
            table.HasCheckConstraint(
                "ck_meetings_graph_markers",
                "length(btrim(graph_transaction_id)) > 0 AND length(btrim(graph_marker)) > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_meetings");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(item => item.UpdatedByUserId).HasColumnName("updated_by_user_id");
        builder.Property(item => item.OrganizerTenantId).HasColumnName("organizer_tenant_id").HasMaxLength(128).IsRequired();
        builder.Property(item => item.OrganizerMailbox).HasColumnName("organizer_mailbox").HasMaxLength(320).IsRequired();
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(32).IsRequired();
        builder.Property(item => item.RequestedStartAt).HasColumnName("requested_start_at");
        builder.Property(item => item.RequestedEndAt).HasColumnName("requested_end_at");
        builder.Property(item => item.RequestedTimeZoneId).HasColumnName("requested_time_zone_id").HasMaxLength(128).IsRequired();
        builder.Property(item => item.ConfirmedStartAt).HasColumnName("confirmed_start_at");
        builder.Property(item => item.ConfirmedEndAt).HasColumnName("confirmed_end_at");
        builder.Property(item => item.ConfirmedTimeZoneId).HasColumnName("confirmed_time_zone_id").HasMaxLength(128);
        builder.Property(item => item.ConfirmedAt).HasColumnName("confirmed_at");
        builder.Property(item => item.GraphEventId).HasColumnName("graph_event_id").HasMaxLength(512);
        builder.Property(item => item.GraphChangeKey).HasColumnName("graph_change_key").HasMaxLength(512);
        builder.Property(item => item.GraphTransactionId).HasColumnName("graph_transaction_id").HasMaxLength(64).IsRequired();
        builder.Property(item => item.GraphMarker).HasColumnName("graph_marker").HasMaxLength(64).IsRequired();
        builder.Property(item => item.TeamsJoinUrl).HasColumnName("teams_join_url").HasMaxLength(2048);
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedNever();
        builder.Property(item => item.ScheduleRevision).HasColumnName("schedule_revision");
        builder.HasIndex(item => item.AttendanceId).IsUnique().HasDatabaseName("ux_meetings_attendance_id");
        builder.HasAlternateKey(item => new { item.Id, item.OrganizerTenantId, item.OrganizerMailbox })
            .HasName("ak_meetings_id_organizer");
        builder.HasIndex(item => new { item.OrganizerTenantId, item.OrganizerMailbox, item.GraphMarker })
            .IsUnique()
            .HasDatabaseName("ux_meetings_organizer_marker");
        builder.HasOne<AttendanceEntity>()
            .WithMany()
            .HasForeignKey(item => item.AttendanceId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meetings_attendances_attendance_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meetings_admin_users_created_by_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meetings_admin_users_updated_by_user_id");
        builder.HasMany(item => item.Revisions)
            .WithOne()
            .HasForeignKey(item => item.MeetingId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meeting_revisions_meetings_meeting_id");
    }
}

internal sealed class MeetingRevisionEntityConfiguration : IEntityTypeConfiguration<MeetingRevisionEntity>
{
    public void Configure(EntityTypeBuilder<MeetingRevisionEntity> builder)
    {
        builder.ToTable("meeting_revisions", table =>
        {
            table.HasCheckConstraint(
                "ck_meeting_revisions_requested_interval",
                "revision > 0 AND requested_start_at < requested_end_at");
            table.HasCheckConstraint(
                "ck_meeting_revisions_confirmed_interval",
                "(confirmed_start_at IS NULL AND confirmed_end_at IS NULL AND confirmed_time_zone_id IS NULL) " +
                "OR (confirmed_start_at IS NOT NULL AND confirmed_end_at IS NOT NULL " +
                "AND confirmed_start_at < confirmed_end_at AND confirmed_time_zone_id IS NOT NULL)");
        });
        builder.HasKey(item => item.Id).HasName("pk_meeting_revisions");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.Revision).HasColumnName("revision");
        builder.Property(item => item.RequestedStartAt).HasColumnName("requested_start_at");
        builder.Property(item => item.RequestedEndAt).HasColumnName("requested_end_at");
        builder.Property(item => item.RequestedTimeZoneId).HasColumnName("requested_time_zone_id").HasMaxLength(128).IsRequired();
        builder.Property(item => item.ConfirmedStartAt).HasColumnName("confirmed_start_at");
        builder.Property(item => item.ConfirmedEndAt).HasColumnName("confirmed_end_at");
        builder.Property(item => item.ConfirmedTimeZoneId).HasColumnName("confirmed_time_zone_id").HasMaxLength(128);
        builder.Property(item => item.RequestedByUserId).HasColumnName("requested_by_user_id");
        builder.Property(item => item.RequestedAt).HasColumnName("requested_at");
        builder.HasIndex(item => new { item.MeetingId, item.Revision })
            .IsUnique()
            .HasDatabaseName("ux_meeting_revisions_meeting_revision");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.RequestedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meeting_revisions_admin_users_requested_by_user_id");
        builder.HasMany(item => item.Participants)
            .WithOne()
            .HasForeignKey(item => item.MeetingRevisionId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meeting_participants_revisions_meeting_revision_id");
    }
}

internal sealed class ParticipantEntityConfiguration : IEntityTypeConfiguration<ParticipantEntity>
{
    public void Configure(EntityTypeBuilder<ParticipantEntity> builder)
    {
        builder.ToTable("meeting_participants", table =>
            table.HasCheckConstraint(
                "ck_meeting_participants_email",
                "length(btrim(email_address)) > 0 AND email_address = lower(btrim(email_address))"));
        builder.HasKey(item => item.Id).HasName("pk_meeting_participants");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MeetingRevisionId).HasColumnName("meeting_revision_id");
        builder.Property(item => item.DisplayName).HasColumnName("display_name").HasMaxLength(256);
        builder.Property(item => item.EmailAddress).HasColumnName("email_address").HasMaxLength(320).IsRequired();
        builder.HasIndex(item => new { item.MeetingRevisionId, item.EmailAddress })
            .IsUnique()
            .HasDatabaseName("ux_meeting_participants_revision_email");
    }
}
