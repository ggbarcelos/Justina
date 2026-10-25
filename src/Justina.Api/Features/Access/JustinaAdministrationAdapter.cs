using Justina.AdminCore.Administration;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.Features.Access;

public sealed record JustinaModuleDefinition(string Key, string DisplayName);

public sealed record JustinaResourceDefinition(string ModuleKey, string Key, string DisplayName);

public sealed record JustinaActionDefinition(
    PermissionGrant Grant,
    string DisplayName,
    bool IsEnabled,
    bool IsPartnerAssignable);

public sealed record JustinaMenuDefinition(string Key, string DisplayName, bool IsEnabled);

public sealed record JustinaAccessLevelSeed(
    Guid DefinitionId,
    Guid VersionId,
    string Name,
    IReadOnlyList<PermissionGrant> Grants,
    IReadOnlyList<string> VisibleMenus);

/// <summary>
/// Host-owned Justina catalog. Menu keys are navigation hints only; authorization always checks
/// an action grant and the partner's current maximum scope.
/// </summary>
public sealed class JustinaAdministrationCatalog
{
    public static class ModuleKeys
    {
        public const string Leads = "leads";
        public const string Meetings = "meetings";
        public const string Proposals = "proposals";
        public const string Ai = "ai";
        public const string Documents = "documents";
    }

    public static class ResourceKeys
    {
        public const string Lead = "lead";
        public const string Meeting = "meeting";
        public const string Proposal = "proposal";
        public const string AiWorkflow = "workflow";
        public const string Document = "document";
    }

    public static class ActionKeys
    {
        public const string CreateLead = "create";
        public const string ReadLead = "read";
        public const string UploadDocument = "upload";
        public const string ReadDocument = "read";
        public const string ConsultMeeting = "consult";
        public const string ConfirmMeeting = "confirm";
        public const string RescheduleMeeting = "reschedule";
        public const string ManageMeetingRecords = "records.manage";
        public const string RecordExternalProposalResponse = "response.record.external";
        public const string GenerateMinutes = "minutes.generate";
        public const string GeneratePreContract = "precontract.generate";
        public const string ExtractDocument = "extract";
    }

    public static class MenuKeys
    {
        public const string Leads = "leads";
        public const string Meetings = "meetings";
        public const string Proposals = "proposals";
        public const string Minutes = "minutes";
        public const string PreContracts = "pre-contracts";
        public const string Documents = "documents";
    }

    private static readonly IReadOnlyList<JustinaModuleDefinition> modules = Array.AsReadOnly<JustinaModuleDefinition>(
    [
        new(ModuleKeys.Leads, "Leads"),
        new(ModuleKeys.Meetings, "Meetings"),
        new(ModuleKeys.Proposals, "Proposals"),
        new(ModuleKeys.Ai, "AI"),
        new(ModuleKeys.Documents, "Documents")
    ]);

    private static readonly IReadOnlyList<JustinaResourceDefinition> resources = Array.AsReadOnly<JustinaResourceDefinition>(
    [
        new(ModuleKeys.Leads, ResourceKeys.Lead, "Lead"),
        new(ModuleKeys.Meetings, ResourceKeys.Meeting, "Meeting"),
        new(ModuleKeys.Proposals, ResourceKeys.Proposal, "Proposal"),
        new(ModuleKeys.Ai, ResourceKeys.AiWorkflow, "AI workflow"),
        new(ModuleKeys.Ai, ResourceKeys.Document, "Document"),
        new(ModuleKeys.Documents, ResourceKeys.Document, "Document")
    ]);

    private static readonly IReadOnlyList<JustinaActionDefinition> actions = Array.AsReadOnly<JustinaActionDefinition>(
    [
        Define(ModuleKeys.Leads, ResourceKeys.Lead, ActionKeys.CreateLead, "Create lead"),
        Define(ModuleKeys.Leads, ResourceKeys.Lead, ActionKeys.ReadLead, "Read leads"),
        Define(ModuleKeys.Documents, ResourceKeys.Document, ActionKeys.UploadDocument, "Upload documents"),
        Define(ModuleKeys.Documents, ResourceKeys.Document, ActionKeys.ReadDocument, "Read documents"),
        Define(ModuleKeys.Meetings, ResourceKeys.Meeting, ActionKeys.ConsultMeeting, "Consult meeting"),
        Define(ModuleKeys.Meetings, ResourceKeys.Meeting, ActionKeys.ConfirmMeeting, "Confirm meeting"),
        Define(ModuleKeys.Meetings, ResourceKeys.Meeting, ActionKeys.RescheduleMeeting, "Reschedule meeting"),
        Define(
            ModuleKeys.Meetings,
            ResourceKeys.Meeting,
            ActionKeys.ManageMeetingRecords,
            "Manage meeting records",
            isEnabled: false,
            isPartnerAssignable: false),
        Define(ModuleKeys.Proposals, ResourceKeys.Proposal, ActionKeys.RecordExternalProposalResponse, "Record external proposal response"),
        Define(
            ModuleKeys.Ai,
            ResourceKeys.AiWorkflow,
            ActionKeys.GenerateMinutes,
            "Generate minutes",
            isEnabled: false,
            isPartnerAssignable: false),
        Define(
            ModuleKeys.Ai,
            ResourceKeys.AiWorkflow,
            ActionKeys.GeneratePreContract,
            "Generate pre-contract",
            isEnabled: false,
            isPartnerAssignable: false),
        new(
            new PermissionGrant(ModuleKeys.Ai, ResourceKeys.Document, ActionKeys.ExtractDocument),
            "Extract document",
            IsEnabled: false,
            IsPartnerAssignable: false)
    ]);

