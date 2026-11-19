using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Scheduling;

internal sealed class SchedulingAccessPolicy(JustinaDbContext db, UserManager<AppIdentityUser> users) : IResourceAccessPolicy
{
    public async ValueTask<ResourceAccessDecision> EvaluateAsync(ResourceAccessRequest request, CancellationToken ct)
    {
        var target = request.Target;
        if (target.ResourceType != JustinaAdministrationCatalog.ResourceKeys.Meeting ||
            target.Action is not (JustinaAdministrationCatalog.ActionKeys.ConsultMeeting or
                JustinaAdministrationCatalog.ActionKeys.ConfirmMeeting or JustinaAdministrationCatalog.ActionKeys.RescheduleMeeting))
            return ResourceAccessDecision.NotFound;
        var attendance = await db.Attendances.AsNoTracking().Where(a => a.Id == target.AttendanceId)
            .Select(a => new { a.PartnerId, a.AssignedToUserId }).SingleOrDefaultAsync(ct);
        if (attendance == null || (target.ResourceId != target.AttendanceId &&
            !await db.Meetings.AnyAsync(m => m.AttendanceId == target.AttendanceId && m.Id == target.ResourceId, ct)))
            return ResourceAccessDecision.NotFound;
        var user = await users.FindByIdAsync(request.ActorUserId.ToString());
        if (user == null) return ResourceAccessDecision.NotFound;
        if (request.Audience == PublicAudience.Partner)
        {
            var linked = await (from account in db.AdminUsers
                                join contact in db.PartnerContacts on account.PartnerContactId equals contact.Id
                                where account.Id == user.AdminUserId && contact.PartnerId == attendance.PartnerId
                                select contact.Id).AnyAsync(ct);
            return linked ? ResourceAccessDecision.Allowed : ResourceAccessDecision.NotFound;
        }
        if (request.Audience != PublicAudience.Internal) return ResourceAccessDecision.Forbidden;
        var allowed = await users.IsInRoleAsync(user, "administrator") || (attendance.AssignedToUserId == user.AdminUserId &&
            await users.IsInRoleAsync(user, InternalProfileRoles.Commercial));
        return allowed ? ResourceAccessDecision.Allowed : ResourceAccessDecision.Forbidden;
    }
}
