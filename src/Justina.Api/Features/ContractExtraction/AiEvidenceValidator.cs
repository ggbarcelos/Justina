namespace Justina.Api.Features.ContractExtraction;

/// <summary>Accepts only model proposals supported by the indicated OCR or native text page.</summary>
public static class AiEvidenceValidator
{
    public sealed record MergeResult(ContractFields Fields, IReadOnlyList<ExtractedContractField> AcceptedAiFields);

    public static ContractFields Merge(ContractFields local, IReadOnlyList<ContractPageText> pages,
        IEnumerable<ExtractedContractField> proposals, IEnumerable<AiPendingField>? aiPending = null)
        => MergeWithDiagnostics(local, pages, proposals, aiPending).Fields;

    public static MergeResult MergeWithDiagnostics(ContractFields local, IReadOnlyList<ContractPageText> pages,
        IEnumerable<ExtractedContractField> proposals, IEnumerable<AiPendingField>? aiPending = null)
    {
        var proposed = proposals.ToArray();
        var candidates = proposed.Select(field => ValidateAndLocate(field, pages))
            .OfType<ExtractedContractField>()
            .GroupBy(field => field.Key, StringComparer.Ordinal);

        var validKeys = candidates.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);

        var localByKey = local.Extracted.ToDictionary(field => field.Key, StringComparer.Ordinal);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var acceptedAiFields = new List<ExtractedContractField>();
        var reasons = (aiPending ?? []).Where(item => ContractFieldExtractor.IsExtractionField(item.Key) &&
                item.Reason is "absent" or "unreadable" or "ambiguous" or "conflicting")
            .GroupBy(item => item.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Reason).Distinct().Count() == 1
                ? group.First().Reason : "ambiguous", StringComparer.Ordinal);
        foreach (var (key, reason) in reasons.ToArray())
        {
            // An omission by the model does not invalidate a literal result from the local reader.
            // A simultaneous AI proposal and pending reason is still treated as inconsistent.
            if (reason == "absent" && !proposed.Any(field => field.Key == key) &&
                localByKey.TryGetValue(key, out var localField) && ValidateAndLocate(localField, pages) is { } verified)
            {
                localByKey[key] = verified;
                reasons.Remove(key);
            }
            else localByKey.Remove(key);
        }
        foreach (var group in candidates)
        {
            if (reasons.ContainsKey(group.Key))
            {
                reasons[group.Key] = "ambiguous";
                continue;
            }
            var proposal = group.First();
            var hasLocal = localByKey.TryGetValue(group.Key, out var existing);
            if (group.Any(field => HasAmbiguousOcrIdentifier(field, pages[field.Page - 1])) ||
                group.Any(field => !Equivalent(group.Key, field.Value, proposal.Value)) ||
                (hasLocal && !Equivalent(group.Key, existing!.Value, proposal.Value)))
            {
                localByKey.Remove(group.Key);
                conflicts.Add(group.Key);
                reasons[group.Key] = "conflicting";
            }
            else
            {
                localByKey[group.Key] = proposal;
                acceptedAiFields.Add(proposal);
            }
        }

        // Report unusable proposals without storing their unverified values or evidence.
        foreach (var key in proposed.Where(item => ContractFieldExtractor.IsExtractionField(item.Key))
                     .Select(item => item.Key).Distinct(StringComparer.Ordinal))
            if (!validKeys.Contains(key) && !localByKey.ContainsKey(key) && !reasons.ContainsKey(key))
                reasons[key] = "evidence_invalid";

        if (ContractFieldExtractor.ReadPurposeOptions(pages) is (true, null))
        {
            localByKey.Remove("purpose");
            reasons["purpose"] = "ambiguous";
        }
        foreach (var (key, reason) in local.PendingReasons ?? new Dictionary<string, string>())
        {
            if (reason != "conflicting") continue;
            localByKey.Remove(key);
            reasons[key] = reason;
        }

        var pending = local.Pending.Where(key => !localByKey.ContainsKey(key))
            .Concat(conflicts).Concat(reasons.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var retained = VerifiedCandidates(pages, (local.Candidates ?? [])
            .Concat(local.Extracted).Concat(candidates.SelectMany(group => group))
            .Where(field => pending.Contains(field.Key, StringComparer.Ordinal)));
        var fields = new ContractFields(localByKey.Values.OrderBy(field => field.Key, StringComparer.Ordinal).ToArray(),
            pending, reasons, local.AiUnavailable, retained);
        var finalByKey = fields.Extracted.ToDictionary(field => field.Key, StringComparer.Ordinal);
        var accepted = acceptedAiFields.DistinctBy(field => field.Key, StringComparer.Ordinal)
            .Where(field => finalByKey.TryGetValue(field.Key, out var final) &&
                Equivalent(field.Key, field.Value, final.Value)).ToArray();
        return new MergeResult(fields, accepted);
    }

    internal static ExtractedContractField[] VerifiedCandidates(IReadOnlyList<ContractPageText> pages,
        IEnumerable<ExtractedContractField> candidates) =>
        candidates.Select(field => ValidateAndLocate(field, pages)).OfType<ExtractedContractField>()
            .Distinct().Take(100).ToArray();

    private static ExtractedContractField? ValidateAndLocate(ExtractedContractField field, IReadOnlyList<ContractPageText> pages)
    {
        if (!ContractFieldExtractor.IsExtractionField(field.Key) ||
            string.IsNullOrWhiteSpace(field.Value) || field.Value.Length > 1000 ||
            string.IsNullOrWhiteSpace(field.Evidence) || field.Evidence.Length > 1000 ||
            !Contains(field.Evidence, field.Value)) return null;
        if (field.Page > 0 && field.Page <= pages.Count && PageContains(pages[field.Page - 1], field.Evidence))
            return field;

        // Repair only a page number, and only when the literal evidence identifies one page uniquely.
        var matches = Enumerable.Range(0, pages.Count).Where(index => PageContains(pages[index], field.Evidence)).Take(2).ToArray();
        return matches.Length == 1 ? field with { Page = matches[0] + 1 } : null;
    }

    private static bool PageContains(ContractPageText page, string evidence) =>
        Contains(page.Text, evidence) || Contains(page.RawText, evidence) ||
        page.OpticalReadings().Any(text => Contains(text, evidence));

    private static bool HasAmbiguousOcrIdentifier(ExtractedContractField field, ContractPageText page)
    {
        if (field.Key != "contract_number" || !string.IsNullOrWhiteSpace(page.Text) ||
            page.RecognizedText is null || page.AlternateRecognizedText is null ||
            field.Value.Length < 9 || field.Value.Length > 30 || !field.Value.All(char.IsAsciiDigit)) return false;

        static HashSet<string> Numbers(string text) => System.Text.RegularExpressions.Regex.Matches(text, @"\d{7,30}")
            .Select(match => match.Value).ToHashSet(StringComparer.Ordinal);
        var primary = Numbers(page.RecognizedText);
        var alternate = Numbers(page.AlternateRecognizedText);
        if (!primary.Contains(field.Value) || alternate.Contains(field.Value)) return false;
        return alternate.Any(value => primary.Contains(value) && value.Length >= 7 &&
            field.Value.Length - value.Length is 1 or 2 && field.Value.EndsWith(value, StringComparison.Ordinal));
    }

    private static bool Contains(string? source, string evidence)
    {
        if (source is null) return false;
        return Normalize(source).Contains(Normalize(evidence), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Equivalent(string key, string left, string right) =>
        string.Equals(NormalizeComparable(left), NormalizeComparable(right), StringComparison.OrdinalIgnoreCase) ||
        (key is "contract_amount" or "current_balance" &&
         TryMoney(left, out var leftAmount) && TryMoney(right, out var rightAmount) && leftAmount == rightAmount) ||
        (key is "contract_interest_period" && ContractFieldExtractor.EquivalentInterestPeriods(left, right)) ||
        (key is "interest_regime" && ContractAnalysisReadiness.ExplicitFixedRate(left) && ContractAnalysisReadiness.ExplicitFixedRate(right));

    internal static bool ContainsEvidence(string? source, string evidence) => Contains(source, evidence);

    internal static bool TryMoney(string value, out decimal amount)
    {
        var text = Normalize(value);
        if (!System.Text.RegularExpressions.Regex.IsMatch(text,
            @"^(?:R\$\s*)?(?:\d{1,3}(?:[. ]\d{3})+|\d+)(?:, ?\d{2})?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            amount = 0;
            return false;
        }
        text = System.Text.RegularExpressions.Regex.Replace(text, @"^R\$\s*", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            .Replace(" ", "", StringComparison.Ordinal);
        return decimal.TryParse(text, System.Globalization.NumberStyles.AllowThousands | System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.GetCultureInfo("pt-BR"), out amount);
    }

    private static string NormalizeComparable(string value) =>
        System.Text.RegularExpressions.Regex.Replace(Normalize(value), @"(?<=\p{L})\.(?=\p{L}|\s|$)", "");

    private static string Normalize(string text) => string.Join(' ',
        text.Normalize(System.Text.NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