    private static readonly IReadOnlyList<JustinaMenuDefinition> menus = Array.AsReadOnly<JustinaMenuDefinition>(
    [
        new(MenuKeys.Leads, "Leads", IsEnabled: true),
        new(MenuKeys.Meetings, "Meetings", IsEnabled: true),
        new(MenuKeys.Proposals, "Proposals", IsEnabled: true),
        new(MenuKeys.Minutes, "Minutes", IsEnabled: true),
        new(MenuKeys.PreContracts, "Pre-contracts", IsEnabled: true),
        new(MenuKeys.Documents, "Documents", IsEnabled: true)
    ]);

    private static readonly IReadOnlyList<JustinaAccessLevelSeed> initialAccessLevels = Array.AsReadOnly<JustinaAccessLevelSeed>(
    [
        EmptyLevel(
            Guid.Parse("40f38dce-1c23-4e02-b654-6ef6126a0e01"),
            Guid.Parse("40f38dce-1c23-4e02-b654-6ef6126a0e11"),
            "Operacional"),
        EmptyLevel(
            Guid.Parse("40f38dce-1c23-4e02-b654-6ef6126a0e02"),
            Guid.Parse("40f38dce-1c23-4e02-b654-6ef6126a0e12"),
            "Consulta")
    ]);

    public static JustinaAdministrationCatalog Default { get; } = new();

    private JustinaAdministrationCatalog()
    {
    }

    public IReadOnlyList<JustinaModuleDefinition> Modules => modules;

    public IReadOnlyList<JustinaResourceDefinition> Resources => resources;

    public IReadOnlyList<JustinaActionDefinition> Actions => actions;

    public IReadOnlyList<JustinaMenuDefinition> Menus => menus;

    public IReadOnlyList<JustinaAccessLevelSeed> InitialAccessLevels => initialAccessLevels;

    public bool CanGrantToPartner(PermissionGrant grant) =>
        actions.Any(action => action.IsEnabled
            && action.IsPartnerAssignable
            && action.Grant == grant);

    public bool ContainsMenu(string menuKey) =>
        !string.IsNullOrWhiteSpace(menuKey)
        && menus.Any(menu => menu.IsEnabled
            && string.Equals(menu.Key, menuKey.Trim().ToLowerInvariant(), StringComparison.Ordinal));

    public bool HasModule(string moduleKey) =>
        !string.IsNullOrWhiteSpace(moduleKey)
        && modules.Any(module => string.Equals(module.Key, moduleKey.Trim().ToLowerInvariant(), StringComparison.Ordinal));

    public bool HasResource(string moduleKey, string resourceKey) =>
        !string.IsNullOrWhiteSpace(moduleKey)
        && !string.IsNullOrWhiteSpace(resourceKey)
        && resources.Any(resource =>
            string.Equals(resource.ModuleKey, moduleKey.Trim().ToLowerInvariant(), StringComparison.Ordinal)
            && string.Equals(resource.Key, resourceKey.Trim().ToLowerInvariant(), StringComparison.Ordinal));

    private static JustinaActionDefinition Define(
        string moduleKey,
        string resourceKey,
        string actionKey,
        string displayName,
        bool isEnabled = true,
        bool isPartnerAssignable = true) =>
        new(new PermissionGrant(moduleKey, resourceKey, actionKey), displayName, isEnabled, isPartnerAssignable);

    private static JustinaAccessLevelSeed EmptyLevel(Guid definitionId, Guid versionId, string name) =>
        new(
            definitionId,
            versionId,
            name,
            Array.AsReadOnly(Array.Empty<PermissionGrant>()),
            Array.AsReadOnly(Array.Empty<string>()));
}

public static class JustinaAdministrationServiceCollectionExtensions
{
    public static IServiceCollection AddJustinaAdministration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(JustinaAdministrationCatalog.Default);
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddScoped<InitialAccessLevelSeeder>();
        services.TryAddScoped<IAdministrationStore, EfAdministrationStore>();
        services.TryAddScoped<AdministrationService>();
        services.TryAddScoped<JustinaPartnerAccessAuthorizationPolicy>();
        return services;
    }
}

internal sealed class InitialAccessLevelSeeder(
    JustinaDbContext dbContext,
    JustinaAdministrationCatalog catalog,
    TimeProvider timeProvider)
{
    private bool isSeeded;

    public async Task EnsureSeededAsync(CancellationToken cancellationToken)
    {
        if (isSeeded)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var level in catalog.InitialAccessLevels)
        {
            await dbContext.Database.ExecuteSqlAsync($"""
                INSERT INTO justina.access_level_definitions
                    (id, name, is_active, revision, created_at, updated_at)
                VALUES ({level.DefinitionId}, {level.Name}, TRUE, 1, {now}, {now})
                ON CONFLICT DO NOTHING;
                """, cancellationToken).ConfigureAwait(false);
            await dbContext.Database.ExecuteSqlAsync($"""
                INSERT INTO justina.access_level_versions
                    (id, definition_id, version, created_by_user_id, created_at)
                VALUES ({level.VersionId}, {level.DefinitionId}, 1, NULL, {now})
                ON CONFLICT DO NOTHING;
                """, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        isSeeded = true;
    }
}
