namespace Justina.Api.Features.ContractExtraction;

/// <summary>Accepts only model proposals supported by the indicated OCR or native text page.</summary>
public static class AiEvidenceValidator
{
    public static ContractFields Merge(ContractFields local, IReadOnlyList<ContractPageText> pages,
        IEnumerable<ExtractedContractField> proposals)
    {
        var candidates = proposals.Where(field =>
            ContractFieldExtractor.IsReviewField(field.Key) &&
            field.Page > 0 && field.Page <= pages.Count &&
            !string.IsNullOrWhiteSpace(field.Value) && field.Value.Length <= 1000 &&
            !string.IsNullOrWhiteSpace(field.Evidence) && field.Evidence.Length <= 1000 &&
            Contains(field.Evidence, field.Value) &&
            (Contains(pages[field.Page - 1].Text, field.Evidence) ||
             Contains(pages[field.Page - 1].RecognizedText, field.Evidence)))
            .GroupBy(field => field.Key, StringComparer.Ordinal).ToArray();
        var conflicts = candidates
            .Where(group => group.Select(field => field.Value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var accepted = candidates
            .Where(group => group.Select(field => field.Value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .Select(group => group.First())
            .ToDictionary(field => field.Key, StringComparer.Ordinal);

        var localByKey = local.Extracted.ToDictionary(field => field.Key, StringComparer.Ordinal);
        foreach (var key in conflicts) localByKey.Remove(key);
        foreach (var (key, proposal) in accepted)
        {
            if (localByKey.TryGetValue(key, out var existing))
            {
                if (!string.Equals(existing.Value.Trim(), proposal.Value.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    localByKey.Remove(key);
                    conflicts.Add(key);
                }
            }
            else localByKey[key] = proposal;
        }

        var pending = local.Pending.Where(key => !localByKey.ContainsKey(key))
            .Concat(conflicts).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new ContractFields(localByKey.Values.OrderBy(field => field.Key, StringComparer.Ordinal).ToArray(), pending);
    }

    private static bool Contains(string? source, string evidence)
    {
        if (source is null) return false;
        return Normalize(source).Contains(Normalize(evidence), StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string text) => string.Join(' ',
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
