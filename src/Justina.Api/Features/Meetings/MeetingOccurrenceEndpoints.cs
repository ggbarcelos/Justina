using Justina.Api.Features.Access;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Meetings;

public static class MeetingOccurrenceEndpoints
{
    public static IEndpointRouteBuilder MapMeetingOccurrenceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup(ApiDefaults.ApiV1Prefix).WithTags("Meetings")
            .MapPost("/attendances/{attendanceId:guid}/meeting/occurrence", RecordAsync)
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        return endpoints;
    }

    private static async Task<IResult> RecordAsync(
        Guid attendanceId,
        HttpContext context,
        [FromBody] RecordMeetingOccurrenceRequest request,
        [FromServices] JustinaDbContext dbContext,
        [FromServices] ResourceAuthorization resourceAuthorization,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || request.ExpectedVersion <= 0
            || request.EvidenceReference is not null
                && (string.IsNullOrWhiteSpace(request.EvidenceReference) || request.EvidenceReference.Trim().Length > 2048))
        {
            return Results.BadRequest(new { code = "invalid_occurrence_request" });
        }

        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession actor)
        {
            return Results.Unauthorized();
        }

        // The meeting is read only to identify the action/resource check. All response data is
        // returned only after the normal attendance-scoped meeting permission succeeds.
        var meeting = await dbContext.Meetings.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId, cancellationToken)
            .ConfigureAwait(false);
        if (meeting is null)
        {
            return Results.NotFound();
        }

        var authorization = await resourceAuthorization.AuthorizeAsync(
            context,
            new ResourceAuthorizationTarget(
                attendanceId,
                JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords,
                JustinaAdministrationCatalog.ResourceKeys.Meeting,
                meeting.Id),
            cancellationToken).ConfigureAwait(false);
        var authorizationResult = ResourceAuthorization.ToHttpResult(authorization);
        if (authorizationResult is not null)
        {
            return authorizationResult;
        }

        if (request.ExpectedVersion != meeting.Revision)
        {
            return Results.Conflict(new { code = "meeting_revision_conflict", currentVersion = meeting.Revision });
        }

        if (!request.Occurred)
        {
            return Results.Ok(new
            {
                meetingId = meeting.Id,
                occurred = false,
                occurrenceState = "not_occurred",
                version = meeting.Revision
            });
        }

        var existing = await dbContext.MeetingOccurrences.AsNoTracking()
            .SingleOrDefaultAsync(item => item.MeetingId == meeting.Id, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return Results.Ok(ToResponse(existing));
        }

        var now = timeProvider.GetUtcNow();
        dbContext.MeetingOccurrences.Add(new MeetingOccurrence(
            Guid.NewGuid(),
            meeting.Id,
            now,
            actor.User.AdminUserId,
            now,
            "manual",
            request.EvidenceReference));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            dbContext.ChangeTracker.Clear();
            var winner = await dbContext.MeetingOccurrences.AsNoTracking()
                .SingleOrDefaultAsync(item => item.MeetingId == meeting.Id, cancellationToken)
                .ConfigureAwait(false);
            if (winner is not null)
            {
                return Results.Ok(ToResponse(winner));
            }

            return Results.Conflict(new { code = "meeting_occurrence_conflict" });
        }

        var occurrence = await dbContext.MeetingOccurrences.AsNoTracking()
            .SingleAsync(item => item.MeetingId == meeting.Id, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(ToResponse(occurrence));
    }

    private static object ToResponse(MeetingOccurrence occurrence) => new
    {
        meetingId = occurrence.MeetingId,
        occurred = true,
        occurrenceState = "occurred",
        occurrenceId = occurrence.Id,
        occurredAt = occurrence.OccurredAt,
        version = 1L
    };
}

public sealed record RecordMeetingOccurrenceRequest(
    bool Occurred,
    long ExpectedVersion,
    string? EvidenceReference = null);
