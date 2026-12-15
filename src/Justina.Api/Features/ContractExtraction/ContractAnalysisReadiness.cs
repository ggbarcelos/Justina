using System.Text.RegularExpressions;

namespace Justina.Api.Features.ContractExtraction;

/// <summary>Evaluates the evidence available for the legal team's analysis of this PDF version.</summary>
public sealed record ContractAnalysisReadiness(string[] MissingFields)
{
    public bool Complete => MissingFields.Length == 0;

    private static readonly string[] RequiredFields = ["institution", "borrower", "contract_number",
        "contract_amount", "contract_interest"];
    private static readonly Regex InterestPeriod = new(
        @"\b(?:a[ \t]*\.?[ \t]*[am](?:\.|\b)|ao (?:ano|m[eê]s|dia)|anual|mensal|di[aá]ri[oa])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool IsEssential(string key) => RequiredFields.Contains(key, StringComparer.Ordinal) ||
        key is "contract_interest_period" or "variable_index" or "interest_regime";

    public static ContractAnalysisReadiness Evaluate(ContractFields? extraction, IReadOnlyList<ContractReviewField> review)
    {
        string? EvidencedValue(string key)
        {
            var correction = review.FirstOrDefault(item => item.Key == key);
            if (correction is not null)
                return string.IsNullOrWhiteSpace(correction.Source) ? null : correction.Value;

            if (extraction?.Pending.Contains(key, StringComparer.Ordinal) is true) return null;
            return extraction?.Extracted.FirstOrDefault(field => field.Key == key && field.Page > 0 &&
                !string.IsNullOrWhiteSpace(field.Evidence))?.Value;
        }

        var missing = RequiredFields.Where(key =>
        {
            var value = EvidencedValue(key);
            return string.IsNullOrWhiteSpace(value) ||
                (key == "contract_amount" && (!AiEvidenceValidator.TryMoney(value, out var amount) || amount <= 0)) ||
                (key == "contract_interest" && !value.Contains('%') &&
                    !value.Contains("pontos percentuais", StringComparison.OrdinalIgnoreCase));
        }).ToList();
        var interest = EvidencedValue("contract_interest") ?? "";
        var period = EvidencedValue("contract_interest_period") ?? "";
        if (!missing.Contains("contract_interest") && !InterestPeriod.IsMatch(interest) && !InterestPeriod.IsMatch(period))
            missing.Add("contract_interest_period");

        var regime = EvidencedValue("interest_regime");
        var index = EvidencedValue("variable_index");
        var hasIndex = !string.IsNullOrWhiteSpace(index) && !ExplicitFixedRate(index) &&
            index.Trim().ToLowerInvariant() is not ("não se aplica" or "não aplicável" or "não informado" or "n/a" or "-" or "nenhum");
        var fixedRate = ExplicitFixedRate(regime) ||
            (string.IsNullOrWhiteSpace(regime) && ExplicitFixedRate(index));
        if (hasIndex == fixedRate)
            missing.Add("variable_index");
        return new(missing.ToArray());
    }

    internal static bool ExplicitFixedRate(string? value) => value?.Trim().TrimEnd('.').ToLowerInvariant() is
        "prefixada" or "prefixado" or "prefixados" or "prefixadas" or "taxa fixa" or "sem indexador" or
        "fixa" or "fixo" or "juros fixos" or "pré-fixada" or "pré-fixado" or "taxa prefixada" or "taxa pré-fixada";
}
