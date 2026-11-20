using Justina.Api.Features.Minutes;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Persistence.Meetings;
using Justina.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Meetings;

public enum OccurrenceDecision { Invalid, NotFound, Unauthorized, Forbidden, Conflict, NotOccurred, Existing, Create }
public sealed record OccurrenceResult(OccurrenceDecision Decision, long Version = 0, MeetingOccurrence? Occurrence = null, Guid MeetingId = default);

public static class MeetingOccurrenceRules
{
    public static bool IsValid(Guid attendanceId, long expectedVersion, string? evidence) =>
        attendanceId != Guid.Empty && expectedVersion > 0 &&
        (evidence is null || (!string.IsNullOrWhiteSpace(evidence) && evidence.Trim().Length <= 2048));

    public static OccurrenceDecision Decide(long expectedVersion, long actualVersion, bool occurred, bool exists) =>
        expectedVersion != actualVersion ? OccurrenceDecision.Conflict :
        exists ? OccurrenceDecision.Existing : occurred ? OccurrenceDecision.Create : OccurrenceDecision.NotOccurred;
}

public sealed class RecordMeetingOccurrenceHandler(JustinaDbContext db, TimeProvider clock)
{
    public async Task<OccurrenceResult> ExecuteAsync(
        Guid attendanceId, RecordMeetingOccurrenceRequest request, Guid userId, Guid adminUserId, Guid sessionId,
        Func<Guid, bool, CancellationToken, Task<ResourceAuthorizationOutcome>> authorize,
        CancellationToken ct)
    {
        if (!MeetingOccurrenceRules.IsValid(attendanceId, request.ExpectedVersion, request.EvidenceReference))
            return new(OccurrenceDecision.Invalid);
        var meetingId = await db.Meetings.AsNoTracking().Where(x => x.AttendanceId == attendanceId)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (meetingId is null) return new(OccurrenceDecision.NotFound);
        var access = await authorize(meetingId.Value, false, ct);
        if (access != ResourceAuthorizationOutcome.Allowed) return Denied(access);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var meeting = await MeetingOccurrenceLocks.LockMeetingAsync(db, meetingId.Value, ct);
        await MeetingOccurrenceLocks.LockIdentityAsync(db, userId, adminUserId, sessionId, ct);
        // Clear the request-scoped tracked Identity entity so revalidation reads committed state.
        db.ChangeTracker.Clear();
        access = await authorize(meetingId.Value, true, ct);
        if (access != ResourceAuthorizationOutcome.Allowed) return Denied(access);
        var existing = await db.MeetingOccurrences.AsNoTracking().SingleOrDefaultAsync(x => x.MeetingId == meetingId, ct);
        var decision = MeetingOccurrenceRules.Decide(request.ExpectedVersion, meeting.Revision, request.Occurred, existing is not null);
        if (decision == OccurrenceDecision.Conflict) return new(decision, meeting.Revision);
        if (decision == OccurrenceDecision.Existing) return new(decision, 1, existing, meetingId.Value);
        if (decision == OccurrenceDecision.NotOccurred) return new(decision, meeting.Revision, MeetingId: meetingId.Value);
        var now = clock.GetUtcNow();
        var occurrence = new MeetingOccurrence(Guid.NewGuid(), meetingId.Value, now, adminUserId, now, "manual", request.EvidenceReference);
        db.MeetingOccurrences.Add(occurrence);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(OccurrenceDecision.Existing, 1, occurrence, meetingId.Value);
    }

    private static OccurrenceResult Denied(ResourceAuthorizationOutcome outcome) => outcome switch
    {
        ResourceAuthorizationOutcome.Unauthenticated => new(OccurrenceDecision.Unauthorized),
        ResourceAuthorizationOutcome.NotFound => new(OccurrenceDecision.NotFound),
        _ => new(OccurrenceDecision.Forbidden)
    };
}
