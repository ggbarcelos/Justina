using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc;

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
        Guid attendanceId, HttpContext context, [FromBody] RecordMeetingOccurrenceRequest request,
        [FromServices] RecordMeetingOccurrenceHandler handler, [FromServices] ResourceAuthorization resourceAuthorization,
        [FromServices] SessionValidator sessionValidator, CancellationToken ct)
    {
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession actor)
            return Results.Unauthorized();

        async Task<ResourceAuthorizationOutcome> Authorize(Guid meetingId, bool refresh, CancellationToken token)
        {
            if (refresh)
            {
                var current = await sessionValidator.ValidateAsync(context, token);
                if (current is null || current.User.Id != actor.User.Id || current.User.AdminUserId != actor.User.AdminUserId || current.Session.Id != actor.Session.Id)
                    return ResourceAuthorizationOutcome.Unauthenticated;
                context.Items[SessionValidator.ValidatedSessionItemKey] = current;
            }
            return await resourceAuthorization.AuthorizeAsync(context,
                new ResourceAuthorizationTarget(attendanceId, JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords,
                    JustinaAdministrationCatalog.ResourceKeys.Meeting, meetingId), token);
        }

        var result = await handler.ExecuteAsync(attendanceId, request, actor.User.Id,
            actor.User.AdminUserId, actor.Session.Id, Authorize, ct);
        return result.Decision switch
        {
            OccurrenceDecision.Invalid => Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid occurrence request", extensions: new Dictionary<string, object?> { ["code"] = "invalid_occurrence_request" }),
            OccurrenceDecision.Unauthorized => Results.Unauthorized(),
            OccurrenceDecision.Forbidden => Results.Forbid(),
            OccurrenceDecision.NotFound => Results.NotFound(),
            OccurrenceDecision.Conflict => Results.Conflict(new { code = "meeting_revision_conflict", currentVersion = result.Version }),
            OccurrenceDecision.NotOccurred => Results.Ok(new { meetingId = result.MeetingId, occurred = false, occurrenceState = "not_occurred", version = result.Version }),
            OccurrenceDecision.Existing => Results.Ok(new { meetingId = result.MeetingId, occurred = true, occurrenceState = "occurred", occurrenceId = result.Occurrence!.Id, occurredAt = result.Occurrence.OccurredAt, version = result.Version }),
            _ => throw new InvalidOperationException("Unexpected occurrence decision.")
        };
    }

}

public sealed record RecordMeetingOccurrenceRequest(
    bool Occurred,
    long ExpectedVersion,
    string? EvidenceReference = null);
