using Justina.Api.Features.Access;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Scheduling;

internal static class MeetingAdmission
{
    internal sealed record Command(DateTimeOffset Start, DateTimeOffset End, string TimeZone, string[] Participants, long ExpectedVersion);

    internal static async Task<IResult> HandleAsync(Guid attendanceId, Command command, HttpContext context,
        [FromServices] JustinaDbContext db, ResourceAuthorization authorization, IConfiguration configuration,
        TimeProvider clock, CancellationToken ct)
    {
        if (attendanceId == Guid.Empty) return Results.NotFound();
        var create = HttpMethods.IsPost(context.Request.Method);
        var action = create ? SchedulingOperationActions.CreateMeeting : SchedulingOperationActions.RescheduleMeeting;
        var access = await authorization.AuthorizeAsync(context, new(attendanceId, create ? JustinaAdministrationCatalog.ActionKeys.ConfirmMeeting : JustinaAdministrationCatalog.ActionKeys.RescheduleMeeting, "meeting", attendanceId), ct);
        if (access != ResourceAuthorizationOutcome.Allowed) return access switch
        {
            ResourceAuthorizationOutcome.Forbidden => Results.Forbid(),
            ResourceAuthorizationOutcome.Unauthenticated => Results.Unauthorized(),
            _ => Results.NotFound()
        };
        var keys = context.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || keys[0]?.Trim() is not { Length: > 0 and <= 256 } key || key.Any(char.IsControl)
            || command.Start >= command.End || command.ExpectedVersion < 1 || string.IsNullOrWhiteSpace(command.TimeZone)
            || command.TimeZone.Length > 128 || !TimeZoneInfo.TryFindSystemTimeZoneById(command.TimeZone, out _)
            || command.Participants is not { Length: > 0 and <= 100 }
            || command.Participants.Any(p => !MailAddress.TryCreate(p, out var address) || address.Address != p || p.Length > 320))
            return Results.BadRequest();
        var tenant = configuration["Scheduling:TenantId"]?.Trim();
        var mailbox = configuration["Scheduling:OrganizerMailbox"]?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(tenant) || tenant.Length > 128 || !MailAddress.TryCreate(mailbox, out _))
            return Results.StatusCode(503);
        var actor = ((ValidatedSession)context.Items[SessionValidator.ValidatedSessionItemKey]!).User;
        var participants = command.Participants.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { start = command.Start.UtcDateTime, end = command.End.UtcDateTime, command.TimeZone, participants, command.ExpectedVersion })));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO justina.organizer_schedules (id,tenant_id,organizer_mailbox,created_at) VALUES ({Guid.NewGuid()},{tenant},{mailbox},{now}) ON CONFLICT (tenant_id,organizer_mailbox) DO NOTHING", ct);
        var organizer = await db.OrganizerSchedules.FromSql(
            $"SELECT * FROM justina.organizer_schedules WHERE tenant_id={tenant} AND organizer_mailbox={mailbox} FOR UPDATE").SingleAsync(ct);
        var existing = await db.SchedulingOperations.SingleOrDefaultAsync(o => o.AttendanceId == attendanceId && o.Action == action && o.IdempotencyKey == key, ct);
        if (existing != null)
            return existing.PayloadHash == hash ? Reply(existing) : Results.Conflict();
        var attendance = await db.Attendances.FromSql(
            $"SELECT * FROM justina.attendances WHERE id={attendanceId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (attendance == null) return Results.NotFound();
        if (attendance.Revision != command.ExpectedVersion) return Results.Conflict();
        var meeting = await db.Meetings.SingleOrDefaultAsync(m => m.AttendanceId == attendanceId, ct);
        if (create != (meeting == null)) return Results.Conflict();
        if (meeting != null && await db.SchedulingOperations.AnyAsync(o => o.MeetingId == meeting.Id &&
            (o.State == "pending" || o.State == "processing" || o.State == "reconciling"), ct)) return Results.Conflict();
        var meetingId = meeting?.Id ?? Guid.NewGuid();
        if (await db.MeetingReservations.AnyAsync(r => r.OrganizerScheduleId == organizer.Id && r.MeetingId != meetingId &&
            r.State == MeetingReservationStates.Active && r.StartAt < command.End && command.Start < r.EndAt, ct)) return Results.Conflict();
        MeetingRevisionEntity revision;
        if (meeting == null)
        {
            meeting = new MeetingEntity(meetingId, attendanceId, actor.AdminUserId, tenant, mailbox!, command.Start, command.End, command.TimeZone, now);
            db.Meetings.Add(meeting);
            revision = meeting.Revisions.Single();
        }
        else revision = meeting.RequestReschedule(command.Start, command.End, command.TimeZone, actor.AdminUserId, now);
        foreach (var email in participants) revision.AddParticipant(null, email);
        var operation = new SchedulingOperationEntity(Guid.NewGuid(), attendanceId, meetingId, actor.Id,
            create ? SchedulingOperationTypes.CreateMeeting : SchedulingOperationTypes.RescheduleMeeting,
            action, hash, key, Guid.NewGuid().ToString("N"), meeting.GraphMarker, now);
        db.SchedulingOperations.Add(operation);
        db.MeetingReservations.Add(new(Guid.NewGuid(), organizer.Id, meetingId, operation.Id, tenant, mailbox!,
            command.Start, command.End, MeetingReservationKinds.Proposed, revision.Revision, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Reply(operation);
    }

    private static IResult Reply(SchedulingOperationEntity operation)
    {
        var body = new { operationId = operation.Id, operation.State, operation.ReasonCode };
        var location = $"/api/v1/attendances/{operation.AttendanceId:D}/meeting/operations/{operation.Id:D}";
        return SchedulingOperationStates.IsActive(operation.State) ? Results.Accepted(location, body) : Results.Ok(body);
    }
}
