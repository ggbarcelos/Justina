namespace Justina.Api.Features.ContractExtraction;

/// <summary>Records which readable inputs and accepted model proposals support each published field.</summary>
public static class ContractExtractionAttribution
{
    public const string PdfText = "pdf_text";
    public const string Ocr = "ocr";
    public const string Ai = "ai";

    public static ContractFields Apply(ContractFields fields, IReadOnlyList<ContractPageText> pages,
        IReadOnlyList<ExtractedContractField>? acceptedAiFields = null, int proposedAiFieldCount = 0,
        IReadOnlyList<ExtractedContractField>? localFields = null)
    {
        var acceptedAiByKey = (acceptedAiFields ?? [])
            .GroupBy(field => field.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var localKeys = (localFields ?? fields.Extracted).Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
        var attributed = fields.Extracted.Select(field =>
        {
            var sources = new List<string>(3);
            if (field.Page > 0 && field.Page <= pages.Count)
            {
                var page = pages[field.Page - 1];
                if (Contains(page.Text, page.RawText, field.Evidence)) sources.Add(PdfText);
                if (page.OpticalReadings().Any(text => AiEvidenceValidator.ContainsEvidence(text, field.Evidence)))
                    sources.Add(Ocr);
            }

            if (acceptedAiByKey.TryGetValue(field.Key, out var proposals) &&
                proposals.Any(proposal => AiEvidenceValidator.Equivalent(field.Key, proposal.Value, field.Value)))
                sources.Add(Ai);

            return field with { Sources = sources.ToArray() };
        }).ToArray();

        bool HasSource(ExtractedContractField field, string source) => field.Sources?.Contains(source, StringComparer.Ordinal) == true;
        var aiAccepted = attributed.Count(field => HasSource(field, Ai));
        var metrics = new ContractExtractionSourceMetrics(
            attributed.Length,
            attributed.Count(field => HasSource(field, PdfText)),
            attributed.Count(field => HasSource(field, Ocr)),
            aiAccepted,
            Math.Max(proposedAiFieldCount, aiAccepted),
            attributed.Count(field => HasSource(field, Ai) && !localKeys.Contains(field.Key)));

        return fields with { Extracted = attributed, SourceMetrics = metrics };
    }

    private static bool Contains(string text, string? alternate, string evidence) =>
        AiEvidenceValidator.ContainsEvidence(text, evidence) ||
        AiEvidenceValidator.ContainsEvidence(alternate, evidence);
}
