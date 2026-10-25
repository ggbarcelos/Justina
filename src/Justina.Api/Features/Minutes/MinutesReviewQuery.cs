using Justina.Api.Features.Access;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Minutes;

/// <summary>Read the persisted, attendance-scoped minutes snapshot for the internal review screen.</summary>
public sealed class MinutesReviewQueryHandler(
    JustinaDbContext dbContext,
    ResourceAuthorization resourceAuthorization)
{
    public async Task<IResult> GetReviewAsync(
        HttpContext context,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (attendanceId == Guid.Empty)
        {
            return Results.BadRequest();
        }

        // Do not let the partner host use the internal minutes review contract. This check runs
        // before even looking up whether the attendance has a meeting.
        if (context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession)
        {
            return Results.NotFound();
        }

        var meetingId = await dbContext.Meetings.AsNoTracking()
            .Where(item => item.AttendanceId == attendanceId)
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (meetingId is null)
        {
            return Results.NotFound();
        }

        var authorization = await resourceAuthorization.AuthorizeAsync(
            context,
            new ResourceAuthorizationTarget(
                attendanceId,
                JustinaAdministrationCatalog.ActionKeys.ConsultMeeting,
                JustinaAdministrationCatalog.ResourceKeys.Meeting,
                meetingId.Value),
            cancellationToken).ConfigureAwait(false);
        var authorizationResult = ResourceAuthorization.ToHttpResult(authorization);
        if (authorizationResult is not null)
        {
            return authorizationResult;
        }

        var minute = await dbContext.Minutes.AsNoTracking()
            .Include(item => item.Versions)
            .ThenInclude(item => item.Fields)
            .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId && item.MeetingId == meetingId.Value,
                cancellationToken)
            .ConfigureAwait(false);

        if (minute is null)
        {
            return Results.Ok(new MinutesReviewResponse(
                attendanceId,
                meetingId.Value,
                HasMinutes: false,
                Version: 0,
                State: "empty",
                Fields: []));
        }

        var current = minute.Versions.SingleOrDefault(version => version.Number == minute.CurrentVersion);
        if (current is null)
        {
            return Results.Conflict(new { code = "minutes_review_unavailable" });
        }

        return Results.Ok(new MinutesReviewResponse(
            attendanceId,
            meetingId.Value,
            HasMinutes: true,
            Version: current.Number,
            State: current.State,
            Fields: current.Fields
                .OrderBy(field => field.Name, StringComparer.OrdinalIgnoreCase)
                .Select(field => new MinutesReviewFieldResponse(
                    field.Name,
                    field.Value,
                    field.State,
                    field.SourceOrigin,
                    field.SourceContentId,
                    field.AuthoredAt,
                    field.ConfirmedAt))
                .ToArray()));
    }
}

public sealed record MinutesReviewResponse(
    Guid AttendanceId,
    Guid MeetingId,
    bool HasMinutes,
    int Version,
    string State,
    IReadOnlyList<MinutesReviewFieldResponse> Fields);

public sealed record MinutesReviewFieldResponse(
    string Name,
    string? Value,
    string State,
    string SourceOrigin,
    Guid? SourceContentId,
    DateTimeOffset AuthoredAt,
    DateTimeOffset? ConfirmedAt);
