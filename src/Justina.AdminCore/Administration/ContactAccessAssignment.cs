namespace Justina.AdminCore.Administration;

public sealed class ContactAccessAssignment
{
    private ContactAccessAssignment(
        Guid id,
        Guid contactId,
        Guid partnerId,
        AccessLevelVersion selectedLevelVersion,
        PartnerScope partnerScope,
        IEnumerable<PermissionGrant> snapshotGrants,
        IEnumerable<string> visibleMenus,
        long accessRevision)
    {
        Id = id;
        ContactId = contactId;
        PartnerId = partnerId;
        SelectedLevelVersion = selectedLevelVersion;
        PartnerScope = partnerScope;
        SnapshotGrants = Array.AsReadOnly(snapshotGrants
            .Distinct()
            .OrderBy(grant => grant.ModuleKey, StringComparer.Ordinal)
            .ThenBy(grant => grant.ResourceKey, StringComparer.Ordinal)
            .ThenBy(grant => grant.ActionKey, StringComparer.Ordinal)
            .ToArray());
        VisibleMenus = Array.AsReadOnly(AccessMenu.Normalize(visibleMenus));
        AccessRevision = accessRevision;
    }

    public Guid Id { get; }

    public Guid ContactId { get; }

    public Guid PartnerId { get; }

    public AccessLevelVersion SelectedLevelVersion { get; }

    public IReadOnlyList<PermissionGrant> SnapshotGrants { get; }

    public IReadOnlyList<string> VisibleMenus { get; }

    public long AccessRevision { get; }

    public bool HasEffectiveGrants => SnapshotGrants.Count > 0;

    private PartnerScope PartnerScope { get; }

    public static ContactAccessAssignment Create(
        PartnerContact contact,
        AccessLevelVersion selectedLevelVersion,
        PartnerScope partnerScope,
        IEnumerable<PermissionAdjustment> adjustments,
        IEnumerable<string> visibleMenus)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(selectedLevelVersion);
        ArgumentNullException.ThrowIfNull(partnerScope);
        ArgumentNullException.ThrowIfNull(adjustments);
        ArgumentNullException.ThrowIfNull(visibleMenus);

