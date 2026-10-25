namespace Justina.AdminCore.Administration;

public sealed record PermissionGrant
{
    public PermissionGrant(string moduleKey, string resourceKey, string actionKey)
    {
        ModuleKey = DomainKey.Normalize(moduleKey, nameof(moduleKey));
        ResourceKey = DomainKey.Normalize(resourceKey, nameof(resourceKey));
        ActionKey = DomainKey.Normalize(actionKey, nameof(actionKey));
    }

    public string ModuleKey { get; }

    public string ResourceKey { get; }

    public string ActionKey { get; }
}

public sealed record PermissionAdjustment
{
    public PermissionAdjustment(PermissionGrant grant, bool isGranted)
    {
        ArgumentNullException.ThrowIfNull(grant);
        Grant = grant;
        IsGranted = isGranted;
    }

    public PermissionGrant Grant { get; }

    public bool IsGranted { get; }
}

public sealed class PartnerScope
{
    private readonly IReadOnlyList<PermissionGrant> grants;
    private readonly HashSet<PermissionGrant> grantSet;

    private PartnerScope(IEnumerable<PermissionGrant> grants)
    {
        this.grants = Array.AsReadOnly(grants
            .Distinct()
            .OrderBy(grant => grant.ModuleKey, StringComparer.Ordinal)
            .ThenBy(grant => grant.ResourceKey, StringComparer.Ordinal)
            .ThenBy(grant => grant.ActionKey, StringComparer.Ordinal)
            .ToArray());
        grantSet = this.grants.ToHashSet();
    }

    public IReadOnlyList<PermissionGrant> Grants => grants;

    public static PartnerScope Create(IEnumerable<PermissionGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);
        var materialized = grants.ToArray();
        if (materialized.Any(grant => grant is null))
        {
            throw new ArgumentException("A partner scope cannot contain a null grant.", nameof(grants));
        }

        return new PartnerScope(materialized);
    }

    public bool Contains(PermissionGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return grantSet.Contains(grant);
    }

    public bool Allows(string moduleKey, string resourceKey, string actionKey) =>
        Contains(new PermissionGrant(moduleKey, resourceKey, actionKey));
}
