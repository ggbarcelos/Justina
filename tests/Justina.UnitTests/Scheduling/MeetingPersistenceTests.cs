using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Justina.UnitTests.Scheduling;

public sealed class MeetingPersistenceTests
{
    [Fact]
    public void New_meeting_allocates_local_identity_and_separates_requested_from_unconfirmed_interval()
    {
        var localId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var localStart = new DateTimeOffset(2040, 5, 12, 10, 0, 0, TimeSpan.FromHours(-4));
        var meeting = new MeetingEntity(
            localId,
            Guid.NewGuid(),
            actorId,
            " tenant-123 ",
            " Organizer@Example.COM ",
            localStart,
            localStart.AddHours(1),
            "America/Sao_Paulo",
            localStart.AddDays(-1));

        Assert.Equal(localId, meeting.Id);
        Assert.Equal(actorId, meeting.CreatedByUserId);
        Assert.Equal(actorId, meeting.UpdatedByUserId);
        Assert.Equal("tenant-123", meeting.OrganizerTenantId);
        Assert.Equal("organizer@example.com", meeting.OrganizerMailbox);
        Assert.Equal(localStart.ToUniversalTime(), meeting.RequestedStartAt);
        Assert.Equal(localStart.AddHours(1).ToUniversalTime(), meeting.RequestedEndAt);
        Assert.Equal(TimeSpan.Zero, meeting.CreatedAt.Offset);
        Assert.Equal("America/Sao_Paulo", meeting.RequestedTimeZoneId);
        Assert.Null(meeting.ConfirmedStartAt);
        Assert.Null(meeting.ConfirmedEndAt);
        Assert.Null(meeting.GraphEventId);
        Assert.Null(meeting.TeamsJoinUrl);
        Assert.NotEqual(Guid.Empty.ToString("N"), meeting.GraphTransactionId);
        Assert.Equal(localId.ToString("N"), meeting.GraphMarker);
        Assert.Single(meeting.Revisions);
        Assert.Equal(actorId, meeting.Revisions.Single().RequestedByUserId);
    }

    [Fact]
    public void Reschedule_keeps_last_verified_interval_and_appends_authored_participant_snapshot()
    {
        var createdBy = Guid.NewGuid();
        var rescheduledBy = Guid.NewGuid();
        var now = Utc(2040, 5, 12, 14, 0);
        var meeting = CreateMeeting(createdBy, now);
        meeting.MarkConfirmationPending(now.AddMinutes(1));
        meeting.ConfirmVerified(
            now.AddHours(2),
            now.AddHours(3),
            "America/Sao_Paulo",
            "graph-event-123",
            "change-key-1",
            "https://teams.example.test/join/123",
            now.AddMinutes(2));

        var requestedStart = new DateTimeOffset(2040, 5, 13, 11, 0, 0, TimeSpan.FromHours(-4));
        var revision = meeting.RequestReschedule(
            requestedStart,
            requestedStart.AddHours(1),
            "America/Sao_Paulo",
            rescheduledBy,
            now.AddMinutes(3));
        var participant = revision.AddParticipant("  Ada Lovelace ", " ADA@example.test ");

        Assert.Equal(MeetingStates.ConfirmationPending, meeting.State);
        Assert.Equal(requestedStart.ToUniversalTime(), meeting.RequestedStartAt);
        Assert.Equal(requestedStart.AddHours(1).ToUniversalTime(), meeting.RequestedEndAt);
        Assert.Equal(now.AddHours(2), meeting.ConfirmedStartAt);
        Assert.Equal(now.AddHours(3), meeting.ConfirmedEndAt);
        Assert.Equal("graph-event-123", meeting.GraphEventId);
        Assert.Equal("change-key-1", meeting.GraphChangeKey);
        Assert.Equal("https://teams.example.test/join/123", meeting.TeamsJoinUrl);
        Assert.Equal(rescheduledBy, meeting.UpdatedByUserId);
        Assert.Equal(2, meeting.ScheduleRevision);
        Assert.Equal(4, meeting.Revision);
        Assert.Equal(2, meeting.Revisions.Count);
        Assert.Equal(now.AddHours(2), revision.ConfirmedStartAt);
        Assert.Equal(now.AddHours(3), revision.ConfirmedEndAt);
        Assert.Equal(rescheduledBy, revision.RequestedByUserId);
        Assert.Equal("ada@example.test", participant.EmailAddress);
        Assert.Equal("Ada Lovelace", participant.DisplayName);
        Assert.Equal(TimeSpan.Zero, revision.RequestedAt.Offset);
    }

