using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Scheduling;

public static class SchedulingEndpoints
{
    public static IEndpointRouteBuilder MapSchedulingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ApiDefaults.ApiV1Prefix + "/attendances/{attendanceId:guid}/schedule-options", GetScheduleOptions.HandleAsync)
            .RequireAuthorization().WithTags("Scheduling");
        var commands = endpoints.MapGroup(ApiDefaults.ApiV1Prefix + "/attendances/{attendanceId:guid}/meeting")
            .RequireAuthorization().WithTags("Scheduling");
        commands.MapMethods("", ["POST", "PUT"], MeetingAdmission.HandleAsync)
            .AddEndpointFilter<CsrfEndpointFilter>();
        endpoints.MapGet(ApiDefaults.ApiV1Prefix + "/attendances/{attendanceId:guid}/meeting/operations/{operationId:guid}",
            GetOperationAsync).RequireAuthorization().WithTags("Scheduling");
        return endpoints;
    }

    private static async Task<IResult> GetOperationAsync(
        HttpContext context, Guid attendanceId, Guid operationId,
        [Microsoft.AspNetCore.Mvc.FromServices] JustinaDbContext db, ResourceAuthorization authorization, CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || operationId == Guid.Empty)
        {
            return Results.NotFound();
        }

        var operation = await db.SchedulingOperations.AsNoTracking()
            .Where(item => item.Id == operationId && item.AttendanceId == attendanceId)
            .Select(item => new { item.Action, item.State, item.ReasonCode, item.MeetingId })
            .SingleOrDefaultAsync(cancellationToken);
        if (operation is null)
        {
            return Results.NotFound();
        }

        var access = await authorization.AuthorizeAsync(context,
            new ResourceAuthorizationTarget(attendanceId, JustinaAdministrationCatalog.ActionKeys.ConsultMeeting, "meeting", operation.MeetingId),
            cancellationToken);
        if (access != ResourceAuthorizationOutcome.Allowed)
        {
            return access switch
            {
                ResourceAuthorizationOutcome.Unauthenticated => Results.Unauthorized(),
                ResourceAuthorizationOutcome.Forbidden => Results.Forbid(),
                _ => Results.NotFound()
            };
        }

        var result = await (
            from reservation in db.MeetingReservations
            join meeting in db.Meetings on reservation.MeetingId equals meeting.Id
            where reservation.SchedulingOperationId == operationId && meeting.AttendanceId == attendanceId
            select new
            {
                operationId,
                operation.State,
                operation.ReasonCode,
                requestedInterval = new { start = reservation.StartAt, end = reservation.EndAt },
                confirmedMeeting = meeting.ConfirmedAt == null ? null : new
                {
                    start = meeting.ConfirmedStartAt, end = meeting.ConfirmedEndAt, meeting.TeamsJoinUrl
                }
            }).SingleOrDefaultAsync(cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }
}
