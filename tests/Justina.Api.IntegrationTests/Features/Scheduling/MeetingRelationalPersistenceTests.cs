using Justina.Api.Features.Leads;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Justina.Api.IntegrationTests.Features.Scheduling;

[Collection(AuthApiTestCollection.Name)]
public sealed class MeetingRelationalPersistenceTests
{
    [Fact]
    public async Task Meeting_snapshots_and_coordination_round_trip_and_database_enforces_scope()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database.");
        await factory.MigrateAsync(ct);
        var user = await factory.CreateUserAsync(true, ct);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, ct);
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = new DateTimeOffset(2040, 5, 12, 14, 0, 0, TimeSpan.Zero);
            var leadId = Guid.NewGuid();
            var attendanceId = Guid.NewGuid();
            db.Leads.Add(new LeadEntity(leadId, partnerId, user.AdminUserId, "Test", "contact", "test@example.test", "reason", "internal", now));
            db.Attendances.Add(new AttendanceEntity(attendanceId, leadId, partnerId, user.AdminUserId, null, now));
            await db.SaveChangesAsync(ct);

            var meeting = new MeetingEntity(Guid.NewGuid(), attendanceId, user.AdminUserId, "tenant-test", "organizer@example.test", now.AddHours(2), now.AddHours(3), "UTC", now);
            meeting.Revisions.Single().AddParticipant("First", "first@example.test");
            db.Meetings.Add(meeting);
            await db.SaveChangesAsync(ct);
            var originalTransactionId = meeting.GraphTransactionId;
            Assert.Null(meeting.GraphEventId);
            meeting.MarkConfirmationPending(now.AddMinutes(1));
            meeting.ConfirmVerified(now.AddHours(2), now.AddHours(3), "UTC", "event-id", "change-key", "https://teams.example.test/join", now.AddMinutes(2));
            var revision = meeting.RequestReschedule(now.AddDays(1), now.AddDays(1).AddHours(1), "America/Sao_Paulo", user.AdminUserId, now.AddMinutes(3));
            revision.AddParticipant("Second", "SECOND@example.test");
            var schedule = new OrganizerSchedule(Guid.NewGuid(), "tenant-test", "organizer@example.test", now);
            var operation = new SchedulingOperationEntity(Guid.NewGuid(), attendanceId, meeting.Id, user.Id,
                SchedulingOperationTypes.RescheduleMeeting, SchedulingOperationActions.RescheduleMeeting,
                new string('a', 64), "key-1", originalTransactionId, meeting.GraphMarker, now);
            var current = new MeetingReservationEntity(Guid.NewGuid(), schedule.Id, meeting.Id, operation.Id, schedule.TenantId, schedule.OrganizerMailbox, now.AddHours(2), now.AddHours(3), MeetingReservationKinds.Current, 1, now);
            var proposed = new MeetingReservationEntity(Guid.NewGuid(), schedule.Id, meeting.Id, operation.Id, schedule.TenantId, schedule.OrganizerMailbox, now.AddDays(1), now.AddDays(1).AddHours(1), MeetingReservationKinds.Proposed, 2, now);
            db.OrganizerSchedules.Add(schedule);
            db.SchedulingOperations.Add(operation);
            db.MeetingReservations.AddRange(current, proposed);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            var loaded = await db.Meetings.AsNoTracking().Include(m => m.Revisions).ThenInclude(r => r.Participants).SingleAsync(m => m.Id == meeting.Id, ct);
            Assert.Equal(originalTransactionId, loaded.GraphTransactionId);
            Assert.Equal(meeting.Id.ToString("N"), loaded.GraphMarker);
            Assert.Equal("event-id", loaded.GraphEventId);
            Assert.Equal("change-key", loaded.GraphChangeKey);
            Assert.Equal("https://teams.example.test/join", loaded.TeamsJoinUrl);
            Assert.Equal(now.AddHours(2), loaded.ConfirmedStartAt);
            Assert.Equal(now.AddHours(3), loaded.ConfirmedEndAt);
            Assert.Equal(now.AddDays(1), loaded.RequestedStartAt);
            Assert.Equal(now.AddDays(1).AddHours(1), loaded.RequestedEndAt);
            Assert.Equal(TimeSpan.Zero, loaded.RequestedStartAt.Offset);
            Assert.Equal("UTC", loaded.ConfirmedTimeZoneId);
            Assert.Equal("America/Sao_Paulo", loaded.RequestedTimeZoneId);
            Assert.Equal(user.AdminUserId, loaded.CreatedByUserId);
            Assert.Equal(user.AdminUserId, loaded.UpdatedByUserId);
            Assert.Equal(2, loaded.Revisions.Count);
            var snapshots = loaded.Revisions.OrderBy(r => r.Revision).ToArray();
            Assert.Equal("first@example.test", Assert.Single(snapshots[0].Participants).EmailAddress);
            Assert.Equal("second@example.test", Assert.Single(snapshots[1].Participants).EmailAddress);
            Assert.Equal(now.AddHours(2), snapshots[1].ConfirmedStartAt);
            Assert.Equal(now.AddHours(3), snapshots[1].ConfirmedEndAt);
            Assert.Equal("UTC", snapshots[1].ConfirmedTimeZoneId);
            Assert.Equal(user.AdminUserId, snapshots[1].RequestedByUserId);
            var reservations = await db.MeetingReservations.AsNoTracking().Where(r => r.MeetingId == meeting.Id).ToListAsync(ct);
            Assert.Equal(2, reservations.Count);
            Assert.All(reservations, r => { Assert.Equal(operation.Id, r.SchedulingOperationId); Assert.Equal(schedule.Id, r.OrganizerScheduleId); });
            var persistedOperation = await db.SchedulingOperations.AsNoTracking().SingleAsync(o => o.Id == operation.Id, ct);
            Assert.Equal(attendanceId, persistedOperation.AttendanceId);
            Assert.Equal(user.Id, persistedOperation.ActorUserId);
            Assert.Equal("key-1", persistedOperation.IdempotencyKey);
            Assert.Equal(new string('a', 64), persistedOperation.PayloadHash);
            Assert.Equal(1, persistedOperation.Generation);
            Assert.Null(persistedOperation.LeaseExpiresAt);

            await RejectAsync(transaction, db, $"UPDATE justina.meetings SET requested_end_at = requested_start_at WHERE id = {meeting.Id}", "ck_meetings_requested_interval", ct);
            await RejectAsync(transaction, db, $"UPDATE justina.meeting_reservations SET end_at = start_at WHERE id = {current.Id}", "ck_meeting_reservations_interval", ct);
            await RejectAsync(transaction, db, $"UPDATE justina.meeting_reservations SET organizer_tenant_id = {"x"} WHERE id = {current.Id}", "fk_meeting_reservations_organizer_schedules_schedule_id", ct, allowAlternateScopeConstraint: true);
            await RejectAsync(transaction, db, $"UPDATE justina.meeting_reservations SET scheduling_operation_id = {Guid.NewGuid()} WHERE id = {current.Id}", "fk_meeting_reservations_scheduling_operations_operation_id", ct);
            await RejectAsync(transaction, db, $"UPDATE justina.scheduling_operations SET attendance_id = {Guid.NewGuid()} WHERE id = {operation.Id}", "fk_scheduling_operations_meetings_business_scope", ct);
            await RejectAsync(transaction, db, $"UPDATE justina.scheduling_operations SET state = {"processing"} WHERE id = {operation.Id}", "ck_scheduling_operations_lease", ct);
            await RejectAsync(transaction, db, $"UPDATE justina.scheduling_operations SET payload_hash = {"invalid"} WHERE id = {operation.Id}", "ck_scheduling_operations_hash", ct);
            await RejectAsync(transaction, db, $"UPDATE justina.scheduling_operations SET action = {"meeting.create"} WHERE id = {operation.Id}", "ck_scheduling_operations_codes", ct);
            await RejectAsync(transaction, db, $"INSERT INTO justina.scheduling_operations (id, attendance_id, meeting_id, actor_user_id, type, action, payload_hash, idempotency_key, graph_transaction_id, graph_marker, state, generation, attempt_count, created_at, updated_at) SELECT {Guid.NewGuid()}, attendance_id, meeting_id, actor_user_id, type, action, payload_hash, {"other-key"}, graph_transaction_id, graph_marker, state, generation, attempt_count, created_at, updated_at FROM justina.scheduling_operations WHERE id = {operation.Id}", "ux_scheduling_operations_active_meeting", ct);
            await RejectAsync(transaction, db, $"INSERT INTO justina.scheduling_operations (id, attendance_id, meeting_id, actor_user_id, type, action, payload_hash, idempotency_key, graph_transaction_id, graph_marker, state, generation, attempt_count, created_at, updated_at) SELECT {Guid.NewGuid()}, attendance_id, meeting_id, actor_user_id, type, action, payload_hash, idempotency_key, graph_transaction_id, graph_marker, {"succeeded"}, generation, attempt_count, created_at, updated_at FROM justina.scheduling_operations WHERE id = {operation.Id}", "ux_scheduling_operations_attendance_action_idempotency", ct);
            await transaction.RollbackAsync(ct);
        }
        finally
        {
            await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId, ct);
            await factory.DeleteUserAsync(user.Id, ct);
        }
    }

    private static async Task RejectAsync(IDbContextTransaction tx, JustinaDbContext db, FormattableString sql, string constraint, CancellationToken ct, bool allowAlternateScopeConstraint = false)
    {
        await tx.CreateSavepointAsync("before_invalid", ct);
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(sql, ct));
        Assert.True(error.ConstraintName == constraint || (allowAlternateScopeConstraint && error.ConstraintName == "fk_meeting_reservations_meetings_meeting_id"), $"Unexpected constraint: {error.ConstraintName}");
        await tx.RollbackToSavepointAsync("before_invalid", ct);
    }
}
