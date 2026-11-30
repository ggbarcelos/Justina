using System.Text.RegularExpressions;

namespace Justina.Api.Features.OpenRouter;

public sealed record OpenRouterModelOption(
    string Id, string Name, string Provider, decimal? PromptPerMillion, decimal? CompletionPerMillion);

public static partial class CurrentModelCatalog
{
    public static OpenRouterModelOption[] Select(IEnumerable<OpenRouterModelOption> models)
    {
        return models
            .Select(model => (Model: model, Family: FamilyAndVersion(model.Id)))
            .Where(item => item.Family is not null)
            .GroupBy(item => (item.Model.Provider, item.Family!.Value.Family))
            .Select(group => group
                .OrderByDescending(item => item.Family!.Value.Version)
                .ThenBy(item => item.Model.Id, StringComparer.Ordinal)
                .First().Model)
            .OrderBy(model => model.Provider, StringComparer.Ordinal)
            .ThenBy(model => model.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static (string Family, Version Version)? FamilyAndVersion(string id)
    {
        var match = ClaudeVersion().Match(id);
        if (match.Success && match.Groups["family"].Value is "haiku" or "sonnet" or "opus" or "fable")
            return (match.Groups["family"].Value, ParseVersion(match.Groups["version"].Value));

        match = GptVersion().Match(id);
        if (match.Success &&
            (!match.Groups["family"].Success || match.Groups["family"].Value is "astra" or "sol" or "terra" or "luna" or "mini" or "nano"))
            return (match.Groups["family"].Success ? match.Groups["family"].Value : "gpt",
                ParseVersion(match.Groups["version"].Value));

        return null;
    }

    private static Version ParseVersion(string value) =>
        Version.Parse(value.Contains('.') ? value : value + ".0");

    [GeneratedRegex(@"^anthropic/claude-(?<family>[a-z]+)-(?<version>\d+(?:\.\d+){0,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex ClaudeVersion();

    [GeneratedRegex(@"^openai/gpt-(?<version>\d+(?:\.\d+){0,2})(?:-(?<family>[a-z]+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex GptVersion();
}
