using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Justina.UnitTests.Scheduling;

public sealed class SchedulingCoordinationPersistenceTests
{
    [Fact]
    public void Organizer_schedule_normalizes_mailbox_and_uses_tenant_mailbox_identity_without_partner()
    {
        var schedule = new OrganizerSchedule(
            Guid.NewGuid(),
            "tenant-123",
            "  Organizer@Example.COM ",
            Utc(2040, 5, 12, 14, 0));

        Assert.Equal("organizer@example.com", schedule.OrganizerMailbox);
        Assert.Equal(TimeSpan.Zero, schedule.CreatedAt.Offset);
        Assert.Null(typeof(OrganizerSchedule).GetProperty("PartnerId"));

        var entity = RequireEntity("OrganizerSchedule");
        Assert.Contains(entity.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).ToHashSet().SetEquals(["TenantId", "OrganizerMailbox"]));
    }

    [Fact]
    public void Reservation_requires_a_positive_utc_half_open_interval_and_release_does_not_depend_on_lease()
    {
        var start = new DateTimeOffset(2040, 5, 12, 10, 0, 0, TimeSpan.FromHours(-4));
        var end = start.AddHours(1);
        var reservation = new MeetingReservationEntity(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "tenant-123", "organizer@example.com", start, end,
            MeetingReservationKinds.Proposed, 1, start);

        Assert.Equal(start.ToUniversalTime(), reservation.StartAt);
        Assert.Equal(end.ToUniversalTime(), reservation.EndAt);
        Assert.Equal(MeetingReservationStates.Active, reservation.State);
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeetingReservationEntity(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "tenant-123", "organizer@example.com", start, start,
            MeetingReservationKinds.Proposed, 1, start));

        reservation.Release(start.AddMinutes(1));
        Assert.Equal(MeetingReservationStates.Released, reservation.State);
        Assert.Equal(start.AddMinutes(1).ToUniversalTime(), reservation.ReleasedAt);
    }

    [Fact]
    public void Scheduling_operation_requires_sha256_hash_and_persists_idempotency_and_lease_fencing_fields()
    {
        var operation = new SchedulingOperationEntity(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            SchedulingOperationTypes.CreateMeeting, SchedulingOperationActions.CreateMeeting,
            new string('A', 64), "request-key", Guid.NewGuid().ToString("N"), "meeting-marker",
            Utc(2040, 5, 12, 14, 0));

        Assert.Equal(new string('a', 64), operation.PayloadHash);
        Assert.Equal(SchedulingOperationStates.Pending, operation.State);
        Assert.Equal(1, operation.Generation);
        Assert.Equal(0, operation.AttemptCount);
        Assert.Null(operation.LeaseExpiresAt);
        Assert.Throws<ArgumentException>(() => new SchedulingOperationEntity(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            SchedulingOperationTypes.CreateMeeting, SchedulingOperationActions.CreateMeeting,
            "not-a-hash", "request-key", Guid.NewGuid().ToString("N"), "meeting-marker",
            Utc(2040, 5, 12, 14, 0)));
        Assert.Throws<ArgumentException>(() => new SchedulingOperationEntity(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            SchedulingOperationTypes.CreateMeeting, SchedulingOperationActions.RescheduleMeeting,
            new string('a', 64), "request-key", Guid.NewGuid().ToString("N"), "meeting-marker",
            Utc(2040, 5, 12, 14, 0)));
    }

    [Fact]
    public void Persistence_enforces_scoped_idempotency_single_active_mutation_and_restrictive_references()
    {
        using var context = CreateContext();
        var designTimeModel = context.GetService<IDesignTimeModel>().Model;
        var operation = designTimeModel.FindEntityType(typeof(SchedulingOperationEntity))!;
        Assert.Contains(operation.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).ToHashSet().SetEquals(
                ["AttendanceId", "Action", "IdempotencyKey"]));
        Assert.Contains(operation.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["MeetingId"])
            && index.GetFilter() == "state IN ('pending', 'processing', 'reconciling')");
        Assert.All(operation.GetForeignKeys(), foreignKey => Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior));

        var reservation = designTimeModel.FindEntityType(typeof(MeetingReservationEntity))!;
        Assert.Contains(reservation.GetCheckConstraints(), constraint => constraint.Name == "ck_meeting_reservations_interval");
        Assert.Contains(reservation.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["MeetingId", "Kind"])
            && index.GetFilter() == "state = 'active'");
        Assert.All(reservation.GetForeignKeys(), foreignKey => Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior));
        Assert.Contains(reservation.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(OrganizerSchedule)
            && foreignKey.Properties.Select(property => property.Name)
                .SequenceEqual(["OrganizerScheduleId", "OrganizerTenantId", "OrganizerMailbox"])
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name)
                .SequenceEqual(["Id", "TenantId", "OrganizerMailbox"]));
        Assert.Contains(reservation.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(MeetingEntity)
            && foreignKey.Properties.Select(property => property.Name)
                .SequenceEqual(["MeetingId", "OrganizerTenantId", "OrganizerMailbox"])
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name)
                .SequenceEqual(["Id", "OrganizerTenantId", "OrganizerMailbox"]));
        Assert.Contains(reservation.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(SchedulingOperationEntity)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(["SchedulingOperationId", "MeetingId"])
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(["Id", "MeetingId"]));

        Assert.Contains(operation.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(MeetingEntity)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(["MeetingId", "AttendanceId"])
            && foreignKey.PrincipalKey.Properties.Select(property => property.Name).SequenceEqual(["Id", "AttendanceId"]));
        Assert.Contains(operation.GetCheckConstraints(), constraint => constraint.Name == "ck_scheduling_operations_codes"
            && constraint.Sql.Contains("type = 'create' AND action = 'meeting.create'", StringComparison.Ordinal)
            && constraint.Sql.Contains("type = 'reschedule' AND action = 'meeting.reschedule'", StringComparison.Ordinal));
    }

    private static JustinaDbContext CreateContext()
    {
        return new JustinaDbContext(new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql("Host=localhost;Database=justina_model_only;Username=justina;Password=unused")
            .Options);
    }

    private static IEntityType RequireEntity(string simpleName)
    {
        using var context = CreateContext();
        var entity = context.Model.GetEntityTypes().SingleOrDefault(type => type.ClrType.Name == simpleName);
        Assert.True(entity is not null, $"Expected scheduling persistence type {simpleName} in the EF model.");
        return entity!;
    }

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
