using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Minutes;

public static class MinuteVersionStates
{
    public const string Draft = "draft";
    public const string Confirmed = "confirmed";
}

public static class MinuteFieldStates
{
    public const string Proposed = "proposed";
    public const string Pending = "pending";
    public const string Corrected = "corrected";
    public const string Confirmed = "confirmed";
}

/// <summary>A recorded occurrence fact. A scheduled date alone does not create this row.</summary>
public sealed class MeetingOccurrence
{
    private MeetingOccurrence()
    {
    }

    public MeetingOccurrence(
        Guid id,
        Guid meetingId,
        DateTimeOffset occurredAt,
        Guid recordedByUserId,
        DateTimeOffset recordedAt,
        string source,
        string? evidenceReference = null)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        OccurredAt = occurredAt.ToUniversalTime();
        RecordedByUserId = PersistenceValue.RequiredId(recordedByUserId, nameof(recordedByUserId));
        RecordedAt = recordedAt.ToUniversalTime();
        Source = PersistenceValue.TechnicalCode(source, nameof(source));
        EvidenceReference = OptionalText(evidenceReference, nameof(evidenceReference), 2048);
    }

    public Guid Id { get; private set; }
    public Guid MeetingId { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }
    public string Source { get; private set; } = string.Empty;
    public string? EvidenceReference { get; private set; }

    private static string? OptionalText(string? value, string parameterName, int maxLength)
    {
        if (value is null)
        {
            return null;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Value must not exceed {maxLength} characters.", parameterName);
        }

        return normalized;
    }
}

/// <summary>Metadata and an opaque private reference to content associated with a meeting.</summary>
public sealed class MeetingContent
{
    private MeetingContent()
    {
    }

