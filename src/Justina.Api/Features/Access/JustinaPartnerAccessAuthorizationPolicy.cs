using Justina.AdminCore.Administration;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

/// <summary>
/// Rechecks a partner actor, the current partner ceiling, and the current assignment snapshot for
/// every action. Visible menus are intentionally absent from this policy.
/// </summary>
public sealed class JustinaPartnerAccessAuthorizationPolicy(
    JustinaDbContext dbContext,
    JustinaAdministrationCatalog catalog)
{
    public async Task<bool> IsAllowedAsync(
        Guid adminUserId,
        PermissionGrant grant,
        CancellationToken cancellationToken = default)
    {
        if (adminUserId == Guid.Empty
            || grant is null
            || !catalog.CanGrantToPartner(grant))
        {
            return false;
        }

        var actor = await dbContext.AdminUsers.AsNoTracking()
            .Where(user => user.Id == adminUserId)
            .Select(user => new { user.Audience, user.State, user.PartnerContactId })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (actor is null
            || actor.Audience != AdministrativeAudiences.Partner
            || actor.State != "active"
            || actor.PartnerContactId is not Guid contactId)
        {
            return false;
        }

        var contact = await dbContext.PartnerContacts.AsNoTracking()
            .Where(item => item.Id == contactId)
            .Select(item => new { item.PartnerId, item.State })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (contact is null || contact.State != "active")
        {
            return false;
        }

        var partnerIsActive = await dbContext.Partners.AsNoTracking()
            .AnyAsync(
                partner => partner.Id == contact.PartnerId && partner.Status == "active",
                cancellationToken)
            .ConfigureAwait(false);
        if (!partnerIsActive)
        {
            return false;
        }

        var assignment = await dbContext.ContactAccessAssignments.AsNoTracking()
            .Where(item => item.PartnerId == contact.PartnerId && item.ContactId == contactId)
            .Select(item => new { item.Id, item.Revision })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (assignment is null)
        {
            return false;
        }

        var isWithinCurrentPartnerScope = await dbContext.PartnerScopeGrants.AsNoTracking()
            .AnyAsync(
                item => item.PartnerId == contact.PartnerId
                    && item.ModuleKey == grant.ModuleKey
                    && item.ResourceKey == grant.ResourceKey
                    && item.ActionKey == grant.ActionKey,
                cancellationToken)
            .ConfigureAwait(false);
        if (!isWithinCurrentPartnerScope)
        {
            return false;
        }

        return await dbContext.ContactAccessRevisionGrants.AsNoTracking()
            .AnyAsync(
                item => item.AssignmentId == assignment.Id
                    && item.Revision == assignment.Revision
                    && item.ModuleKey == grant.ModuleKey
                    && item.ResourceKey == grant.ResourceKey
                    && item.ActionKey == grant.ActionKey,
                cancellationToken)
            .ConfigureAwait(false);
    }
}
