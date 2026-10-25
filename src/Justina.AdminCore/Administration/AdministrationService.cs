namespace Justina.AdminCore.Administration;

/// <summary>
/// Persistence port implemented by the host. Saves of a contact with its access assignment must
/// be atomic; a null expected contact revision means the contact is new, otherwise both supplied
/// revisions are compare-and-swap preconditions for one contact only.
/// </summary>
public interface IAdministrationStore
{
    Task<AdministrationPage<Partner>> ListPartnersAsync(
        string? search,
        PartnerKind? kind,
        PartnerState? state,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Partner listing is not implemented by this store.");

    Task<AdministrationPage<PartnerContact>> ListContactsAsync(
        Guid partnerId,
        string? search,
        PartnerContactState? state,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Contact listing is not implemented by this store.");

    Task<Partner?> FindPartnerAsync(Guid partnerId, CancellationToken cancellationToken = default);

    Task<PartnerContact?> FindContactAsync(Guid partnerId, Guid contactId, CancellationToken cancellationToken = default);

    Task<AccessLevelVersion?> FindAccessLevelVersionAsync(
        Guid definitionId,
        int version,
        CancellationToken cancellationToken = default);

    Task<ContactAccessAssignment?> FindContactAccessAsync(
        Guid partnerId,
        Guid contactId,
        CancellationToken cancellationToken = default);

    Task AddPartnerAsync(Partner partner, CancellationToken cancellationToken = default);

    Task UpdatePartnerAsync(Partner partner, long expectedRevision, CancellationToken cancellationToken = default);

    Task AddContactAsync(PartnerContact contact, CancellationToken cancellationToken = default);

    Task UpdateContactAsync(
        PartnerContact contact,
        long expectedRevision,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default);

    Task SaveContactAccessAsync(
        PartnerContact contact,
        ContactAccessAssignment assignment,
        long? expectedContactRevision,
        long? expectedAssignmentRevision,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default);
}

public sealed record AdministrationPage<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);

public sealed class ContactAccessSetup
{
    public ContactAccessSetup(
        Guid accessLevelId,
        int version,
        IEnumerable<PermissionAdjustment> adjustments,
        IEnumerable<string> visibleMenus)
    {
        if (accessLevelId == Guid.Empty)
        {
            throw new ArgumentException("Access level ID cannot be empty.", nameof(accessLevelId));
        }

        if (version < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }

        ArgumentNullException.ThrowIfNull(adjustments);
        ArgumentNullException.ThrowIfNull(visibleMenus);
        AccessLevelId = accessLevelId;
        Version = version;
        Adjustments = Array.AsReadOnly(adjustments.ToArray());
        VisibleMenus = Array.AsReadOnly(AccessMenu.Normalize(visibleMenus));
    }

    public Guid AccessLevelId { get; }

    public int Version { get; }

    public IReadOnlyList<PermissionAdjustment> Adjustments { get; }

    public IReadOnlyList<string> VisibleMenus { get; }
}

public sealed record EffectiveAccessPreview(
    int SelectedLevelVersion,
    long PartnerAccessRevision,
    IReadOnlyList<PermissionGrant> Grants,
    IReadOnlyList<string> VisibleMenus,
    bool CanActivate);

/// <summary>
/// Coordinates portable administration rules. The host remains responsible for persistence,
/// transaction boundaries, request authorization, and mapping domain failures to HTTP responses.
/// </summary>
public sealed class AdministrationService(IAdministrationStore store)
{
    private readonly IAdministrationStore store = store ?? throw new ArgumentNullException(nameof(store));

    public Task<AdministrationPage<Partner>> ListPartnersAsync(
        string? search,
        PartnerKind? kind,
        PartnerState? state,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        ValidatePage(page, pageSize);
        return store.ListPartnersAsync(search?.Trim(), kind, state, page, pageSize, cancellationToken);
    }

