namespace Justina.AdminCore.ReferenceHost.Catalog;

public sealed record ReferenceCatalog(
    int SchemaVersion,
    string HostKey,
    string HostName,
    IReadOnlyList<ReferenceModule> Modules,
    IReadOnlyList<ReferenceMenu> Menus,
    IReadOnlyList<ReferenceAction> Actions);

public sealed record ReferenceModule(
    string Key,
    string Label,
    IReadOnlyList<ReferenceResource> Resources);

public sealed record ReferenceResource(
    string Key,
    string Label,
    IReadOnlyList<string> ActionKeys);

public sealed record ReferenceMenu(string Key, string Label, string ModuleKey);

public sealed record ReferenceAction(string Key, string Label);