    public MeetingContent(
        Guid id,
        Guid meetingId,
        string sourceOrigin,
        string contentType,
        string contentReference,
        Guid recordedByUserId,
        DateTimeOffset recordedAt,
        DateTimeOffset? capturedAt = null,
        string? graphArtifactId = null)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        SourceOrigin = PersistenceValue.TechnicalCode(sourceOrigin, nameof(sourceOrigin));
        ContentType = PersistenceValue.TechnicalCode(contentType, nameof(contentType));
        ContentReference = RequiredText(contentReference, nameof(contentReference), 1024);
        RecordedByUserId = PersistenceValue.RequiredId(recordedByUserId, nameof(recordedByUserId));
        RecordedAt = recordedAt.ToUniversalTime();
        CapturedAt = capturedAt?.ToUniversalTime();
        GraphArtifactId = OptionalText(graphArtifactId, nameof(graphArtifactId), 512);
    }

    public Guid Id { get; private set; }
    public Guid MeetingId { get; private set; }
    public string SourceOrigin { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public string ContentReference { get; private set; } = string.Empty;
    public string? GraphArtifactId { get; private set; }
    public DateTimeOffset? CapturedAt { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }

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

/// <summary>
/// Current authorization state for one meeting/source/purpose scope. Role and evidence are facts;
/// no role eligibility or post-revocation artifact policy is encoded here.
/// </summary>
public sealed class ContentUseAuthorization
{
    private ContentUseAuthorization()
    {
    }

    private ContentUseAuthorization(
        Guid meetingId,
        Guid sourceId,
        string purpose,
        Guid actorUserId,
        string actorRole,
        bool actorRoleVerified,
        string? evidenceReference,
        DateTimeOffset authorizedAt)
    {
        Id = Guid.NewGuid();
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        SourceId = PersistenceValue.RequiredId(sourceId, nameof(sourceId));
        Purpose = PersistenceValue.TechnicalCode(purpose, nameof(purpose));
        ActorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        ActorRole = PersistenceValue.TechnicalCode(actorRole, nameof(actorRole));
        ActorRoleVerified = actorRoleVerified;
        EvidenceReference = OptionalText(evidenceReference, nameof(evidenceReference), 2048);
        AuthorizedAt = authorizedAt.ToUniversalTime();
        UpdatedAt = AuthorizedAt;
        Version = 1;
        Revisions.Add(new ContentUseAuthorizationRevision(
            Id,
            Version,
            "recorded",
            ActorUserId,
            ActorRole,
            ActorRoleVerified,
            EvidenceReference,
            null,
            AuthorizedAt));
    }

    public Guid Id { get; private set; }
    public Guid MeetingId { get; private set; }
    public Guid SourceId { get; private set; }
    public string Purpose { get; private set; } = string.Empty;
    public Guid ActorUserId { get; private set; }
    public string ActorRole { get; private set; } = string.Empty;
    public bool ActorRoleVerified { get; private set; }
    public string? EvidenceReference { get; private set; }
    public DateTimeOffset AuthorizedAt { get; private set; }
    public Guid? RevokedByUserId { get; private set; }
    public string? RevokedByRole { get; private set; }
    public bool? RevokedByRoleVerified { get; private set; }
    public string? RevocationReason { get; private set; }
    public string? RevocationEvidenceReference { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public long Version { get; private set; }
    public ICollection<ContentUseAuthorizationRevision> Revisions { get; } = new List<ContentUseAuthorizationRevision>();

    public static ContentUseAuthorization Record(
        Guid meetingId,
        Guid sourceId,
        string purpose,
        Guid actorUserId,
        string actorRole,
        bool actorRoleVerified,
        string? evidenceReference,
        DateTimeOffset authorizedAt) =>
        new(meetingId, sourceId, purpose, actorUserId, actorRole, actorRoleVerified, evidenceReference, authorizedAt);

    public bool MatchesScope(Guid meetingId, Guid sourceId, string purpose) =>
        MeetingId == meetingId
        && SourceId == sourceId
        && string.Equals(Purpose, purpose, StringComparison.Ordinal);

    public void Revoke(Guid actorUserId, string reason, DateTimeOffset revokedAt) =>
        Revoke(actorUserId, "unverified", false, reason, null, revokedAt);

    public void Revoke(
        Guid actorUserId,
        string actorRole,
        bool actorRoleVerified,
        string reason,
        string? evidenceReference,
        DateTimeOffset revokedAt)
    {
        if (RevokedAt is not null)
        {
            throw new InvalidOperationException("This content-use authorization has already been revoked.");
        }

        actorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        actorRole = PersistenceValue.TechnicalCode(actorRole, nameof(actorRole));
        reason = RequiredText(reason, nameof(reason), 256);
        evidenceReference = OptionalText(evidenceReference, nameof(evidenceReference), 2048);
        revokedAt = revokedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(revokedAt, UpdatedAt);

        RevokedByUserId = actorUserId;
        RevokedByRole = actorRole;
        RevokedByRoleVerified = actorRoleVerified;
        RevocationReason = reason;
        RevocationEvidenceReference = evidenceReference;
        RevokedAt = revokedAt;
        UpdatedAt = revokedAt;
        Version = checked(Version + 1);
        Revisions.Add(new ContentUseAuthorizationRevision(
            Id,
            Version,
            "revoked",
            actorUserId,
            actorRole,
            actorRoleVerified,
            evidenceReference,
            reason,
            revokedAt));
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

    private static string? OptionalText(string? value, string parameterName, int maxLength) =>
        value is null ? null : RequiredText(value, parameterName, maxLength);
}

/// <summary>Append-only evidence for an authorization grant or its revocation.</summary>
public sealed class ContentUseAuthorizationRevision
{
    private ContentUseAuthorizationRevision()
    {
    }

    internal ContentUseAuthorizationRevision(
        Guid authorizationId,
        long version,
        string action,
        Guid actorUserId,
        string? actorRole,
        bool actorRoleVerified,
        string? evidenceReference,
        string? reason,
        DateTimeOffset occurredAt)
    {
        Id = Guid.NewGuid();
        AuthorizationId = PersistenceValue.RequiredId(authorizationId, nameof(authorizationId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        Version = version;
        Action = PersistenceValue.TechnicalCode(action, nameof(action));
        ActorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        ActorRole = actorRole is null ? null : PersistenceValue.TechnicalCode(actorRole, nameof(actorRole));
        ActorRoleVerified = actorRoleVerified;
        EvidenceReference = OptionalText(evidenceReference, nameof(evidenceReference), 2048);
        Reason = OptionalText(reason, nameof(reason), 256);
        OccurredAt = occurredAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid AuthorizationId { get; private set; }
    public long Version { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public Guid ActorUserId { get; private set; }
    public string? ActorRole { get; private set; }
    public bool ActorRoleVerified { get; private set; }
    public string? EvidenceReference { get; private set; }
    public string? Reason { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }

    private static string? OptionalText(string? value, string parameterName, int maxLength)
    {
        if (value is null)
        {
            return null;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Value must not exceed {maxLength} characters.", parameterName);
        }

        return normalized;
    }
}

/// <summary>One versioned, manually reviewable minute aggregate for a meeting.</summary>
public sealed class Minute
{
    private Minute()
    {
    }

    private Minute(Guid id, Guid meetingId, Guid attendanceId, DateTimeOffset createdAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        CreatedAt = createdAt.ToUniversalTime();
        UpdatedAt = CreatedAt;
        Revision = 1;
    }

    public Guid Id { get; private set; }
    public Guid MeetingId { get; private set; }
    public Guid AttendanceId { get; private set; }
    public int CurrentVersion { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public long Revision { get; private set; }
    public ICollection<MinuteVersion> Versions { get; } = new List<MinuteVersion>();

    /// <summary>Creates a test-friendly scope when meeting and attendance IDs have not been separated.</summary>
    public static Minute Create(Guid meetingId, DateTimeOffset createdAt) =>
        Create(meetingId, meetingId, createdAt);

    public static Minute Create(Guid attendanceId, Guid meetingId, DateTimeOffset createdAt) =>
        new(Guid.NewGuid(), meetingId, attendanceId, createdAt);

    public MinuteVersion AddVersion(IEnumerable<MinuteField> fields, Guid authoredByUserId, DateTimeOffset createdAt)
        => AddVersion(fields, authoredByUserId, createdAt, MinuteVersionStates.Draft, confirmedByUserId: null, confirmedAt: null);

    /// <summary>Confirms a reviewed snapshot by appending a new immutable version.</summary>
    public MinuteVersion ConfirmVersion(int expectedVersion, Guid actorUserId, DateTimeOffset confirmedAt)
    {
        var current = Versions.SingleOrDefault(version => version.Number == expectedVersion)
            ?? throw new InvalidOperationException("The requested minute version does not exist.");
        if (current.Number != CurrentVersion)
        {
            throw new InvalidOperationException("Only the current minute version can be confirmed.");
        }

        if (current.State == MinuteVersionStates.Confirmed)
        {
            return current;
        }

        actorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        confirmedAt = confirmedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(confirmedAt, current.CreatedAt);
        var confirmedFields = current.Fields.Select(field => field.CopyForConfirmation(actorUserId, confirmedAt)).ToArray();
        return AddVersion(
            confirmedFields,
            actorUserId,
            confirmedAt,
            MinuteVersionStates.Confirmed,
            actorUserId,
            confirmedAt);
    }

    private MinuteVersion AddVersion(
        IEnumerable<MinuteField> fields,
        Guid authoredByUserId,
        DateTimeOffset createdAt,
        string state,
        Guid? confirmedByUserId,
        DateTimeOffset? confirmedAt)
    {
        ArgumentNullException.ThrowIfNull(fields);
        authoredByUserId = PersistenceValue.RequiredId(authoredByUserId, nameof(authoredByUserId));
        var suppliedFields = fields.ToArray();
        if (suppliedFields.Length == 0)
        {
            throw new ArgumentException("A minute version must contain at least one field.", nameof(fields));
        }

        if (suppliedFields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != suppliedFields.Length)
        {
            throw new ArgumentException("Field names must be unique within a minute version.", nameof(fields));
        }

        var utcCreatedAt = createdAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(utcCreatedAt, UpdatedAt);
        var number = checked(CurrentVersion + 1);
        var version = new MinuteVersion(
            Guid.NewGuid(),
            Id,
            MeetingId,
            AttendanceId,
            number,
            state,
            authoredByUserId,
            utcCreatedAt,
            confirmedByUserId,
            confirmedAt,
            suppliedFields);
        Versions.Add(version);
        CurrentVersion = number;
        UpdatedAt = utcCreatedAt;
        Revision = checked(Revision + 1);
        return version;
    }
}

/// <summary>An immutable minute snapshot. Confirmed snapshots are distinct versions.</summary>
public sealed class MinuteVersion
{
    private MinuteVersion()
    {
    }

    internal MinuteVersion(
        Guid id,
        Guid minuteId,
        Guid meetingId,
        Guid attendanceId,
        int number,
        string state,
        Guid authoredByUserId,
        DateTimeOffset createdAt,
        Guid? confirmedByUserId,
        DateTimeOffset? confirmedAt,
        IEnumerable<MinuteField> fields)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        MinuteId = PersistenceValue.RequiredId(minuteId, nameof(minuteId));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        Number = number;
        State = state is MinuteVersionStates.Draft or MinuteVersionStates.Confirmed
            ? state
            : throw new ArgumentOutOfRangeException(nameof(state));
        AuthoredByUserId = PersistenceValue.RequiredId(authoredByUserId, nameof(authoredByUserId));
        CreatedAt = createdAt.ToUniversalTime();
        ConfirmedByUserId = confirmedByUserId is null
            ? null
            : PersistenceValue.RequiredId(confirmedByUserId.Value, nameof(confirmedByUserId));
        ConfirmedAt = confirmedAt?.ToUniversalTime();
        foreach (var field in fields)
        {
            field.AttachTo(Id, MeetingId);
            Fields.Add(field);
        }

        if (Fields.Count == 0)
        {
            throw new ArgumentException("A minute version must contain at least one field.", nameof(fields));
        }

        if (State == MinuteVersionStates.Confirmed && (ConfirmedByUserId is null || ConfirmedAt is null))
        {
            throw new ArgumentException("A confirmed minute version requires confirmation evidence.", nameof(state));
        }
    }

    public Guid Id { get; private set; }
    public Guid MinuteId { get; private set; }
    public Guid MeetingId { get; private set; }
    public Guid AttendanceId { get; private set; }
    public int Number { get; private set; }
    public string State { get; private set; } = MinuteVersionStates.Draft;
    public Guid AuthoredByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid? ConfirmedByUserId { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public ICollection<MinuteField> Fields { get; } = new List<MinuteField>();
    public IReadOnlyCollection<MinuteField> PendingFields =>
        Fields.Where(minuteField => minuteField.State is MinuteFieldStates.Pending or MinuteFieldStates.Proposed).ToArray();
}

/// <summary>Minute field value with its source and author/confirmation provenance.</summary>
public sealed class MinuteField
{
    private MinuteField()
    {
    }

    private MinuteField(
        string name,
        string? value,
        string state,
        string sourceOrigin,
        Guid? sourceId,
        Guid authorUserId,
        DateTimeOffset authoredAt,
        Guid? confirmedByUserId = null,
        DateTimeOffset? confirmedAt = null)
    {
        Id = Guid.NewGuid();
        Name = RequiredText(name, nameof(name), 128);
        Value = value;
        State = state is MinuteFieldStates.Proposed or MinuteFieldStates.Pending or MinuteFieldStates.Corrected or MinuteFieldStates.Confirmed
            ? state
            : throw new ArgumentOutOfRangeException(nameof(state));
        SourceOrigin = PersistenceValue.TechnicalCode(sourceOrigin, nameof(sourceOrigin));
        SourceContentId = sourceId is null ? null : PersistenceValue.RequiredId(sourceId.Value, nameof(sourceId));
        AuthoredByUserId = PersistenceValue.RequiredId(authorUserId, nameof(authorUserId));
        AuthoredAt = authoredAt.ToUniversalTime();
        ConfirmedByUserId = confirmedByUserId is null
            ? null
            : PersistenceValue.RequiredId(confirmedByUserId.Value, nameof(confirmedByUserId));
        ConfirmedAt = confirmedAt?.ToUniversalTime();
        if (State == MinuteFieldStates.Confirmed && (ConfirmedByUserId is null || ConfirmedAt is null)
            || State != MinuteFieldStates.Confirmed && (ConfirmedByUserId is not null || ConfirmedAt is not null))
        {
            throw new ArgumentException("Confirmed fields require confirmation evidence.", nameof(state));
        }
    }

    public Guid Id { get; private set; }
    public Guid MinuteVersionId { get; private set; }
    public Guid MeetingId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Value { get; private set; }
    public string State { get; private set; } = MinuteFieldStates.Pending;
    public string SourceOrigin { get; private set; } = string.Empty;
    public Guid? SourceContentId { get; private set; }
    public Guid AuthoredByUserId { get; private set; }
    public DateTimeOffset AuthoredAt { get; private set; }
    public Guid? ConfirmedByUserId { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }

    public static MinuteField Create(
        string name,
        string? value,
        string state,
        string sourceOrigin,
        Guid? sourceId,
        Guid authorUserId,
        DateTimeOffset authoredAt) =>
        new(name, value, state, sourceOrigin, sourceId, authorUserId, authoredAt);

    public void Confirm(Guid actorUserId, DateTimeOffset confirmedAt)
    {
        if (State == MinuteFieldStates.Confirmed)
        {
            throw new InvalidOperationException("This minute field is already confirmed.");
        }

        if (string.IsNullOrWhiteSpace(Value))
        {
            throw new InvalidOperationException("A field without a value remains pending.");
        }

        actorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        confirmedAt = confirmedAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThan(confirmedAt, AuthoredAt);
        State = MinuteFieldStates.Confirmed;
        ConfirmedByUserId = actorUserId;
        ConfirmedAt = confirmedAt;
    }

    internal MinuteField CopyForConfirmation(Guid actorUserId, DateTimeOffset confirmedAt)
    {
        if (State == MinuteFieldStates.Confirmed)
        {
            return new MinuteField(
                Name,
                Value,
                State,
                SourceOrigin,
                SourceContentId,
                AuthoredByUserId,
                AuthoredAt,
                ConfirmedByUserId,
                ConfirmedAt);
        }

        var hasValue = !string.IsNullOrWhiteSpace(Value);
        var copy = new MinuteField(
            Name,
            Value,
            hasValue ? State : MinuteFieldStates.Pending,
            SourceOrigin,
            SourceContentId,
            AuthoredByUserId,
            AuthoredAt);
        if (hasValue)
        {
            copy.Confirm(actorUserId, confirmedAt);
        }

        return copy;
    }

    internal void AttachTo(Guid minuteVersionId, Guid meetingId)
    {
        if (MinuteVersionId != Guid.Empty || MeetingId != Guid.Empty)
        {
            throw new InvalidOperationException("A minute field can belong to only one minute version.");
        }

        MinuteVersionId = PersistenceValue.RequiredId(minuteVersionId, nameof(minuteVersionId));
        MeetingId = PersistenceValue.RequiredId(meetingId, nameof(meetingId));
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

internal sealed class MeetingOccurrenceConfiguration : IEntityTypeConfiguration<MeetingOccurrence>
{
    public void Configure(EntityTypeBuilder<MeetingOccurrence> builder)
    {
        builder.ToTable("meeting_occurrences", table =>
        {
            table.HasCheckConstraint("ck_meeting_occurrences_source", "source ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
            table.HasCheckConstraint("ck_meeting_occurrences_evidence", "evidence_reference IS NULL OR length(btrim(evidence_reference)) > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_meeting_occurrences");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.OccurredAt).HasColumnName("occurred_at");
        builder.Property(item => item.RecordedByUserId).HasColumnName("recorded_by_user_id");
        builder.Property(item => item.RecordedAt).HasColumnName("recorded_at");
        builder.Property(item => item.Source).HasColumnName("source").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.EvidenceReference).HasColumnName("evidence_reference").HasMaxLength(2048);
        builder.HasIndex(item => item.MeetingId).IsUnique().HasDatabaseName("ux_meeting_occurrences_meeting_id");
        builder.HasIndex(item => new { item.RecordedAt, item.Id }).HasDatabaseName("ix_meeting_occurrences_recorded_at");
        builder.HasOne<MeetingEntity>()
            .WithMany()
            .HasForeignKey(item => item.MeetingId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meeting_occurrences_meetings_meeting_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.RecordedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meeting_occurrences_admin_users_recorded_by_user_id");
    }
}

internal sealed class MeetingContentConfiguration : IEntityTypeConfiguration<MeetingContent>
{
    public void Configure(EntityTypeBuilder<MeetingContent> builder)
    {
        builder.ToTable("meeting_contents", table =>
        {
            table.HasCheckConstraint("ck_meeting_contents_codes",
                "source_origin ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND content_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
            table.HasCheckConstraint("ck_meeting_contents_reference", "length(btrim(content_reference)) > 0");
            table.HasCheckConstraint("ck_meeting_contents_graph_artifact", "graph_artifact_id IS NULL OR length(btrim(graph_artifact_id)) > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_meeting_contents");
        builder.HasAlternateKey(item => new { item.Id, item.MeetingId }).HasName("ak_meeting_contents_id_meeting_id");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.SourceOrigin).HasColumnName("source_origin").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.ContentType).HasColumnName("content_type").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.ContentReference).HasColumnName("content_reference").HasMaxLength(1024).IsRequired();
        builder.Property(item => item.GraphArtifactId).HasColumnName("graph_artifact_id").HasMaxLength(512);
        builder.Property(item => item.CapturedAt).HasColumnName("captured_at");
        builder.Property(item => item.RecordedByUserId).HasColumnName("recorded_by_user_id");
        builder.Property(item => item.RecordedAt).HasColumnName("recorded_at");
        builder.HasIndex(item => new { item.MeetingId, item.RecordedAt, item.Id }).HasDatabaseName("ix_meeting_contents_history");
        builder.HasIndex(item => new { item.MeetingId, item.GraphArtifactId })
            .IsUnique()
            .HasFilter("graph_artifact_id IS NOT NULL")
            .HasDatabaseName("ux_meeting_contents_graph_artifact");
        builder.HasOne<MeetingEntity>()
            .WithMany()
            .HasForeignKey(item => item.MeetingId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meeting_contents_meetings_meeting_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.RecordedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_meeting_contents_admin_users_recorded_by_user_id");
    }
}

internal sealed class ContentUseAuthorizationConfiguration : IEntityTypeConfiguration<ContentUseAuthorization>
{
    public void Configure(EntityTypeBuilder<ContentUseAuthorization> builder)
    {
        builder.ToTable("content_use_authorizations", table =>
        {
            table.HasCheckConstraint("ck_content_use_authorizations_version", "version > 0");
            table.HasCheckConstraint("ck_content_use_authorizations_codes",
                "purpose ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND actor_role ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                "AND (revoked_by_role IS NULL OR revoked_by_role ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
            table.HasCheckConstraint("ck_content_use_authorizations_revocation",
                "(revoked_at IS NULL AND revoked_by_user_id IS NULL AND revoked_by_role IS NULL AND revoked_by_role_verified IS NULL " +
                "AND revocation_reason IS NULL AND revocation_evidence_reference IS NULL) OR " +
                "(revoked_at IS NOT NULL AND revoked_by_user_id IS NOT NULL AND revoked_by_role IS NOT NULL " +
                "AND revoked_by_role_verified IS NOT NULL AND revocation_reason IS NOT NULL)");
        });
        builder.HasKey(item => item.Id).HasName("pk_content_use_authorizations");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.SourceId).HasColumnName("source_id");
        builder.Property(item => item.Purpose).HasColumnName("purpose").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(item => item.ActorRole).HasColumnName("actor_role").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.ActorRoleVerified).HasColumnName("actor_role_verified");
        builder.Property(item => item.EvidenceReference).HasColumnName("evidence_reference").HasMaxLength(2048);
        builder.Property(item => item.AuthorizedAt).HasColumnName("authorized_at");
        builder.Property(item => item.RevokedByUserId).HasColumnName("revoked_by_user_id");
        builder.Property(item => item.RevokedByRole).HasColumnName("revoked_by_role").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.RevokedByRoleVerified).HasColumnName("revoked_by_role_verified");
        builder.Property(item => item.RevocationReason).HasColumnName("revocation_reason").HasMaxLength(256);
        builder.Property(item => item.RevocationEvidenceReference).HasColumnName("revocation_evidence_reference").HasMaxLength(2048);
        builder.Property(item => item.RevokedAt).HasColumnName("revoked_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => new { item.MeetingId, item.SourceId, item.Purpose })
            .IsUnique()
            .HasFilter("revoked_at IS NULL")
            .HasDatabaseName("ux_content_use_authorizations_current_scope");
        builder.HasIndex(item => new { item.MeetingId, item.SourceId, item.AuthorizedAt })
            .HasDatabaseName("ix_content_use_authorizations_history");
        builder.HasOne<MeetingContent>()
            .WithMany()
            .HasForeignKey(item => new { item.SourceId, item.MeetingId })
            .HasPrincipalKey(item => new { item.Id, item.MeetingId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_content_use_authorizations_meeting_contents_source_meeting");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_content_use_authorizations_admin_users_actor_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.RevokedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_content_use_authorizations_admin_users_revoked_by_user_id");
        builder.HasMany(item => item.Revisions)
            .WithOne()
            .HasForeignKey(item => item.AuthorizationId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_content_auth_revisions_authorization_id");
    }
}

internal sealed class ContentUseAuthorizationRevisionConfiguration : IEntityTypeConfiguration<ContentUseAuthorizationRevision>
{
    public void Configure(EntityTypeBuilder<ContentUseAuthorizationRevision> builder)
    {
        builder.ToTable("content_use_authorization_revisions", table =>
        {
            table.HasCheckConstraint("ck_content_use_authorization_revisions_version", "version > 0");
            table.HasCheckConstraint("ck_content_use_authorization_revisions_action",
                "action IN ('recorded', 'revoked') AND (actor_role IS NULL OR actor_role ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
            table.HasCheckConstraint("ck_content_use_authorization_revisions_evidence",
                "(evidence_reference IS NULL OR length(btrim(evidence_reference)) > 0) AND (reason IS NULL OR length(btrim(reason)) > 0)");
        });
        builder.HasKey(item => item.Id).HasName("pk_content_use_authorization_revisions");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AuthorizationId).HasColumnName("authorization_id");
        builder.Property(item => item.Version).HasColumnName("version");
        builder.Property(item => item.Action).HasColumnName("action").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(item => item.ActorRole).HasColumnName("actor_role").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.ActorRoleVerified).HasColumnName("actor_role_verified");
        builder.Property(item => item.EvidenceReference).HasColumnName("evidence_reference").HasMaxLength(2048);
        builder.Property(item => item.Reason).HasColumnName("reason").HasMaxLength(256);
        builder.Property(item => item.OccurredAt).HasColumnName("occurred_at");
        builder.HasIndex(item => new { item.AuthorizationId, item.Version }).IsUnique().HasDatabaseName("ux_content_use_authorization_revisions_version");
        builder.HasIndex(item => new { item.ActorUserId, item.OccurredAt }).HasDatabaseName("ix_content_use_authorization_revisions_actor_history");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_content_use_authorization_revisions_admin_users_actor_user_id");
    }
}

internal sealed class MinuteConfiguration : IEntityTypeConfiguration<Minute>
{
    public void Configure(EntityTypeBuilder<Minute> builder)
    {
        builder.ToTable("minutes", table =>
            table.HasCheckConstraint("ck_minutes_version_revision", "current_version >= 0 AND revision > 0"));
        builder.HasKey(item => item.Id).HasName("pk_minutes");
        builder.HasAlternateKey(item => new { item.Id, item.MeetingId, item.AttendanceId })
            .HasName("ak_minutes_id_meeting_attendance");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.CurrentVersion).HasColumnName("current_version");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => item.MeetingId).IsUnique().HasDatabaseName("ux_minutes_meeting_id");
        builder.HasIndex(item => item.AttendanceId).IsUnique().HasDatabaseName("ux_minutes_attendance_id");
        builder.HasOne<MeetingEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.MeetingId, item.AttendanceId })
            .HasPrincipalKey(item => new { item.Id, item.AttendanceId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minutes_meetings_meeting_attendance");
        builder.HasMany(item => item.Versions)
            .WithOne()
            .HasForeignKey(item => new { item.MinuteId, item.MeetingId, item.AttendanceId })
            .HasPrincipalKey(item => new { item.Id, item.MeetingId, item.AttendanceId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_versions_minutes_minute_meeting_attendance");
    }
}

internal sealed class MinuteVersionConfiguration : IEntityTypeConfiguration<MinuteVersion>
{
    public void Configure(EntityTypeBuilder<MinuteVersion> builder)
    {
        builder.Ignore(item => item.PendingFields);
        builder.ToTable("minute_versions", table =>
        {
            table.HasCheckConstraint("ck_minute_versions_state", "number > 0 AND state IN ('draft', 'confirmed')");
            table.HasCheckConstraint("ck_minute_versions_confirmation",
                "(state = 'draft' AND confirmed_by_user_id IS NULL AND confirmed_at IS NULL) OR " +
                "(state = 'confirmed' AND confirmed_by_user_id IS NOT NULL AND confirmed_at IS NOT NULL)");
        });
        builder.HasKey(item => item.Id).HasName("pk_minute_versions");
        builder.HasAlternateKey(item => new { item.Id, item.MeetingId }).HasName("ak_minute_versions_id_meeting_id");
        builder.HasAlternateKey(item => new { item.Id, item.AttendanceId, item.Number, item.State })
            .HasName("ak_minute_versions_id_attendance_number_state");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MinuteId).HasColumnName("minute_id");
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.Number).HasColumnName("number");
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.AuthoredByUserId).HasColumnName("authored_by_user_id");
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.ConfirmedByUserId).HasColumnName("confirmed_by_user_id");
        builder.Property(item => item.ConfirmedAt).HasColumnName("confirmed_at");
        builder.HasIndex(item => new { item.MinuteId, item.Number }).IsUnique().HasDatabaseName("ux_minute_versions_minute_number");
        builder.HasIndex(item => new { item.AttendanceId, item.State, item.Number }).HasDatabaseName("ix_minute_versions_attendance_state");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.AuthoredByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_versions_admin_users_authored_by_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ConfirmedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_versions_admin_users_confirmed_by_user_id");
        builder.HasMany(item => item.Fields)
            .WithOne()
            .HasForeignKey(item => new { item.MinuteVersionId, item.MeetingId })
            .HasPrincipalKey(item => new { item.Id, item.MeetingId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_fields_minute_versions_version_meeting");
    }
}

internal sealed class MinuteFieldConfiguration : IEntityTypeConfiguration<MinuteField>
{
    public void Configure(EntityTypeBuilder<MinuteField> builder)
    {
        builder.ToTable("minute_fields", table =>
        {
            table.HasCheckConstraint("ck_minute_fields_state",
                "state IN ('proposed', 'pending', 'corrected', 'confirmed') AND " +
                "(state <> 'confirmed' OR (confirmed_by_user_id IS NOT NULL AND confirmed_at IS NOT NULL)) AND " +
                "(state = 'confirmed' OR (confirmed_by_user_id IS NULL AND confirmed_at IS NULL))");
            table.HasCheckConstraint("ck_minute_fields_codes",
                "source_origin ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND length(btrim(name)) > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_minute_fields");
        builder.HasAlternateKey(item => new { item.Id, item.MinuteVersionId }).HasName("ak_minute_fields_id_version_id");
        builder.HasAlternateKey(item => new { item.Id, item.MinuteVersionId, item.State })
            .HasName("ak_minute_fields_id_version_state");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.MinuteVersionId).HasColumnName("minute_version_id");
        builder.Property(item => item.MeetingId).HasColumnName("meeting_id");
        builder.Property(item => item.Name).HasColumnName("name").HasMaxLength(128).IsRequired();
        builder.Property(item => item.Value).HasColumnName("value").HasColumnType("text");
        builder.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        builder.Property(item => item.SourceOrigin).HasColumnName("source_origin").HasMaxLength(PersistenceValue.CodeLength).IsRequired();
        builder.Property(item => item.SourceContentId).HasColumnName("source_content_id");
        builder.Property(item => item.AuthoredByUserId).HasColumnName("authored_by_user_id");
        builder.Property(item => item.AuthoredAt).HasColumnName("authored_at");
        builder.Property(item => item.ConfirmedByUserId).HasColumnName("confirmed_by_user_id");
        builder.Property(item => item.ConfirmedAt).HasColumnName("confirmed_at");
        builder.HasIndex(item => new { item.MinuteVersionId, item.Name }).IsUnique().HasDatabaseName("ux_minute_fields_version_name");
        builder.HasIndex(item => item.SourceContentId).HasDatabaseName("ix_minute_fields_source_content_id");
        builder.HasOne<MeetingContent>()
            .WithMany()
            .HasForeignKey(item => new { item.SourceContentId, item.MeetingId })
            .HasPrincipalKey(item => new { item.Id, item.MeetingId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_fields_meeting_contents_source_meeting");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.AuthoredByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_fields_admin_users_authored_by_user_id");
        builder.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ConfirmedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_minute_fields_admin_users_confirmed_by_user_id");
    }
}

\n