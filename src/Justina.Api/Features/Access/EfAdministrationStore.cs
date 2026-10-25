using Justina.AdminCore.Administration;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

internal sealed class EfAdministrationStore(
    JustinaDbContext dbContext,
    JustinaAdministrationCatalog catalog,
    TimeProvider timeProvider,
    InitialAccessLevelSeeder initialAccessLevelSeeder,
    HostIdentityAdapter hostIdentityAdapter) : IAdministrationStore
{
    public async Task<AdministrationPage<Partner>> ListPartnersAsync(
        string? search,
        PartnerKind? kind,
        PartnerState? state,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Partners.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var match = search.Trim();
            query = query.Where(partner => partner.Name.Contains(match)
                || (partner.Cpf != null && partner.Cpf.Contains(match))
                || (partner.Cnpj != null && partner.Cnpj.Contains(match)));
        }

        if (kind is not null)
        {
            var storageKind = ToStorage(kind.Value);
            query = query.Where(partner => partner.Kind == storageKind);
        }

        if (state is not null)
        {
            var storageState = ToStorage(state.Value);
            query = query.Where(partner => partner.Status == storageState);
        }

        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var entities = await query
            .OrderBy(partner => partner.Name)
            .ThenBy(partner => partner.Id)
            .Skip(checked((page - 1) * pageSize))
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var partnerIds = entities.Select(partner => partner.Id).ToArray();
        var scopeGrants = await dbContext.PartnerScopeGrants.AsNoTracking()
            .Where(grant => partnerIds.Contains(grant.PartnerId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var items = entities.Select(entity => MapPartner(
            entity,
            PartnerScope.Create(scopeGrants
                .Where(grant => grant.PartnerId == entity.Id)
                .Select(ToGrant))))
            .ToArray();
        return new AdministrationPage<Partner>(items, totalCount, page, pageSize);
    }

    public async Task<AdministrationPage<PartnerContact>> ListContactsAsync(
        Guid partnerId,
        string? search,
        PartnerContactState? state,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.PartnerContacts.AsNoTracking()
            .Where(contact => contact.PartnerId == partnerId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var match = search.Trim();
            query = query.Where(contact => contact.Name.Contains(match) || contact.NormalizedEmail.Contains(match));
        }

        if (state is not null)
        {
            var storageState = ToStorage(state.Value);
            query = query.Where(contact => contact.State == storageState);
        }

        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var entities = await query
            .OrderBy(contact => contact.Name)
            .ThenBy(contact => contact.Id)
            .Skip(checked((page - 1) * pageSize))
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var items = new List<PartnerContact>(entities.Count);
        foreach (var entity in entities)
        {
            var access = await FindContactAccessAsync(partnerId, entity.Id, cancellationToken).ConfigureAwait(false);
            items.Add(MapContact(entity, access));
        }

        return new AdministrationPage<PartnerContact>(items.AsReadOnly(), totalCount, page, pageSize);
    }

    public async Task<Partner?> FindPartnerAsync(Guid partnerId, CancellationToken cancellationToken = default)
    {
        var entity = await dbContext.Partners.AsNoTracking()
            .SingleOrDefaultAsync(partner => partner.Id == partnerId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        var scope = await FindPartnerScopeAsync(partnerId, cancellationToken).ConfigureAwait(false);
        return MapPartner(entity, scope);
    }

    public async Task<PartnerContact?> FindContactAsync(
        Guid partnerId,
        Guid contactId,
        CancellationToken cancellationToken = default)
    {
        var entity = await dbContext.PartnerContacts.AsNoTracking()
            .SingleOrDefaultAsync(
                contact => contact.PartnerId == partnerId && contact.Id == contactId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        var access = await FindContactAccessAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        return MapContact(entity, access);
    }

    public async Task<AccessLevelVersion?> FindAccessLevelVersionAsync(
        Guid definitionId,
        int version,
        CancellationToken cancellationToken = default)
    {
        await initialAccessLevelSeeder.EnsureSeededAsync(cancellationToken).ConfigureAwait(false);
        if (definitionId == Guid.Empty || version < 1)
        {
            return null;
        }

        var definition = await dbContext.AccessLevelDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == definitionId, cancellationToken)
            .ConfigureAwait(false);
        if (definition is null || !definition.IsActive)
        {
            return null;
        }

        var versions = await ReadDefinitionVersionsAsync(definition, cancellationToken).ConfigureAwait(false);
        if (!versions.TryGetValue(version, out var selected))
        {
            return null;
        }

        return selected.Grants.All(catalog.CanGrantToPartner)
            && selected.VisibleMenus.All(catalog.ContainsMenu)
                ? selected
                : null;
    }

    public async Task<ContactAccessAssignment?> FindContactAccessAsync(
        Guid partnerId,
        Guid contactId,
        CancellationToken cancellationToken = default)
    {
        var assignment = await dbContext.ContactAccessAssignments.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.PartnerId == partnerId && item.ContactId == contactId,
                cancellationToken)
            .ConfigureAwait(false);
        if (assignment is null)
        {
            return null;
        }

        var revision = await dbContext.ContactAccessRevisions.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The current contact access revision is missing.");
        var selectedLevelVersionEntity = await dbContext.AccessLevelVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == revision.SelectedLevelVersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The selected access level version is missing.");
        var definition = await dbContext.AccessLevelDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == selectedLevelVersionEntity.DefinitionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The selected access level definition is missing.");
        var versions = await ReadDefinitionVersionsAsync(definition, cancellationToken).ConfigureAwait(false);
        if (!versions.TryGetValue(selectedLevelVersionEntity.Version, out var selectedLevelVersion))
        {
            throw new InvalidOperationException("The selected access level version cannot be reconstructed.");
        }

        var snapshotGrantEntities = await dbContext.ContactAccessRevisionGrants.AsNoTracking()
            .Where(item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var snapshotMenuEntities = await dbContext.ContactAccessRevisionMenus.AsNoTracking()
            .Where(item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var snapshotGrants = snapshotGrantEntities.Select(ToGrant).ToArray();
        var currentScope = await FindPartnerScopeAsync(partnerId, cancellationToken).ConfigureAwait(false);

        // The persisted assignment may predate a ceiling reduction. Preserve its old snapshot for
        // review/revision, while all authorization decisions use the current scope below.
        var restorableScope = PartnerScope.Create(currentScope.Grants.Concat(snapshotGrants));
        return ContactAccessAssignment.Restore(
            assignment.Id,
            contactId,
            partnerId,
            selectedLevelVersion,
            restorableScope,
            snapshotGrants,
            snapshotMenuEntities.Select(item => item.MenuKey),
            assignment.Revision);
    }

    public async Task AddPartnerAsync(Partner partner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(partner);
        EnsureKnownScope(partner.MaximumScope);
        var now = timeProvider.GetUtcNow();
        dbContext.Partners.Add(ToEntity(partner, now, now));
        dbContext.PartnerScopeGrants.AddRange(partner.MaximumScope.Grants.Select(grant => ToPartnerScopeEntity(partner.Id, grant)));
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdatePartnerAsync(
        Partner partner,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(partner);
        EnsureKnownScope(partner.MaximumScope);
        var entity = await dbContext.Partners
            .SingleOrDefaultAsync(item => item.Id == partner.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new AdministrationEntityNotFoundException("Partner");
        if (entity.AccessRevision != expectedRevision)
        {
            throw new AccessRevisionConflictException(expectedRevision, entity.AccessRevision);
        }

        if (partner.AccessRevision != checked(expectedRevision + 1))
        {
            throw new InvalidOperationException("A partner update must increment its access revision exactly once.");
        }

        var now = timeProvider.GetUtcNow();
        var entry = dbContext.Entry(entity);
        entry.Property(item => item.Kind).CurrentValue = ToStorage(partner.Kind);
        entry.Property(item => item.Name).CurrentValue = partner.Name;
        entry.Property(item => item.Cpf).CurrentValue = partner.Cpf;
        entry.Property(item => item.Cnpj).CurrentValue = partner.Cnpj;
        entry.Property(item => item.Street).CurrentValue = partner.Address.Street;
        entry.Property(item => item.City).CurrentValue = partner.Address.City;
        entry.Property(item => item.State).CurrentValue = partner.Address.State;
        entry.Property(item => item.Status).CurrentValue = ToStorage(partner.State);
        entry.Property(item => item.AccessRevision).OriginalValue = expectedRevision;
        entry.Property(item => item.AccessRevision).CurrentValue = partner.AccessRevision;
        entry.Property(item => item.UpdatedAt).CurrentValue = now;

        var existingScope = await dbContext.PartnerScopeGrants
            .Where(item => item.PartnerId == partner.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        dbContext.PartnerScopeGrants.RemoveRange(existingScope);
        dbContext.PartnerScopeGrants.AddRange(partner.MaximumScope.Grants.Select(grant => ToPartnerScopeEntity(partner.Id, grant)));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            var actualRevision = await dbContext.Partners.AsNoTracking()
                .Where(item => item.Id == partner.Id)
                .Select(item => (long?)item.AccessRevision)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            throw new AccessRevisionConflictException(expectedRevision, actualRevision);
        }
    }

    public async Task AddContactAsync(PartnerContact contact, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var now = timeProvider.GetUtcNow();
        dbContext.PartnerContacts.Add(ToEntity(contact, now, now));
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateContactAsync(
        PartnerContact contact,
        long expectedRevision,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        if (changedByAdminUserId == Guid.Empty)
        {
            throw new ArgumentException("A non-empty administrative user ID is required to change contact state.", nameof(changedByAdminUserId));
        }

        var entity = await dbContext.PartnerContacts
            .SingleOrDefaultAsync(
                item => item.PartnerId == contact.PartnerId && item.Id == contact.Id,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new AdministrationEntityNotFoundException("PartnerContact");
        if (entity.AccessRevision != expectedRevision)
        {
            throw new AccessRevisionConflictException(expectedRevision, entity.AccessRevision);
        }

        if (contact.AccessRevision != checked(expectedRevision + 1))
        {
            throw new InvalidOperationException("A contact update must increment its access revision exactly once.");
        }

        var previousState = entity.State;
        var newState = ToStorage(contact.State);
        var previousEmail = entity.NormalizedEmail;
        var stateChanged = !string.Equals(previousState, newState, StringComparison.Ordinal);
        var emailChanged = !string.Equals(previousEmail, contact.Email, StringComparison.Ordinal);
        if (stateChanged && contact.State == PartnerContactState.Active)
        {
            var partner = await dbContext.Partners.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == contact.PartnerId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new AdministrationEntityNotFoundException("Partner");
            if (partner.Status != "active")
            {
                throw new InvalidOperationException("An inactive partner cannot activate a contact.");
            }

            var currentScope = await FindPartnerScopeAsync(contact.PartnerId, cancellationToken).ConfigureAwait(false);
            var currentAccess = await FindContactAccessAsync(contact.PartnerId, contact.Id, cancellationToken).ConfigureAwait(false);
            if (currentAccess is null
                || !currentAccess.SnapshotGrants.Any(grant => currentScope.Contains(grant) && catalog.CanGrantToPartner(grant)))
            {
                throw new InvalidOperationException("A contact needs effective access before activation.");
            }
        }

        var changedAt = timeProvider.GetUtcNow();
        var entry = dbContext.Entry(entity);
        entry.Property(item => item.Name).CurrentValue = contact.Name;
        entry.Property(item => item.NormalizedEmail).CurrentValue = contact.Email;
        entry.Property(item => item.State).CurrentValue = newState;
        entry.Property(item => item.AccessRevision).OriginalValue = expectedRevision;
        entry.Property(item => item.AccessRevision).CurrentValue = contact.AccessRevision;
        entry.Property(item => item.UpdatedAt).CurrentValue = changedAt;
        if (stateChanged)
        {
            dbContext.PartnerContactStateRevisions.Add(new PartnerContactStateRevisionEntity(
                contact.Id,
                contact.PartnerId,
                contact.AccessRevision,
                previousState,
                newState,
                changedByAdminUserId,
                changedAt));
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (stateChanged && contact.State == PartnerContactState.Blocked)
            {
                await RevokePartnerContactSessionsAndSubscriptionsAsync(contact.Id, changedAt, cancellationToken)
                    .ConfigureAwait(false);
            }

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            var hasExistingIdentity = emailChanged && await dbContext.AdminUsers.AsNoTracking()
                .AnyAsync(item => item.PartnerContactId == contact.Id, cancellationToken)
                .ConfigureAwait(false);
            if (contact.State == PartnerContactState.Active || hasExistingIdentity)
            {
                await hostIdentityAdapter.SynchronizePartnerAccountAsync(
                    contact.PartnerId,
                    contact.Id,
                    contact.Email,
                    cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            var actualRevision = await dbContext.PartnerContacts.AsNoTracking()
                .Where(item => item.PartnerId == contact.PartnerId && item.Id == contact.Id)
                .Select(item => (long?)item.AccessRevision)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            throw new AccessRevisionConflictException(expectedRevision, actualRevision);
        }
    }

    public async Task SaveContactAccessAsync(
        PartnerContact contact,
        ContactAccessAssignment assignment,
        long? expectedContactRevision,
        long? expectedAssignmentRevision,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(assignment);
        if (changedByAdminUserId == Guid.Empty)
        {
            throw new ArgumentException("A non-empty administrative user ID is required to save contact access.", nameof(changedByAdminUserId));
        }

        if ((contact.State == PartnerContactState.Active && !assignment.HasEffectiveGrants)
            || assignment.ContactId != contact.Id
            || assignment.PartnerId != contact.PartnerId)
        {
            throw new InvalidOperationException("An active contact assignment must contain effective grants.");
        }

        await initialAccessLevelSeeder.EnsureSeededAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var partner = await dbContext.Partners
                .FromSql($"SELECT * FROM justina.partners WHERE id = {contact.PartnerId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false)
                ?? throw new AdministrationEntityNotFoundException("Partner");
            if (partner.Status != "active")
            {
                throw new InvalidOperationException("An inactive partner cannot receive an access assignment.");
            }

            var currentScope = await FindPartnerScopeAsync(contact.PartnerId, cancellationToken).ConfigureAwait(false);
            EnsureKnownScope(currentScope);
            EnsureKnownScope(PartnerScope.Create(assignment.SnapshotGrants));
            EnsureWithinScope(assignment.SnapshotGrants, currentScope);
            EnsureKnownMenus(assignment.VisibleMenus);
            if (!assignment.SelectedLevelVersion.Grants.All(catalog.CanGrantToPartner)
                || !assignment.SelectedLevelVersion.VisibleMenus.All(catalog.ContainsMenu))
            {
                throw new InvalidOperationException("The selected access level version is not available in the Justina catalog.");
            }

            var selectedVersion = await dbContext.AccessLevelVersions.AsNoTracking()
                .Where(item => item.DefinitionId == assignment.SelectedLevelVersion.DefinitionId
                    && item.Version == assignment.SelectedLevelVersion.Version)
                .Select(item => new { item.Id, item.DefinitionId })
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false)
                ?? throw new AdministrationEntityNotFoundException("AccessLevelVersion");
            var isActiveLevel = await dbContext.AccessLevelDefinitions.AsNoTracking()
                .AnyAsync(
                    item => item.Id == selectedVersion.DefinitionId && item.IsActive,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!isActiveLevel)
            {
                throw new InvalidOperationException("An inactive access level cannot be assigned.");
            }

            var contactEntity = await dbContext.PartnerContacts
                .SingleOrDefaultAsync(
                    item => item.PartnerId == contact.PartnerId && item.Id == contact.Id,
                    cancellationToken)
                .ConfigureAwait(false);
            string? previousContactState = null;
            if (expectedContactRevision is null)
            {
                if (contactEntity is not null)
                {
                    throw new AccessRevisionConflictException(null, contactEntity.AccessRevision);
                }

                var now = timeProvider.GetUtcNow();
                dbContext.PartnerContacts.Add(ToEntity(contact, now, now));
            }
            else
            {
                if (contactEntity is null)
                {
                    throw new AccessRevisionConflictException(expectedContactRevision, null);
                }

                if (contactEntity.AccessRevision != expectedContactRevision)
                {
                    throw new AccessRevisionConflictException(expectedContactRevision, contactEntity.AccessRevision);
                }

                if (contact.AccessRevision != checked(expectedContactRevision.Value + 1))
                {
                    throw new InvalidOperationException("Saving contact access must increment the contact revision exactly once.");
                }

                previousContactState = contactEntity.State;
                var contactEntry = dbContext.Entry(contactEntity);
                contactEntry.Property(item => item.Name).CurrentValue = contact.Name;
                contactEntry.Property(item => item.NormalizedEmail).CurrentValue = contact.Email;
                contactEntry.Property(item => item.State).CurrentValue = ToStorage(contact.State);
                contactEntry.Property(item => item.AccessRevision).OriginalValue = expectedContactRevision.Value;
                contactEntry.Property(item => item.AccessRevision).CurrentValue = contact.AccessRevision;
                contactEntry.Property(item => item.UpdatedAt).CurrentValue = timeProvider.GetUtcNow();
            }

            var assignmentEntity = await dbContext.ContactAccessAssignments
                .SingleOrDefaultAsync(
                    item => item.PartnerId == contact.PartnerId && item.ContactId == contact.Id,
                    cancellationToken)
                .ConfigureAwait(false);
            if (expectedAssignmentRevision is null)
            {
                if (assignmentEntity is not null)
                {
                    throw new AccessRevisionConflictException(null, assignmentEntity.Revision);
                }

                if (assignment.AccessRevision != 1)
                {
                    throw new InvalidOperationException("A new contact assignment must begin at revision one.");
                }

                var now = timeProvider.GetUtcNow();
                dbContext.ContactAccessAssignments.Add(new ContactAccessAssignmentEntity(
                    assignment.Id,
                    assignment.PartnerId,
                    assignment.ContactId,
                    assignment.AccessRevision,
                    now,
                    now));
            }
            else
            {
                if (assignmentEntity is null)
                {
                    throw new AccessRevisionConflictException(expectedAssignmentRevision, null);
                }

                if (assignmentEntity.Revision != expectedAssignmentRevision)
                {
                    throw new AccessRevisionConflictException(expectedAssignmentRevision, assignmentEntity.Revision);
                }

                if (assignment.Id != assignmentEntity.Id)
                {
                    throw new InvalidOperationException("A revised assignment must preserve its persisted identity.");
                }

                if (assignment.AccessRevision != checked(expectedAssignmentRevision.Value + 1))
                {
                    throw new InvalidOperationException("Saving contact access must increment the assignment revision exactly once.");
                }

                var assignmentEntry = dbContext.Entry(assignmentEntity);
                assignmentEntry.Property(item => item.Revision).OriginalValue = expectedAssignmentRevision.Value;
                assignmentEntry.Property(item => item.Revision).CurrentValue = assignment.AccessRevision;
                assignmentEntry.Property(item => item.UpdatedAt).CurrentValue = timeProvider.GetUtcNow();
            }

            var changedAt = timeProvider.GetUtcNow();
            if (previousContactState is not null
                && !string.Equals(previousContactState, ToStorage(contact.State), StringComparison.Ordinal))
            {
                dbContext.PartnerContactStateRevisions.Add(new PartnerContactStateRevisionEntity(
                    contact.Id,
                    contact.PartnerId,
                    contact.AccessRevision,
                    previousContactState,
                    ToStorage(contact.State),
                    changedByAdminUserId,
                    changedAt));
            }

            dbContext.ContactAccessRevisions.Add(new ContactAccessRevisionEntity(
                assignment.Id,
                assignment.AccessRevision,
                selectedVersion.Id,
                changedByUserId: changedByAdminUserId,
                changedAt));
            dbContext.ContactAccessRevisionGrants.AddRange(assignment.SnapshotGrants.Select(grant =>
                new ContactAccessRevisionGrantEntity(
                    assignment.Id,
                    assignment.AccessRevision,
                    grant.ModuleKey,
                    grant.ResourceKey,
                    grant.ActionKey)));
            dbContext.ContactAccessRevisionMenus.AddRange(assignment.VisibleMenus.Select(menu =>
                new ContactAccessRevisionMenuEntity(assignment.Id, assignment.AccessRevision, menu)));

            if (previousContactState is not null
                && previousContactState != ToStorage(PartnerContactState.Blocked)
                && contact.State == PartnerContactState.Blocked)
            {
                await RevokePartnerContactSessionsAndSubscriptionsAsync(contact.Id, changedAt, cancellationToken)
                    .ConfigureAwait(false);
            }

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (contact.State == PartnerContactState.Active && assignment.HasEffectiveGrants)
            {
                await hostIdentityAdapter.SynchronizePartnerAccountAsync(
                    contact.PartnerId,
                    contact.Id,
                    contact.Email,
                    cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            var actualContactRevision = await dbContext.PartnerContacts.AsNoTracking()
                .Where(item => item.PartnerId == contact.PartnerId && item.Id == contact.Id)
                .Select(item => (long?)item.AccessRevision)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (expectedContactRevision is not null && actualContactRevision != expectedContactRevision)
            {
                throw new AccessRevisionConflictException(expectedContactRevision, actualContactRevision);
            }

            var actualAssignmentRevision = await dbContext.ContactAccessAssignments.AsNoTracking()
                .Where(item => item.PartnerId == contact.PartnerId && item.ContactId == contact.Id)
                .Select(item => (long?)item.Revision)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            throw new AccessRevisionConflictException(expectedAssignmentRevision, actualAssignmentRevision);
        }
    }

    private async Task RevokePartnerContactSessionsAndSubscriptionsAsync(
        Guid contactId,
        DateTimeOffset revokedAt,
        CancellationToken cancellationToken)
    {
        var identityUserIds = await (
                from identityUser in dbContext.Users
                join adminUser in dbContext.AdminUsers on identityUser.AdminUserId equals adminUser.Id
                where adminUser.PartnerContactId == contactId
                    && adminUser.Audience == AdministrativeAudiences.Partner
                select identityUser.Id)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        if (identityUserIds.Length == 0)
        {
            return;
        }

        var lockedSessionIds = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT session.id AS "Value"
                FROM justina.auth_sessions AS session
                WHERE session.user_id IN (
                    SELECT identity_user."Id"
                    FROM justina.identity_users AS identity_user
                    INNER JOIN justina.admin_users AS admin_user
                        ON admin_user.id = identity_user.admin_user_id
                    WHERE admin_user.partner_contact_id = {contactId}
                        AND admin_user.audience = {AdministrativeAudiences.Partner}
                )
                    AND session.audience = {IdentityAudiences.Partner}
                    AND session.revoked_at IS NULL
                ORDER BY session.id
                FOR UPDATE OF session
                """)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var sessions = await dbContext.AuthSessions
            .Where(item => lockedSessionIds.Contains(item.Id) && item.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var session in sessions)
        {
            session.Revoke(revokedAt);
        }

        var subscriptions = await dbContext.PushSubscriptions
            .Where(item => identityUserIds.Contains(item.UserId)
                && item.Audience == IdentityAudiences.Partner
                && item.State == PushSubscriptionStates.Active)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var subscription in subscriptions)
        {
            subscription.Revoke(revokedAt);
        }
    }

    private async Task<PartnerScope> FindPartnerScopeAsync(Guid partnerId, CancellationToken cancellationToken)
    {
        var grants = await dbContext.PartnerScopeGrants.AsNoTracking()
            .Where(item => item.PartnerId == partnerId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return PartnerScope.Create(grants.Select(ToGrant));
    }

    private async Task<IReadOnlyDictionary<int, AccessLevelVersion>> ReadDefinitionVersionsAsync(
        AccessLevelDefinitionEntity definition,
        CancellationToken cancellationToken)
    {
        var versionEntities = await dbContext.AccessLevelVersions.AsNoTracking()
            .Where(item => item.DefinitionId == definition.Id)
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (versionEntities.Count == 0)
        {
            return new Dictionary<int, AccessLevelVersion>();
        }

        var versionIds = versionEntities.Select(item => item.Id).ToArray();
        var grantEntities = await dbContext.AccessLevelVersionGrants.AsNoTracking()
            .Where(item => versionIds.Contains(item.VersionId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var menuEntities = await dbContext.AccessLevelVersionMenus.AsNoTracking()
            .Where(item => versionIds.Contains(item.VersionId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var domainDefinition = AccessLevelDefinition.Create(definition.Id, definition.Name);
        var result = new Dictionary<int, AccessLevelVersion>();
        for (var index = 0; index < versionEntities.Count; index++)
        {
            var versionEntity = versionEntities[index];
            if (versionEntity.Version != index + 1)
            {
                throw new InvalidOperationException("Access level versions must be contiguous and start at one.");
            }

            var grants = grantEntities
                .Where(item => item.VersionId == versionEntity.Id)
                .Select(ToGrant)
                .ToArray();
            var menus = menuEntities
                .Where(item => item.VersionId == versionEntity.Id)
                .Select(item => item.MenuKey)
                .ToArray();
            result.Add(versionEntity.Version, domainDefinition.AddVersion(grants, menus));
        }

        return result;
    }

    private static Partner MapPartner(PartnerEntity entity, PartnerScope scope)
    {
        var address = new PartnerAddress(entity.Street, entity.City, entity.State);
        var kind = entity.Kind switch
        {
            "individual" => PartnerKind.Individual,
            "company" => PartnerKind.Company,
            _ => throw new InvalidOperationException("The persisted partner identity is invalid.")
        };
        var state = entity.Status switch
        {
            "active" => PartnerState.Active,
            "inactive" => PartnerState.Inactive,
            _ => throw new InvalidOperationException("The persisted partner state is invalid.")
        };

        return Partner.Restore(
            entity.Id,
            kind,
            entity.Name,
            entity.Cpf,
            entity.Cnpj,
            address,
            scope,
            state,
            entity.AccessRevision);
    }

    private static PartnerContact MapContact(PartnerContactEntity entity, ContactAccessAssignment? assignment)
    {
        var state = entity.State switch
        {
            "pending" => PartnerContactState.Pending,
            "active" => PartnerContactState.Active,
            "blocked" => PartnerContactState.Blocked,
            _ => throw new InvalidOperationException("The persisted contact state is invalid.")
        };

        try
        {
            return PartnerContact.Restore(
                entity.Id,
                entity.PartnerId,
                entity.Name,
                entity.NormalizedEmail,
                state,
                entity.AccessRevision,
                assignment);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException("The persisted contact identity or revision is invalid.", exception);
        }
    }

    private void EnsureKnownScope(PartnerScope scope)
    {
        if (scope.Grants.Any(grant => !catalog.CanGrantToPartner(grant)))
        {
            throw new InvalidOperationException("The partner scope contains an unavailable Justina permission.");
        }
    }

    private void EnsureKnownMenus(IEnumerable<string> visibleMenus)
    {
        if (visibleMenus.Any(menu => !catalog.ContainsMenu(menu)))
        {
            throw new InvalidOperationException("The visible menu list contains an unavailable Justina menu.");
        }
    }

    private static void EnsureWithinScope(IEnumerable<PermissionGrant> grants, PartnerScope scope)
    {
        if (grants.Any(grant => !scope.Contains(grant)))
        {
            throw new InvalidOperationException("An effective permission cannot exceed the current partner scope.");
        }
    }

    private static PartnerEntity ToEntity(Partner partner, DateTimeOffset createdAt, DateTimeOffset updatedAt) =>
        new(
            partner.Id,
            ToStorage(partner.Kind),
            partner.Name,
            partner.Cpf,
            partner.Cnpj,
            partner.Address.Street,
            partner.Address.City,
            partner.Address.State,
            ToStorage(partner.State),
            partner.AccessRevision,
            createdAt,
            updatedAt);

    private static PartnerContactEntity ToEntity(PartnerContact contact, DateTimeOffset createdAt, DateTimeOffset updatedAt) =>
        new(
            contact.Id,
            contact.PartnerId,
            contact.Name,
            contact.Email,
            ToStorage(contact.State),
            contact.AccessRevision,
            createdAt,
            updatedAt);

    private static PartnerScopeGrantEntity ToPartnerScopeEntity(Guid partnerId, PermissionGrant grant) =>
        new(partnerId, grant.ModuleKey, grant.ResourceKey, grant.ActionKey);

    private static PermissionGrant ToGrant(PartnerScopeGrantEntity entity) =>
        new(entity.ModuleKey, entity.ResourceKey, entity.ActionKey);

    private static PermissionGrant ToGrant(AccessLevelVersionGrantEntity entity) =>
        new(entity.ModuleKey, entity.ResourceKey, entity.ActionKey);

    private static PermissionGrant ToGrant(ContactAccessRevisionGrantEntity entity) =>
        new(entity.ModuleKey, entity.ResourceKey, entity.ActionKey);

    private static string ToStorage(PartnerKind kind) => kind switch
    {
        PartnerKind.Individual => "individual",
        PartnerKind.Company => "company",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string ToStorage(PartnerState state) => state switch
    {
        PartnerState.Active => "active",
        PartnerState.Inactive => "inactive",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    private static string ToStorage(PartnerContactState state) => state switch
    {
        PartnerContactState.Pending => "pending",
        PartnerContactState.Active => "active",
        PartnerContactState.Blocked => "blocked",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };
}
