using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Infrastructure.Persistence;

/// <summary>Immutable business history containing references and technical state codes, never legal content.</summary>
public sealed class AttendanceEvent
{
    private AttendanceEvent()
    {
    }

    public AttendanceEvent(
        Guid attendanceId,
        Guid actorUserId,
        string action,
        string resourceType,
        Guid resourceId,
        long resourceVersion,
        DateTimeOffset occurredAt,
        string? previousState = null,
        string? newState = null)
    {
        Id = Guid.NewGuid();
        AttendanceId = PersistenceValue.RequiredId(attendanceId, nameof(attendanceId));
        ActorUserId = PersistenceValue.RequiredId(actorUserId, nameof(actorUserId));
        Action = PersistenceValue.TechnicalCode(action, nameof(action));
        ResourceType = PersistenceValue.TechnicalCode(resourceType, nameof(resourceType));
        ResourceId = PersistenceValue.RequiredId(resourceId, nameof(resourceId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resourceVersion);
        ResourceVersion = resourceVersion;
        OccurredAt = occurredAt.ToUniversalTime();
        PreviousState = previousState is null ? null : PersistenceValue.TechnicalCode(previousState, nameof(previousState));
        NewState = newState is null ? null : PersistenceValue.TechnicalCode(newState, nameof(newState));
    }

    public Guid Id { get; private set; }
    public Guid AttendanceId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string ResourceType { get; private set; } = string.Empty;
    public Guid ResourceId { get; private set; }
    public long ResourceVersion { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public string? PreviousState { get; private set; }
    public string? NewState { get; private set; }
}

internal sealed class AttendanceEventConfiguration : IEntityTypeConfiguration<AttendanceEvent>
{
    public void Configure(EntityTypeBuilder<AttendanceEvent> builder)
    {
        builder.ToTable("attendance_events", table =>
        {
            table.HasCheckConstraint("ck_attendance_events_version", "resource_version > 0");
            table.HasCheckConstraint("ck_attendance_events_codes",
                "action ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND resource_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                "AND (previous_state IS NULL OR previous_state ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$') " +
                "AND (new_state IS NULL OR new_state ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
        });
        builder.HasKey(item => item.Id).HasName("pk_attendance_events");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceId).HasColumnName("attendance_id");
        builder.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(item => item.Action).HasColumnName("action").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.ResourceType).HasColumnName("resource_type").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.ResourceId).HasColumnName("resource_id");
        builder.Property(item => item.ResourceVersion).HasColumnName("resource_version");
        builder.Property(item => item.OccurredAt).HasColumnName("occurred_at");
        builder.Property(item => item.PreviousState).HasColumnName("previous_state").HasMaxLength(PersistenceValue.CodeLength);
        builder.Property(item => item.NewState).HasColumnName("new_state").HasMaxLength(PersistenceValue.CodeLength);
        builder.HasIndex(item => new { item.AttendanceId, item.OccurredAt, item.Id })
            .HasDatabaseName("ix_attendance_events_history");
    }
}

internal static class PersistenceValue
{
    internal const int CodeLength = 100;

    internal static Guid RequiredId(Guid value, string parameterName)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("An opaque, non-empty reference is required.", parameterName);
        }

        return value;
    }

    internal static string TechnicalCode(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > CodeLength
            || !char.IsAsciiLetterOrDigit(value[0])
            || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '.' and not '_' and not ':' and not '-'))
        {
            throw new ArgumentException("Use a bounded technical code, without free text or sensitive content.", parameterName);
        }

        return value;
    }
}