        var selectedGrants = selectedLevelVersion.Grants.ToArray();
        EnsureWithinScope(selectedGrants, partnerScope);
        var effectiveGrants = ApplyAdjustments(selectedGrants, adjustments, partnerScope);
        return new ContactAccessAssignment(
            Guid.NewGuid(),
            contact.Id,
            contact.PartnerId,
            selectedLevelVersion,
            partnerScope,
            effectiveGrants,
            visibleMenus,
            1);
    }

    /// <summary>
    /// Restores an assignment snapshot read from the host store. The supplied scope must contain
    /// every persisted grant; hosts that have reduced a partner's current scope may include the
    /// historical snapshot grants when building this scope, then pass the current scope to
    /// <see cref="Revise(long, AccessLevelVersion, PartnerScope, IEnumerable{PermissionAdjustment}, IEnumerable{string})"/>
    /// when saving a new revision. Runtime authorization must always check the current partner scope.
    /// </summary>
    public static ContactAccessAssignment Restore(
        Guid id,
        Guid contactId,
        Guid partnerId,
        AccessLevelVersion selectedLevelVersion,
        PartnerScope partnerScope,
        IEnumerable<PermissionGrant> snapshotGrants,
        IEnumerable<string> visibleMenus,
        long accessRevision)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Access assignment ID cannot be empty.", nameof(id));
        }

        if (contactId == Guid.Empty)
        {
            throw new ArgumentException("Contact ID cannot be empty.", nameof(contactId));
        }

        if (partnerId == Guid.Empty)
        {
            throw new ArgumentException("Partner ID cannot be empty.", nameof(partnerId));
        }

        ArgumentNullException.ThrowIfNull(selectedLevelVersion);
        ArgumentNullException.ThrowIfNull(partnerScope);
        ArgumentNullException.ThrowIfNull(snapshotGrants);
        ArgumentNullException.ThrowIfNull(visibleMenus);
        if (accessRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(accessRevision));
        }

        var grants = snapshotGrants.ToArray();
        if (grants.Any(grant => grant is null))
        {
            throw new ArgumentException("An access snapshot cannot contain null permissions.", nameof(snapshotGrants));
        }

        if (grants.Distinct().Count() != grants.Length)
        {
            throw new ArgumentException("An access snapshot cannot contain duplicate permissions.", nameof(snapshotGrants));
        }

        if (grants.Any(grant => !partnerScope.Contains(grant)))
        {
            throw new InvalidOperationException("A restored access snapshot must be covered by its supplied scope.");
        }

        var menus = AccessMenu.Normalize(visibleMenus);
        return new ContactAccessAssignment(
            id,
            contactId,
            partnerId,
            selectedLevelVersion,
            partnerScope,
            grants,
            menus,
            accessRevision);
    }

    public ContactAccessAssignment Revise(
        long expectedRevision,
        IEnumerable<PermissionAdjustment> adjustments,
        IEnumerable<string> visibleMenus) =>
        Revise(expectedRevision, SelectedLevelVersion, PartnerScope, adjustments, visibleMenus);

    public ContactAccessAssignment Revise(
        long expectedRevision,
        AccessLevelVersion selectedLevelVersion,
        PartnerScope currentPartnerScope,
        IEnumerable<PermissionAdjustment> adjustments,
        IEnumerable<string> visibleMenus)
    {
        if (expectedRevision != AccessRevision)
        {
            throw new AccessRevisionConflictException(expectedRevision, AccessRevision);
        }

        ArgumentNullException.ThrowIfNull(selectedLevelVersion);
        ArgumentNullException.ThrowIfNull(currentPartnerScope);
        ArgumentNullException.ThrowIfNull(adjustments);
        ArgumentNullException.ThrowIfNull(visibleMenus);
        var changingLevel = selectedLevelVersion.DefinitionId != SelectedLevelVersion.DefinitionId
            || selectedLevelVersion.Version != SelectedLevelVersion.Version;
        var startingGrants = changingLevel
            ? selectedLevelVersion.Grants
            : SnapshotGrants.Where(currentPartnerScope.Contains).ToArray();
        EnsureWithinScope(startingGrants, currentPartnerScope);
        var effectiveGrants = ApplyAdjustments(startingGrants, adjustments, currentPartnerScope);
        return new ContactAccessAssignment(
            Id,
            ContactId,
            PartnerId,
            selectedLevelVersion,
            currentPartnerScope,
            effectiveGrants,
            visibleMenus,
            checked(AccessRevision + 1));
    }

    public bool Allows(string resourceKey, string actionKey)
    {
        var resource = DomainKey.Normalize(resourceKey, nameof(resourceKey));
        var action = DomainKey.Normalize(actionKey, nameof(actionKey));
        return SnapshotGrants.Any(grant =>
            string.Equals(grant.ResourceKey, resource, StringComparison.Ordinal)
            && string.Equals(grant.ActionKey, action, StringComparison.Ordinal));
    }

    public bool Allows(string moduleKey, string resourceKey, string actionKey) =>
        SnapshotGrants.Contains(new PermissionGrant(moduleKey, resourceKey, actionKey));

    private static PermissionGrant[] ApplyAdjustments(
        IEnumerable<PermissionGrant> startingGrants,
        IEnumerable<PermissionAdjustment> adjustments,
        PartnerScope partnerScope)
    {
        var effective = startingGrants.ToDictionary(grant => grant);
        var adjusted = new HashSet<PermissionGrant>();
        foreach (var adjustment in adjustments)
        {
            if (adjustment is null)
            {
                throw new ArgumentException("Permission adjustments cannot contain null entries.", nameof(adjustments));
            }

            if (!adjusted.Add(adjustment.Grant))
            {
                throw new ArgumentException("A permission can be adjusted only once per revision.", nameof(adjustments));
            }

            if (adjustment.IsGranted)
            {
                if (!partnerScope.Contains(adjustment.Grant))
                {
                    throw new InvalidOperationException("An effective grant cannot exceed the partner scope.");
                }

                effective[adjustment.Grant] = adjustment.Grant;
            }
            else
            {
                effective.Remove(adjustment.Grant);
            }
        }

        EnsureWithinScope(effective.Keys, partnerScope);
        return effective.Keys.ToArray();
    }

    private static void EnsureWithinScope(IEnumerable<PermissionGrant> grants, PartnerScope partnerScope)
    {
        if (grants.Any(grant => !partnerScope.Contains(grant)))
        {
            throw new InvalidOperationException("An effective grant cannot exceed the partner scope.");
        }
    }
}
