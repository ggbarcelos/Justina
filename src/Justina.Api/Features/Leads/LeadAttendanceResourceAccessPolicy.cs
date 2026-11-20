using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Leads;

/// <summary>Rechecks current CRM visibility before a generic attendance push is delivered.</summary>
public sealed class LeadAttendanceResourceAccessPolicy(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    IAssignmentAuthorizationPolicy assignmentAuthorizationPolicy) : IResourceAccessPolicy
{
    public async ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken)
    {
        var target = request.Target;
        if (request.Audience != PublicAudience.Internal
            || target.ResourceType != "attendance"
            || target.AttendanceId != target.ResourceId
            || target.Action != "read")
        {
            return ResourceAccessDecision.NotFound;
        }

        var attendanceExists = await dbContext.Attendances.AsNoTracking()
            .AnyAsync(item => item.Id == target.AttendanceId && !item.IsDeleted, cancellationToken)
            .ConfigureAwait(false);
        if (!attendanceExists) return ResourceAccessDecision.NotFound;

        var identityUser = await dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == request.ActorUserId, cancellationToken)
            .ConfigureAwait(false);
        if (identityUser is null || identityUser.AdminUserId == Guid.Empty)
            return ResourceAccessDecision.NotFound;

        var isAdministrator = await InternalLeadDocumentAccess.HasAccessAsync(userManager, identityUser)
            .ConfigureAwait(false);
        var isCommercial = await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(
            identityUser.AdminUserId, cancellationToken).ConfigureAwait(false);
        return isAdministrator || isCommercial
            ? ResourceAccessDecision.Allowed
            : ResourceAccessDecision.Forbidden;
    }
}
