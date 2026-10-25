namespace Justina.AdminCore.Administration;

public sealed class AccessLevelDefinition
{
    private readonly List<AccessLevelVersion> versions = [];

    private AccessLevelDefinition(Guid id, string name)
    {
        Id = id;
        Name = name.Trim();
    }

    public Guid Id { get; }

    public string Name { get; }

    public IReadOnlyList<AccessLevelVersion> Versions => versions.AsReadOnly();

    public static AccessLevelDefinition Create(Guid id, string name)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Access level ID cannot be empty.", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new AccessLevelDefinition(id, name);
    }

    public AccessLevelVersion AddVersion(IEnumerable<PermissionGrant> grants, IEnumerable<string> visibleMenus)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(visibleMenus);
        var grantSnapshot = grants.ToArray();
        if (grantSnapshot.Any(grant => grant is null))
        {
            throw new ArgumentException("An access level cannot contain a null permission.", nameof(grants));
        }

        var menuSnapshot = AccessMenu.Normalize(visibleMenus);
        var version = new AccessLevelVersion(Id, checked(versions.Count + 1), grantSnapshot, menuSnapshot);
        versions.Add(version);
        return version;
    }
}

public sealed class AccessLevelVersion
{
    internal AccessLevelVersion(
        Guid definitionId,
        int version,
        IEnumerable<PermissionGrant> grants,
        IEnumerable<string> visibleMenus)
    {
        DefinitionId = definitionId;
        Version = version;
        Grants = Array.AsReadOnly(grants.Distinct().ToArray());
        VisibleMenus = Array.AsReadOnly(AccessMenu.Normalize(visibleMenus));
    }

    public Guid DefinitionId { get; }

    public int Version { get; }

    public IReadOnlyList<PermissionGrant> Grants { get; }

    public IReadOnlyList<string> VisibleMenus { get; }
}

internal static class AccessMenu
{
    public static string[] Normalize(IEnumerable<string> menus)
    {
        ArgumentNullException.ThrowIfNull(menus);
        var normalized = menus.Select(menu => DomainKey.Normalize(menu, nameof(menus)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return normalized;
    }
}