    [Fact]
    public void Meeting_persistence_maps_relational_constraints_and_t106_scope_links()
    {
        using var context = CreateContext();
        var model = context.GetService<IDesignTimeModel>().Model;
        var meeting = model.FindEntityType(typeof(MeetingEntity))!;
        var revision = model.FindEntityType(typeof(MeetingRevisionEntity))!;
        var participant = model.FindEntityType(typeof(ParticipantEntity))!;

        Assert.Equal("meetings", meeting.GetTableName());
        Assert.Equal("justina", meeting.GetSchema());
        Assert.Equal("requested_start_at", meeting.FindProperty(nameof(MeetingEntity.RequestedStartAt))!.GetColumnName());
        Assert.Equal("confirmed_start_at", meeting.FindProperty(nameof(MeetingEntity.ConfirmedStartAt))!.GetColumnName());
        Assert.Equal("graph_event_id", meeting.FindProperty(nameof(MeetingEntity.GraphEventId))!.GetColumnName());
        Assert.Equal("graph_change_key", meeting.FindProperty(nameof(MeetingEntity.GraphChangeKey))!.GetColumnName());
        Assert.Equal("graph_transaction_id", meeting.FindProperty(nameof(MeetingEntity.GraphTransactionId))!.GetColumnName());
        Assert.Equal("graph_marker", meeting.FindProperty(nameof(MeetingEntity.GraphMarker))!.GetColumnName());
        Assert.Equal("teams_join_url", meeting.FindProperty(nameof(MeetingEntity.TeamsJoinUrl))!.GetColumnName());
        Assert.True(meeting.FindProperty(nameof(MeetingEntity.Revision))!.IsConcurrencyToken);
        Assert.Contains(meeting.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual([nameof(MeetingEntity.AttendanceId)]));

        Assert.Contains(revision.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(MeetingRevisionEntity.MeetingId), nameof(MeetingRevisionEntity.Revision)]));
        Assert.Contains(revision.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(MeetingEntity)
            && foreignKey.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(revision.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType.Name == "AdminUserEntity"
            && foreignKey.Properties.Single().Name == nameof(MeetingRevisionEntity.RequestedByUserId)
            && foreignKey.DeleteBehavior == DeleteBehavior.Restrict);

        Assert.Contains(participant.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(ParticipantEntity.MeetingRevisionId), nameof(ParticipantEntity.EmailAddress)]));
        Assert.Contains(participant.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(MeetingRevisionEntity)
            && foreignKey.DeleteBehavior == DeleteBehavior.Restrict);

        var reservation = model.FindEntityType(typeof(MeetingReservationEntity))!;
        Assert.Contains(reservation.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(MeetingEntity)
            && foreignKey.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(MeetingReservationEntity.MeetingId), nameof(MeetingReservationEntity.OrganizerTenantId), nameof(MeetingReservationEntity.OrganizerMailbox)])
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(MeetingEntity.Id), nameof(MeetingEntity.OrganizerTenantId), nameof(MeetingEntity.OrganizerMailbox)]));

        var operation = model.FindEntityType(typeof(SchedulingOperationEntity))!;
        Assert.Contains(operation.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(MeetingEntity)
            && foreignKey.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(SchedulingOperationEntity.MeetingId), nameof(SchedulingOperationEntity.AttendanceId)])
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(MeetingEntity.Id), nameof(MeetingEntity.AttendanceId)]));
    }

    private static MeetingEntity CreateMeeting(Guid createdBy, DateTimeOffset now) => new(
        Guid.NewGuid(), Guid.NewGuid(), createdBy, "tenant-123", "organizer@example.test",
        now, now.AddHours(1), "UTC", now);

    private static JustinaDbContext CreateContext() => new(new DbContextOptionsBuilder<JustinaDbContext>()
        .UseNpgsql("Host=localhost;Database=justina_model_only;Username=justina;Password=unused")
        .Options);

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
