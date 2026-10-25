using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Infrastructure.Identity;

/// <summary>A host-owned identity reference with no Identity types exposed to AdminCore.</summary>
public sealed record HostIdentityAccount(
    Guid IdentityUserId,
    Guid AdminUserId,
    string Audience,
    string Email,
    bool EmailConfirmed);

/// <summary>The current partner identity and assignment revision used by a partner session.</summary>
public sealed record PartnerSessionIdentity(
    Guid PartnerId,
    Guid ContactId,
    string ContactName,
    string NormalizedEmail,
    long AdminUserRevision,
    long PartnerAccessRevision,
    long ContactAccessRevision,
    long AssignmentRevision)
{
    /// <summary>Current assignment menus exposed only as navigation hints, never as grants.</summary>
    public IReadOnlyList<string> VisibleMenus { get; init; } = Array.Empty<string>();

    /// <summary>A signed tuple so any actor, partner ceiling, contact, or assignment revision invalidates a ticket.</summary>
    public string PermissionsVersion => string.Join(
        ':',
        AdminUserRevision,
        PartnerAccessRevision,
        ContactAccessRevision,
        AssignmentRevision);
}

/// <summary>
/// Keeps ASP.NET Identity in the API host and maps both internal users and partner contacts to
/// the administrative identities owned by the Justina access feature.
/// </summary>
public sealed class HostIdentityAdapter(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    JustinaAdministrationCatalog catalog,
    TimeProvider timeProvider)
{
    public string NormalizeEmail(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        return userManager.NormalizeEmail(email.Trim()) ?? email.Trim().ToUpperInvariant();
    }

    public async Task<HostIdentityAccount?> FindByEmailAsync(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        var user = await userManager.FindByEmailAsync(email.Trim()).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        var audience = await dbContext.AdminUsers.AsNoTracking()
            .Where(item => item.Id == user.AdminUserId)
            .Select(item => item.Audience)
            .SingleOrDefaultAsync()
            .ConfigureAwait(false);
        return audience is null ? null : ToAccount(user, audience);
    }

    public async Task<HostIdentityAccount?> FindByAdminUserIdAsync(Guid adminUserId)
    {
        if (adminUserId == Guid.Empty)
        {
            return null;
        }

        var user = await dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AdminUserId == adminUserId)
            .ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        var audience = await dbContext.AdminUsers.AsNoTracking()
            .Where(item => item.Id == adminUserId)
            .Select(item => item.Audience)
            .SingleOrDefaultAsync()
            .ConfigureAwait(false);
        return audience is null ? null : ToAccount(user, audience);
    }

    /// <summary>
    /// Ensures a host identity exists for an active contact with a complete assignment. The
    /// email remains unconfirmed until the contact consumes a partner access code; no password
    /// or invitation is created for this account.
    /// </summary>
    public async Task<HostIdentityAccount> EnsurePartnerAccountAsync(
        Guid partnerId,
        Guid contactId,
        string normalizedEmail,
        CancellationToken cancellationToken)
    {
        if (partnerId == Guid.Empty || contactId == Guid.Empty)
        {
            throw new ArgumentException("Partner identity references are required.");
        }

        var partner = await dbContext.Partners.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == partnerId, cancellationToken)
            .ConfigureAwait(false);
        var contact = await dbContext.PartnerContacts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == contactId && item.PartnerId == partnerId, cancellationToken)
            .ConfigureAwait(false);
        if (partner?.Status != "active"
            || contact?.State != "active"
            || !EmailsMatch(contact.NormalizedEmail, normalizedEmail)
            || !await HasCurrentPartnerGrantAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Only an active partner contact with current access can receive a host identity.");
        }

        var adminUser = await dbContext.AdminUsers
            .SingleOrDefaultAsync(item => item.PartnerContactId == contactId, cancellationToken)
            .ConfigureAwait(false);
        if (adminUser is null)
        {
            var now = timeProvider.GetUtcNow();
            adminUser = new AdminUserEntity(
                Guid.NewGuid(),
                AdministrativeAudiences.Partner,
                "active",
                contactId,
                revision: 1,
                now,
                now);
            dbContext.AdminUsers.Add(adminUser);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (adminUser.Audience != AdministrativeAudiences.Partner
            || adminUser.State != "active"
            || adminUser.PartnerContactId != contactId)
        {
            throw new InvalidOperationException("The contact is not linked to an active partner identity.");
        }

        return await EnsureAccountAsync(adminUser.Id, AdministrativeAudiences.Partner, normalizedEmail, emailConfirmed: false)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Creates or updates a passwordless host identity for a partner contact. Caller owns the
    /// surrounding transaction when synchronizing a contact edit.
    /// </summary>
    public async Task<HostIdentityAccount> SynchronizePartnerAccountAsync(
        Guid partnerId,
        Guid contactId,
        string normalizedEmail,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedEmail);
        var adminUser = await dbContext.AdminUsers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.PartnerContactId == contactId, cancellationToken)
            .ConfigureAwait(false);
        if (adminUser is null)
        {
            return await EnsurePartnerAccountAsync(partnerId, contactId, normalizedEmail, cancellationToken)
                .ConfigureAwait(false);
        }

        if (adminUser.Audience != AdministrativeAudiences.Partner || adminUser.PartnerContactId != contactId)
        {
            throw new InvalidOperationException("The contact is not linked to a partner identity.");
        }

        return await EnsureAccountAsync(adminUser.Id, AdministrativeAudiences.Partner, normalizedEmail, emailConfirmed: false)
            .ConfigureAwait(false);
    }

    /// <summary>Creates the Identity half after the internal AdminUser row has been provisioned.</summary>
    public Task<HostIdentityAccount> EnsureInternalAccountAsync(
        Guid adminUserId,
        string email,
        CancellationToken cancellationToken) =>
        EnsureAccountAsync(adminUserId, AdministrativeAudiences.Internal, email, emailConfirmed: false);

    /// <summary>
    /// Re-reads identity, contact, partner, current assignment and the intersection of its
    /// current grants with the partner ceiling. No cache is used, so revocation applies on the
    /// next authenticated request.
    /// </summary>
    public async Task<PartnerSessionIdentity?> ReadActivePartnerIdentityAsync(
        AppIdentityUser identityUser,
        Guid? expectedPartnerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identityUser);
        if (identityUser.AdminUserId == Guid.Empty || string.IsNullOrWhiteSpace(identityUser.NormalizedEmail))
        {
            return null;
        }

        var actor = await dbContext.AdminUsers.AsNoTracking()
            .Where(item => item.Id == identityUser.AdminUserId)
            .Select(item => new { item.Audience, item.State, item.PartnerContactId, item.Revision })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (actor?.Audience != AdministrativeAudiences.Partner
            || actor.State != "active"
            || actor.PartnerContactId is not Guid contactId)
        {
            return null;
        }

        var contact = await dbContext.PartnerContacts.AsNoTracking()
            .Where(item => item.Id == contactId)
            .Select(item => new { item.PartnerId, item.Name, item.NormalizedEmail, item.State, item.AccessRevision })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (contact is null
            || contact.State != "active"
            || !EmailsMatch(contact.NormalizedEmail, identityUser.NormalizedEmail)
            || (expectedPartnerId is Guid requiredPartnerId && contact.PartnerId != requiredPartnerId))
        {
            return null;
        }

        var partner = await dbContext.Partners.AsNoTracking()
            .Where(item => item.Id == contact.PartnerId)
            .Select(item => new { item.Status, item.AccessRevision })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (partner?.Status != "active")
        {
            return null;
        }

        var assignment = await dbContext.ContactAccessAssignments.AsNoTracking()
            .Where(item => item.PartnerId == contact.PartnerId && item.ContactId == contactId)
            .Select(item => new { item.Id, item.Revision })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (assignment is null || assignment.Revision < 1)
        {
            return null;
        }

        var visibleMenus = await dbContext.ContactAccessRevisionMenus.AsNoTracking()
            .Where(item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision)
            .OrderBy(item => item.MenuKey)
            .Select(item => item.MenuKey)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var hasGrant = await (from assigned in dbContext.ContactAccessRevisionGrants.AsNoTracking()
                              join ceiling in dbContext.PartnerScopeGrants.AsNoTracking()
                                  on new { PartnerId = contact.PartnerId, assigned.ModuleKey, assigned.ResourceKey, assigned.ActionKey }
                                  equals new { ceiling.PartnerId, ceiling.ModuleKey, ceiling.ResourceKey, ceiling.ActionKey }
                              where assigned.AssignmentId == assignment.Id && assigned.Revision == assignment.Revision
                              select assigned)
            .AnyAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!hasGrant)
        {
            return null;
        }

        var validGrantRows = await (from assigned in dbContext.ContactAccessRevisionGrants.AsNoTracking()
                                    join ceiling in dbContext.PartnerScopeGrants.AsNoTracking()
                                        on new { PartnerId = contact.PartnerId, assigned.ModuleKey, assigned.ResourceKey, assigned.ActionKey }
                                        equals new { ceiling.PartnerId, ceiling.ModuleKey, ceiling.ResourceKey, ceiling.ActionKey }
                                    where assigned.AssignmentId == assignment.Id && assigned.Revision == assignment.Revision
                                    select new { assigned.ModuleKey, assigned.ResourceKey, assigned.ActionKey })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!validGrantRows.Any(row => catalog.CanGrantToPartner(new PermissionGrant(row.ModuleKey, row.ResourceKey, row.ActionKey))))
        {
            return null;
        }

        return new PartnerSessionIdentity(
            contact.PartnerId,
            contactId,
            contact.Name,
            NormalizeEmail(contact.NormalizedEmail),
            actor.Revision,
            partner.AccessRevision,
            contact.AccessRevision,
            assignment.Revision)
        {
            VisibleMenus = Array.AsReadOnly(visibleMenus.Where(catalog.ContainsMenu).ToArray())
        };
    }

    /// <summary>Re-reads the authoritative AdminUser mapping used by an internal identity.</summary>
    public async Task<bool> IsActiveInternalIdentityAsync(
        AppIdentityUser identityUser,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identityUser);
        if (identityUser.AdminUserId == Guid.Empty)
        {
            return false;
        }

        var adminUser = await dbContext.AdminUsers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == identityUser.AdminUserId, cancellationToken)
            .ConfigureAwait(false);
        return IsActiveInternalIdentityMapping(identityUser, adminUser, now);
    }

    /// <summary>Pure mapping check shared by session and action-actor validation.</summary>
    public static bool IsActiveInternalIdentityMapping(
        AppIdentityUser identityUser,
        AdminUserEntity? adminUser,
        DateTimeOffset now) =>
        identityUser.AdminUserId != Guid.Empty
        && adminUser is not null
        && adminUser.Id == identityUser.AdminUserId
        && adminUser.Audience == AdministrativeAudiences.Internal
        && adminUser.State == "active"
        && adminUser.PartnerContactId is null
        && identityUser.EmailConfirmed
        && (identityUser.LockoutEnd is null || identityUser.LockoutEnd <= now);

    private bool EmailsMatch(string first, string second) =>
        string.Equals(NormalizeEmail(first), NormalizeEmail(second), StringComparison.Ordinal);

    private async Task<HostIdentityAccount> EnsureAccountAsync(
        Guid adminUserId,
        string audience,
        string email,
        bool emailConfirmed)
    {
        if (adminUserId == Guid.Empty || audience is not (AdministrativeAudiences.Internal or AdministrativeAudiences.Partner))
        {
            throw new ArgumentException("A valid host identity mapping is required.");
        }

        var admin = await dbContext.AdminUsers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == adminUserId)
            .ConfigureAwait(false);
        if (admin is null || admin.Audience != audience || (audience == AdministrativeAudiences.Internal) != (admin.PartnerContactId is null))
        {
            throw new InvalidOperationException("The administrative identity audience does not match the host identity.");
        }

        var normalizedEmail = NormalizeEmail(email);
        var user = await dbContext.Users
            .SingleOrDefaultAsync(item => item.AdminUserId == adminUserId)
            .ConfigureAwait(false);
        if (user is null)
        {
            user = new AppIdentityUser
            {
                AdminUserId = adminUserId,
                Email = email.Trim(),
                UserName = email.Trim(),
                EmailConfirmed = emailConfirmed,
                LockoutEnabled = audience == AdministrativeAudiences.Internal
            };
            var createResult = await userManager.CreateAsync(user).ConfigureAwait(false);
            EnsureSucceeded(createResult);
            return ToAccount(user, audience);
        }

        if (user.NormalizedEmail != normalizedEmail)
        {
            var setEmailResult = await userManager.SetEmailAsync(user, email.Trim()).ConfigureAwait(false);
            EnsureSucceeded(setEmailResult);
            var setNameResult = await userManager.SetUserNameAsync(user, email.Trim()).ConfigureAwait(false);
            EnsureSucceeded(setNameResult);
            await userManager.UpdateSecurityStampAsync(user).ConfigureAwait(false);
            user.EmailConfirmed = false;
            EnsureSucceeded(await userManager.UpdateAsync(user).ConfigureAwait(false));
        }
        else if (emailConfirmed && !user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            EnsureSucceeded(await userManager.UpdateAsync(user).ConfigureAwait(false));
        }

        return ToAccount(user, audience);
    }

    private async Task<bool> HasCurrentPartnerGrantAsync(Guid partnerId, Guid contactId, CancellationToken cancellationToken)
    {
        var assignment = await dbContext.ContactAccessAssignments.AsNoTracking()
            .Where(item => item.PartnerId == partnerId && item.ContactId == contactId)
            .Select(item => new { item.Id, item.Revision })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (assignment is null)
        {
            return false;
        }

        var rows = await (from assigned in dbContext.ContactAccessRevisionGrants.AsNoTracking()
                          join ceiling in dbContext.PartnerScopeGrants.AsNoTracking()
                              on new { PartnerId = partnerId, assigned.ModuleKey, assigned.ResourceKey, assigned.ActionKey }
                              equals new { ceiling.PartnerId, ceiling.ModuleKey, ceiling.ResourceKey, ceiling.ActionKey }
                          where assigned.AssignmentId == assignment.Id && assigned.Revision == assignment.Revision
                          select new { assigned.ModuleKey, assigned.ResourceKey, assigned.ActionKey })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Any(row => catalog.CanGrantToPartner(new PermissionGrant(row.ModuleKey, row.ResourceKey, row.ActionKey)));
    }

    private static HostIdentityAccount ToAccount(AppIdentityUser user, string audience) => new(
        user.Id,
        user.AdminUserId,
        audience,
        user.Email ?? string.Empty,
        user.EmailConfirmed);

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("The host identity operation could not be completed.");
        }
    }
}
