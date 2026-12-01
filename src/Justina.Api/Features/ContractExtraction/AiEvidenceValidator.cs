namespace Justina.Api.Features.ContractExtraction;

/// <summary>Accepts only model proposals supported by the indicated OCR or native text page.</summary>
public static class AiEvidenceValidator
{
    public static ContractFields Merge(ContractFields local, IReadOnlyList<ContractPageText> pages,
        IEnumerable<ExtractedContractField> proposals, IEnumerable<AiPendingField>? aiPending = null)
    {
        var candidates = proposals.Where(field =>
            ContractFieldExtractor.IsExtractionField(field.Key) &&
            field.Page > 0 && field.Page <= pages.Count &&
            !string.IsNullOrWhiteSpace(field.Value) && field.Value.Length <= 1000 &&
            !string.IsNullOrWhiteSpace(field.Evidence) && field.Evidence.Length <= 1000 &&
            Contains(field.Evidence, field.Value) &&
            (Contains(pages[field.Page - 1].Text, field.Evidence) ||
             Contains(pages[field.Page - 1].RecognizedText, field.Evidence)))
            .GroupBy(field => field.Key, StringComparer.Ordinal);

        var localByKey = local.Extracted.ToDictionary(field => field.Key, StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var reasons = (aiPending ?? []).Where(item => ContractFieldExtractor.IsExtractionField(item.Key) &&
                item.Reason is "absent" or "unreadable" or "ambiguous" or "conflicting")
            .GroupBy(item => item.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Reason).Distinct().Count() == 1
                ? group.First().Reason : "ambiguous", StringComparer.Ordinal);
        foreach (var key in reasons.Keys) localByKey.Remove(key);
        foreach (var group in candidates)
        {
            if (reasons.ContainsKey(group.Key))
            {
                reasons[group.Key] = "ambiguous";
                continue;
            }
            var proposal = group.First();
            var hasLocal = localByKey.TryGetValue(group.Key, out var existing);
            if (group.Any(field => !Equivalent(field.Value, proposal.Value)) ||
                (hasLocal && !Equivalent(existing!.Value, proposal.Value)))
            {
                localByKey.Remove(group.Key);
                conflicts.Add(group.Key);
                reasons[group.Key] = "conflicting";
            }
            else localByKey[group.Key] = proposal;
        }

        var pending = local.Pending.Where(key => !localByKey.ContainsKey(key))
            .Concat(conflicts).Concat(reasons.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new ContractFields(localByKey.Values.OrderBy(field => field.Key, StringComparer.Ordinal).ToArray(), pending, reasons);
    }

    private static bool Contains(string? source, string evidence)
    {
        if (source is null) return false;
        return Normalize(source).Contains(Normalize(evidence), StringComparison.OrdinalIgnoreCase);
    }

    private static bool Equivalent(string left, string right) =>
        string.Equals(NormalizeComparable(left), NormalizeComparable(right), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeComparable(string value) =>
        System.Text.RegularExpressions.Regex.Replace(Normalize(value), @"(?<=\p{L})\.(?=\p{L}|\s|$)", "");

    private static string Normalize(string text) => string.Join(' ',
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
