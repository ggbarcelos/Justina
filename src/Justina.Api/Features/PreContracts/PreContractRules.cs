using Justina.Api.Features.Access;

namespace Justina.Api.Features.PreContracts;

/// <summary>Selection rules for approved contract templates and confirmed minute inputs.</summary>
public static class PreContractRules
{
    public static IReadOnlyList<TemplateRules> FindCompatibleTemplates(
        IEnumerable<TemplateRules> templates,
        string serviceKey,
        string typeKey,
        bool compatibilityMatrixApproved)
    {
        ArgumentNullException.ThrowIfNull(templates);
        if (!compatibilityMatrixApproved
            || string.IsNullOrWhiteSpace(serviceKey)
            || string.IsNullOrWhiteSpace(typeKey))
        {
            return [];
        }

        return templates
            .Where(template => template is ContractTemplate && template.IsActive)
            .Where(template => template.Versions.Any(version =>
                version.IsApproved
                && string.Equals(version.ServiceKey, serviceKey, StringComparison.Ordinal)
                && string.Equals(version.TypeKey, typeKey, StringComparison.Ordinal)))
            .ToArray();
    }

    public static bool CanGenerateAutomatically(
        bool compatibilityMatrixApproved,
        bool templateActive,
        bool versionApproved,
        bool allUsedFieldsConfirmed,
        bool hasGeneratePreContractPermission,
        bool uniqueTemplateSelected = true) =>
        compatibilityMatrixApproved
        && templateActive
        && versionApproved
        && allUsedFieldsConfirmed
        && hasGeneratePreContractPermission
        && uniqueTemplateSelected;

    public static bool IsArtifactState(string state) =>
        string.Equals(state, PreContractStates.Generated, StringComparison.Ordinal);
}
