using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Microsoft365;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Scheduling;

internal static class GetScheduleOptions
{
    public static async Task<IResult> HandleAsync(Guid attendanceId, DateTimeOffset start, DateTimeOffset end, string timeZone,
        int durationMinutes, HttpContext context, ResourceAuthorization authorization, IConfiguration config,
        [FromServices] JustinaDbContext db, IGraphCalendarAdapter graph, CancellationToken ct)
    {
        if (attendanceId == Guid.Empty) return Results.NotFound();
        var access = await authorization.AuthorizeAsync(context, new(attendanceId, JustinaAdministrationCatalog.ActionKeys.ConsultMeeting, "meeting", attendanceId), ct);
        if (access != ResourceAuthorizationOutcome.Allowed) return access switch
        {
            ResourceAuthorizationOutcome.Unauthenticated => Results.Unauthorized(),
            ResourceAuthorizationOutcome.Forbidden => Results.Forbid(),
            _ => Results.NotFound()
        };
        if (end <= start || end - start > TimeSpan.FromDays(30) || durationMinutes is < 5 or > 1440 ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _)) return Results.BadRequest();
        if (!await db.Attendances.AnyAsync(a => a.Id == attendanceId, ct)) return Results.NotFound();
        var mailbox = config["Scheduling:OrganizerMailbox"]?.Trim().ToLowerInvariant();
        var tenant = config["Scheduling:TenantId"];
        if (string.IsNullOrEmpty(mailbox) || string.IsNullOrEmpty(tenant)) return Results.StatusCode(503);
        try
        {
            var info = await graph.GetScheduleAsync(mailbox, start, end, durationMinutes, ct);
            var schedule = info.Schedules.SingleOrDefault(s => string.Equals(s.ScheduleId, mailbox, StringComparison.OrdinalIgnoreCase));
            if (schedule?.Error != null || string.IsNullOrEmpty(schedule?.AvailabilityView)) return Results.StatusCode(503);
            var events = await graph.ListCalendarViewAsync(mailbox, start, end, ct);
            var busy = await db.MeetingReservations.Where(r => r.OrganizerTenantId == tenant && r.OrganizerMailbox == mailbox &&
                r.State == MeetingReservationStates.Active && r.StartAt < end && start < r.EndAt)
                .Select(r => new CalendarAvailability.Interval(r.StartAt, r.EndAt)).ToListAsync(ct);
            foreach (var entry in events.Where(e => !e.IsCancelled))
            {
                if (!DateTimeOffset.TryParse(entry.Start?.DateTime, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var from) ||
                    !DateTimeOffset.TryParse(entry.End?.DateTime, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var to) || from >= to) return Results.StatusCode(503);
                busy.Add(new(from, to));
            }
            var options = new List<CalendarAvailability.Interval>();
            int index = 0;
            for (var slot = start; end - slot >= TimeSpan.FromMinutes(durationMinutes); slot = slot.AddMinutes(durationMinutes), index++)
            {
                if (index >= schedule.AvailabilityView.Length) return Results.StatusCode(503);
                var finish = slot.AddMinutes(durationMinutes);
                if (schedule.AvailabilityView[index] == '0' && !busy.Any(b => b.Start < finish && slot < b.End))
                    options.Add(new(slot, finish));
            }
            return Results.Ok(new { timeZone, options });
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested) { return Results.StatusCode(503); }
    }
}
