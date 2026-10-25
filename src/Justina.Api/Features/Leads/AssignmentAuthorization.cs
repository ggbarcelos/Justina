using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Leads;

/// <summary>
/// Host-owned source for assignment authority and the set of eligible commercial users.
/// </summary>
public interface IAssignmentAuthorizationPolicy
{
    bool IsConfigured { get; }

    ValueTask<bool> CanManageAssignmentsAsync(Guid actorUserId, CancellationToken cancellationToken);

    ValueTask<bool> IsEligibleCommercialAsync(Guid commercialUserId, CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<Guid>> GetEligibleCommercialUserIdsAsync(CancellationToken cancellationToken);
}

public sealed class UnconfiguredAssignmentAuthorizationPolicy : IAssignmentAuthorizationPolicy
{
    public bool IsConfigured => false;

    public ValueTask<bool> CanManageAssignmentsAsync(Guid actorUserId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(false);

    public ValueTask<bool> IsEligibleCommercialAsync(Guid commercialUserId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(false);

    public ValueTask<IReadOnlyList<Guid>> GetEligibleCommercialUserIdsAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>());
}

/// <summary>
/// Uses administrator-managed Identity profiles and the persisted internal account state as the
/// source of assignment authority and rotation eligibility.
/// </summary>
public sealed class IdentityAssignmentAuthorizationPolicy(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager) : IAssignmentAuthorizationPolicy
{
    private const string AdministratorRole = "administrator";
    private static readonly string CommercialRole = InternalProfileRoles.Commercial.ToUpperInvariant();

    public bool IsConfigured => true;

    public async ValueTask<bool> CanManageAssignmentsAsync(Guid actorUserId, CancellationToken cancellationToken)
    {
        var actor = await dbContext.Users.AsNoTracking()
            .Where(item => item.AdminUserId == actorUserId)
            .Join(
                dbContext.AdminUsers.AsNoTracking(),
                identity => identity.AdminUserId,
                admin => admin.Id,
                (identity, admin) => new { Identity = identity, Admin = admin })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return actor is not null
            && actor.Admin.Audience == AdministrativeAudiences.Internal
            && actor.Admin.PartnerContactId is null
            && actor.Admin.State == "active"
            && await userManager.IsInRoleAsync(actor.Identity, AdministratorRole).ConfigureAwait(false);
    }

    public async ValueTask<bool> IsEligibleCommercialAsync(Guid commercialUserId, CancellationToken cancellationToken)
    {
        return await EligibleCommercialsQuery()
            .AnyAsync(item => item == commercialUserId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<Guid>> GetEligibleCommercialUserIdsAsync(CancellationToken cancellationToken)
    {
        var ids = await EligibleCommercialsQuery()
            .OrderBy(item => item)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return ids;
    }

    private IQueryable<Guid> EligibleCommercialsQuery() =>
        from identity in dbContext.Users.AsNoTracking()
        join admin in dbContext.AdminUsers.AsNoTracking() on identity.AdminUserId equals admin.Id
        join userRole in dbContext.UserRoles.AsNoTracking() on identity.Id equals userRole.UserId
        join role in dbContext.Roles.AsNoTracking() on userRole.RoleId equals role.Id
        where admin.Audience == AdministrativeAudiences.Internal
            && admin.PartnerContactId == null
            && admin.State == "active"
            && role.NormalizedName == CommercialRole
        select admin.Id;
}
