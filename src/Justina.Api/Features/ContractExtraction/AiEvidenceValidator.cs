namespace Justina.Api.Features.ContractExtraction;

/// <summary>Accepts only model proposals supported by the indicated OCR or native text page.</summary>
public static class AiEvidenceValidator
{
    public static ContractFields Merge(ContractFields local, IReadOnlyList<ContractPageText> pages,
        IEnumerable<ExtractedContractField> proposals, IEnumerable<AiPendingField>? aiPending = null)
    {
        var proposed = proposals.ToArray();
        var candidates = proposed.Where(field =>
            ContractFieldExtractor.IsExtractionField(field.Key) &&
            field.Page > 0 && field.Page <= pages.Count &&
            !string.IsNullOrWhiteSpace(field.Value) && field.Value.Length <= 1000 &&
            !string.IsNullOrWhiteSpace(field.Evidence) && field.Evidence.Length <= 1000 &&
            Contains(field.Evidence, field.Value) &&
            (Contains(pages[field.Page - 1].Text, field.Evidence) ||
             Contains(pages[field.Page - 1].RecognizedText, field.Evidence) ||
             Contains(pages[field.Page - 1].AlternateRecognizedText, field.Evidence)))
            .GroupBy(field => field.Key, StringComparer.Ordinal);

        var validKeys = candidates.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);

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
            if (group.Any(field => !Equivalent(group.Key, field.Value, proposal.Value)) ||
                (hasLocal && !Equivalent(group.Key, existing!.Value, proposal.Value)))
            {
                localByKey.Remove(group.Key);
                conflicts.Add(group.Key);
                reasons[group.Key] = "conflicting";
            }
            else localByKey[group.Key] = proposal;
        }

        // Report unusable proposals without storing their unverified values or evidence.
        foreach (var key in proposed.Where(item => ContractFieldExtractor.IsExtractionField(item.Key))
                     .Select(item => item.Key).Distinct(StringComparer.Ordinal))
            if (!validKeys.Contains(key) && !localByKey.ContainsKey(key) && !reasons.ContainsKey(key))
                reasons[key] = "evidence_invalid";

        var pending = local.Pending.Where(key => !localByKey.ContainsKey(key))
            .Concat(conflicts).Concat(reasons.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new ContractFields(localByKey.Values.OrderBy(field => field.Key, StringComparer.Ordinal).ToArray(), pending, reasons);
    }

    private static bool Contains(string? source, string evidence)
    {
        if (source is null) return false;
        return Normalize(source).Contains(Normalize(evidence), StringComparison.OrdinalIgnoreCase);
    }

    private static bool Equivalent(string key, string left, string right) =>
        string.Equals(NormalizeComparable(left), NormalizeComparable(right), StringComparison.OrdinalIgnoreCase) ||
        (key is "contract_amount" or "current_balance" &&
         TryMoney(left, out var leftAmount) && TryMoney(right, out var rightAmount) && leftAmount == rightAmount);

    private static bool TryMoney(string value, out decimal amount)
    {
        var text = Normalize(value);
        if (!System.Text.RegularExpressions.Regex.IsMatch(text,
            @"^(?:R\$\s*)?(?:\d{1,3}(?:\.\d{3})+|\d+)(?:,\d{2})?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            amount = 0;
            return false;
        }
        text = System.Text.RegularExpressions.Regex.Replace(text, @"^R\$\s*", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return decimal.TryParse(text, System.Globalization.NumberStyles.AllowThousands | System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.GetCultureInfo("pt-BR"), out amount);
    }

    private static string NormalizeComparable(string value) =>
        System.Text.RegularExpressions.Regex.Replace(Normalize(value), @"(?<=\p{L})\.(?=\p{L}|\s|$)", "");

    private static string Normalize(string text) => string.Join(' ',
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