    public async Task<AdministrationPage<PartnerContact>> ListContactsAsync(
        Guid partnerId,
        string? search,
        PartnerContactState? state,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        ValidatePage(page, pageSize);
        _ = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        return await store.ListContactsAsync(partnerId, search?.Trim(), state, page, pageSize, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<Partner?> FindPartnerAsync(Guid partnerId, CancellationToken cancellationToken = default) =>
        store.FindPartnerAsync(partnerId, cancellationToken);

    public Task<PartnerContact?> FindContactAsync(
        Guid partnerId,
        Guid contactId,
        CancellationToken cancellationToken = default) =>
        store.FindContactAsync(partnerId, contactId, cancellationToken);

    public Task<ContactAccessAssignment?> FindContactAccessAsync(
        Guid partnerId,
        Guid contactId,
        CancellationToken cancellationToken = default) =>
        store.FindContactAccessAsync(partnerId, contactId, cancellationToken);

    public async Task<Partner> RegisterIndividualPartnerAsync(
        Guid id,
        string fullName,
        string cpf,
        PartnerAddress address,
        PartnerScope maximumScope,
        CancellationToken cancellationToken = default)
    {
        var partner = Partner.CreateIndividual(id, fullName, cpf, address, maximumScope);
        await store.AddPartnerAsync(partner, cancellationToken).ConfigureAwait(false);
        return partner;
    }

    public async Task<Partner> RegisterCompanyPartnerAsync(
        Guid id,
        string legalName,
        string cnpj,
        PartnerAddress address,
        PartnerScope maximumScope,
        CancellationToken cancellationToken = default)
    {
        var partner = Partner.CreateCompany(id, legalName, cnpj, address, maximumScope);
        await store.AddPartnerAsync(partner, cancellationToken).ConfigureAwait(false);
        return partner;
    }

    public async Task<Partner> UpdatePartnerAsync(
        Guid partnerId,
        long expectedRevision,
        string name,
        string? cpf,
        string? cnpj,
        PartnerAddress address,
        PartnerScope maximumScope,
        CancellationToken cancellationToken = default)
    {
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        var revised = partner.ReviseProfile(expectedRevision, name, cpf, cnpj, address, maximumScope);
        await store.UpdatePartnerAsync(revised, expectedRevision, cancellationToken).ConfigureAwait(false);
        return revised;
    }

    public async Task<Partner> RevisePartnerAsync(
        Guid partnerId,
        long expectedRevision,
        string name,
        string? cpf,
        string? cnpj,
        PartnerAddress address,
        PartnerScope maximumScope,
        PartnerState state,
        CancellationToken cancellationToken = default)
    {
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        var revisedProfile = partner.ReviseProfile(expectedRevision, name, cpf, cnpj, address, maximumScope);
        var revised = Partner.Restore(
            revisedProfile.Id,
            revisedProfile.Kind,
            revisedProfile.Name,
            revisedProfile.Cpf,
            revisedProfile.Cnpj,
            revisedProfile.Address,
            revisedProfile.MaximumScope,
            state,
            revisedProfile.AccessRevision);
        await store.UpdatePartnerAsync(revised, expectedRevision, cancellationToken).ConfigureAwait(false);
        return revised;
    }

    public async Task<Partner> ChangePartnerStateAsync(
        Guid partnerId,
        long expectedRevision,
        PartnerState state,
        CancellationToken cancellationToken = default)
    {
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        var revised = partner.ChangeState(expectedRevision, state);
        if (revised.AccessRevision != partner.AccessRevision)
        {
            await store.UpdatePartnerAsync(revised, expectedRevision, cancellationToken).ConfigureAwait(false);
        }

        return revised;
    }

    public async Task<PartnerContact> AddContactAsync(
        Guid partnerId,
        Guid contactId,
        string name,
        string email,
        ContactAccessSetup? initialAccess = null,
        Guid? changedByAdminUserId = null,
        CancellationToken cancellationToken = default)
    {
        Guid? accessActorId = initialAccess is null
            ? null
            : RequireAdminUserId(changedByAdminUserId, nameof(changedByAdminUserId));
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        var contact = PartnerContact.Create(contactId, partnerId, name, email);
        if (initialAccess is null)
        {
            await store.AddContactAsync(contact, cancellationToken).ConfigureAwait(false);
            return contact;
        }

        EnsurePartnerActive(partner);
        var version = await RequireLevelVersionAsync(initialAccess, cancellationToken).ConfigureAwait(false);
        var assignment = ContactAccessAssignment.Create(
            contact,
            version,
            partner.MaximumScope,
            initialAccess.Adjustments,
            initialAccess.VisibleMenus);
        var savedContact = assignment.HasEffectiveGrants
            ? contact.AssignAccess(assignment, contact.AccessRevision)
            : contact;
        await store.SaveContactAccessAsync(
            savedContact,
            assignment,
            expectedContactRevision: null,
            expectedAssignmentRevision: null,
            changedByAdminUserId: accessActorId!.Value,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return savedContact;
    }

    public async Task<EffectiveAccessPreview> PreviewContactAccessAsync(
        Guid partnerId,
        Guid contactId,
        ContactAccessSetup setup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(setup);
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        var contact = await RequireContactAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        var version = await RequireLevelVersionAsync(setup, cancellationToken).ConfigureAwait(false);
        var assignment = ContactAccessAssignment.Create(
            contact,
            version,
            partner.MaximumScope,
            setup.Adjustments,
            setup.VisibleMenus);

        return new EffectiveAccessPreview(
            assignment.SelectedLevelVersion.Version,
            partner.AccessRevision,
            assignment.SnapshotGrants,
            assignment.VisibleMenus,
            partner.State == PartnerState.Active
                && contact.State != PartnerContactState.Blocked
                && assignment.HasEffectiveGrants);
    }

    public async Task<EffectiveAccessPreview> PreviewNewContactAccessAsync(
        Guid partnerId,
        string contactName,
        string contactEmail,
        ContactAccessSetup setup,
        long? expectedPartnerRevision = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(setup);
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        if (expectedPartnerRevision is not null && partner.AccessRevision != expectedPartnerRevision)
        {
            throw new AccessRevisionConflictException(expectedPartnerRevision.Value, partner.AccessRevision);
        }

        var contact = PartnerContact.Create(Guid.NewGuid(), partnerId, contactName, contactEmail);
        var version = await RequireLevelVersionAsync(setup, cancellationToken).ConfigureAwait(false);
        var assignment = ContactAccessAssignment.Create(
            contact,
            version,
            partner.MaximumScope,
            setup.Adjustments,
            setup.VisibleMenus);

        return new EffectiveAccessPreview(
            assignment.SelectedLevelVersion.Version,
            partner.AccessRevision,
            assignment.SnapshotGrants,
            assignment.VisibleMenus,
            partner.State == PartnerState.Active && assignment.HasEffectiveGrants);
    }

    public async Task<PartnerContact> ConfigureContactAccessAsync(
        Guid partnerId,
        Guid contactId,
        long expectedContactRevision,
        long? expectedAssignmentRevision,
        ContactAccessSetup setup,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default,
        string? name = null,
        string? email = null,
        PartnerContactState? requestedState = null)
    {
        var accessActorId = RequireAdminUserId(changedByAdminUserId, nameof(changedByAdminUserId));
        ArgumentNullException.ThrowIfNull(setup);
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        EnsurePartnerActive(partner);
        var persistedContact = await RequireContactAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        if (persistedContact.AccessRevision != expectedContactRevision)
        {
            throw new AccessRevisionConflictException(expectedContactRevision, persistedContact.AccessRevision);
        }

        var current = await store.FindContactAccessAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        EnsureExpectedAssignmentRevision(current, expectedAssignmentRevision);
        var contact = PartnerContact.Restore(
            persistedContact.Id,
            persistedContact.PartnerId,
            name ?? persistedContact.Name,
            email ?? persistedContact.Email,
            persistedContact.State,
            persistedContact.AccessRevision,
            current);
        var levelVersion = await RequireLevelVersionAsync(setup, cancellationToken).ConfigureAwait(false);

        var assignment = current is null
            ? ContactAccessAssignment.Create(contact, levelVersion, partner.MaximumScope, setup.Adjustments, setup.VisibleMenus)
            : current.Revise(
                expectedAssignmentRevision!.Value,
                levelVersion,
                partner.MaximumScope,
                setup.Adjustments,
                setup.VisibleMenus);
        var hasEffectiveGrants = assignment.SnapshotGrants.Any(partner.MaximumScope.Contains);
        var targetState = requestedState
            ?? (persistedContact.State == PartnerContactState.Blocked
                ? PartnerContactState.Blocked
                : hasEffectiveGrants ? PartnerContactState.Active : PartnerContactState.Pending);
        if (targetState == PartnerContactState.Active && !hasEffectiveGrants)
        {
            throw new InvalidOperationException("A contact needs effective access before activation.");
        }

        if (targetState == PartnerContactState.Active)
        {
            EnsurePartnerActive(partner);
        }

        var revisedContact = PartnerContact.Restore(
            contact.Id,
            contact.PartnerId,
            contact.Name,
            contact.Email,
            targetState,
            checked(contact.AccessRevision + 1),
            assignment);
        await store.SaveContactAccessAsync(
            revisedContact,
            assignment,
            expectedContactRevision,
            expectedAssignmentRevision,
            accessActorId,
            cancellationToken).ConfigureAwait(false);
        return revisedContact;
    }

    public async Task<PartnerContact> UpdateContactProfileAsync(
        Guid partnerId,
        Guid contactId,
        long expectedContactRevision,
        string? name,
        string? email,
        PartnerContactState? state,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default)
    {
        var accessActorId = RequireAdminUserId(changedByAdminUserId, nameof(changedByAdminUserId));
        var partner = await RequirePartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        var contact = await RequireContactAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        if (contact.AccessRevision != expectedContactRevision)
        {
            throw new AccessRevisionConflictException(expectedContactRevision, contact.AccessRevision);
        }

        var access = await store.FindContactAccessAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        var newState = state ?? contact.State;
        var newName = name?.Trim() ?? contact.Name;
        var newEmail = email?.Trim() ?? contact.Email;
        var hasProfileChange = !string.Equals(newName, contact.Name, StringComparison.Ordinal)
            || !string.Equals(newEmail, contact.Email, StringComparison.OrdinalIgnoreCase);
        var hasStateChange = newState != contact.State;
        if (!hasProfileChange && !hasStateChange)
        {
            return contact;
        }

        if (newState == PartnerContactState.Active && hasStateChange)
        {
            EnsurePartnerActive(partner);
            if (access is null || !access.SnapshotGrants.Any(partner.MaximumScope.Contains))
            {
                throw new InvalidOperationException("A contact needs effective access before activation.");
            }
        }

        var revised = PartnerContact.Restore(
            contact.Id,
            contact.PartnerId,
            newName,
            newEmail,
            newState,
            checked(contact.AccessRevision + 1),
            access);
        await store.UpdateContactAsync(revised, expectedContactRevision, accessActorId, cancellationToken)
            .ConfigureAwait(false);
        return revised;
    }

    public async Task<PartnerContact> BlockContactAsync(
        Guid partnerId,
        Guid contactId,
        long expectedContactRevision,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default)
    {
        var accessActorId = RequireAdminUserId(changedByAdminUserId, nameof(changedByAdminUserId));
        var contact = await RequireContactAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        var blocked = contact.Block(expectedContactRevision);
        if (blocked.AccessRevision != contact.AccessRevision)
        {
            await store.UpdateContactAsync(blocked, expectedContactRevision, accessActorId, cancellationToken).ConfigureAwait(false);
        }

        return blocked;
    }

    public async Task<PartnerContact> UnblockContactAsync(
        Guid partnerId,
        Guid contactId,
        long expectedContactRevision,
        Guid changedByAdminUserId,
        CancellationToken cancellationToken = default)
    {
        var accessActorId = RequireAdminUserId(changedByAdminUserId, nameof(changedByAdminUserId));
        var contact = await RequireContactAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false);
        var unblocked = contact.Unblock(expectedContactRevision);
        if (unblocked.AccessRevision != contact.AccessRevision)
        {
            await store.UpdateContactAsync(unblocked, expectedContactRevision, accessActorId, cancellationToken).ConfigureAwait(false);
        }

        return unblocked;
    }

    private async Task<Partner> RequirePartnerAsync(Guid partnerId, CancellationToken cancellationToken) =>
        await store.FindPartnerAsync(partnerId, cancellationToken).ConfigureAwait(false)
        ?? throw new AdministrationEntityNotFoundException("Partner");

    private async Task<PartnerContact> RequireContactAsync(
        Guid partnerId,
        Guid contactId,
        CancellationToken cancellationToken) =>
        await store.FindContactAsync(partnerId, contactId, cancellationToken).ConfigureAwait(false)
        ?? throw new AdministrationEntityNotFoundException("PartnerContact");

    private async Task<AccessLevelVersion> RequireLevelVersionAsync(
        ContactAccessSetup setup,
        CancellationToken cancellationToken) =>
        await store.FindAccessLevelVersionAsync(setup.AccessLevelId, setup.Version, cancellationToken).ConfigureAwait(false)
        ?? throw new AdministrationEntityNotFoundException("AccessLevelVersion");

    private static void EnsurePartnerActive(Partner partner)
    {
        if (partner.State != PartnerState.Active)
        {
            throw new InvalidOperationException("An inactive partner cannot activate a contact or change contact access.");
        }
    }

    private static void EnsureExpectedAssignmentRevision(
        ContactAccessAssignment? current,
        long? expectedAssignmentRevision)
    {
        if (current?.AccessRevision != expectedAssignmentRevision)
        {
            throw new AccessRevisionConflictException(expectedAssignmentRevision, current?.AccessRevision);
        }
    }

    private static Guid RequireAdminUserId(Guid? adminUserId, string parameterName) =>
        adminUserId is { } value && value != Guid.Empty
            ? value
            : throw new ArgumentException("A non-empty administrative user ID is required to save contact access.", parameterName);

    private static void ValidatePage(int page, int pageSize)
    {
        if (page < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(page), "Page must be at least one.");
        }

        if (pageSize is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be between one and one hundred.");
        }
    }
}

public sealed class AdministrationEntityNotFoundException(string entityName)
    : KeyNotFoundException($"{entityName} was not found.")
{
    public string EntityName { get; } = entityName;
}
