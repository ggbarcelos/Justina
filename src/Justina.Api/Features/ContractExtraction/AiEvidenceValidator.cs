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
            .GroupBy(field => field.Key, StringComparer.Ordinal);

        var localByKey = local.Extracted.ToDictionary(field => field.Key, StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in candidates)
        {
            var proposal = group.First();
            var hasLocal = localByKey.TryGetValue(group.Key, out var existing);
            if (group.Any(field => !Equivalent(field.Value, proposal.Value)) ||
                (hasLocal && !Equivalent(existing!.Value, proposal.Value)))
            {
                localByKey.Remove(group.Key);
                conflicts.Add(group.Key);
            }
            else if (!hasLocal) localByKey.Add(group.Key, proposal);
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

    private static bool Equivalent(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string text) => string.Join(' ',
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
