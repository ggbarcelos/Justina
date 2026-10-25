namespace Justina.Ui.Shared.Administration;

/// <summary>
/// Host-neutral data used to render access configuration. Hosts map their own API contracts to
/// these display models; this assembly does not know how permissions are persisted or enforced.
/// </summary>
public sealed record AdministrationGrant(string ModuleKey, string ResourceKey, string ActionKey);

public sealed record AdministrationLevelOption(
    Guid Id,
    string Name,
    int Version,
    IReadOnlyList<AdministrationGrant> Grants,
    IReadOnlyList<string> VisibleMenus);

public sealed record AdministrationActionOption(
    AdministrationGrant Grant,
    string ModuleName,
    string ResourceName,
    string ActionName,
    bool IsSelected,
    bool IsSelectable,
    string? AvailabilityHint = null);

public sealed record AdministrationMenuOption(string Key, string Name, bool IsSelected, bool IsEnabled = true);

public sealed record AdministrationPermissionToggle(AdministrationGrant Grant, bool IsGranted);

public sealed record AdministrationMenuToggle(string Key, bool IsVisible);

public sealed record AdministrationEffectiveAction(
    AdministrationGrant Grant,
    string ModuleName,
    string ResourceName,
    string ActionName);

public sealed record AdministrationEffectiveMenu(string Key, string Name);

public sealed record EffectiveAccessSummaryModel(
    IReadOnlyList<AdministrationEffectiveAction> Actions,
    IReadOnlyList<AdministrationEffectiveMenu> Menus,
    bool CanActivate,
    long AccessRevision,
    int? SelectedLevelVersion);
