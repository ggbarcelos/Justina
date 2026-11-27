using System.Text.RegularExpressions;

namespace Justina.Api.Features.ContractExtraction;

public sealed record ExtractedContractField(string Key, string Value, int Page, string Evidence);
public sealed record ContractFields(ExtractedContractField[] Extracted, string[] Pending);

public static partial class ContractFieldExtractor
{
    private static readonly (string Key, string Label, string Value)[] Fields =
    [
        ("institution", "instituição (?:financeira|credora)|banco credor", @"\S.{1,180}"),
        ("borrower", @"mutuári[oa]|emitente|tomador(?: do crédito)?", @"\S.{1,180}"),
        ("contract_number", @"n(?:[.°º]|úmero)?\s*(?:do )?(?:contrato|cédula)|contrato n[.°º]", @"[\p{L}\d][\p{L}\d./-]{2,49}"),
        ("operation_title", @"título da operação|denominação da operação", @"\S.{1,180}"),
        ("purpose", @"finalidade(?: da operação| do crédito)?|destinação do crédito", @"\S.{1,180}"),
        ("funding_source", @"origem dos recursos|fonte dos recursos", @"\S.{1,180}"),
        ("issue_date", @"data (?:da|de) emissão", @"\d{1,2}[/.-]\d{1,2}[/.-]\d{4}"),
        ("contract_amount", @"valor (?:do contrato|contratado|da operação)", @"(?:R\$\s*)?\d[\d.]*,\d{2}"),
        ("collateral", @"garantias?(?: oferecidas?)?", @"\S.{1,180}"),
        ("guarantor", @"avalista(?:s)?", @"\S.{1,180}"),
        ("contract_interest", @"taxa de juros(?: contratada)?(?:\s+(?:a\.\s*[am]\.|anual|mensal))?", @"\d+(?:[,.]\d+)?\s*%"),
        ("contract_interest_period", @"taxa de juros(?: contratada)?(?:\s*:\s*\d+(?:[,.]\d+)?\s*%)?", @"a\.\s*[am]\.|ao (?:ano|mês)|anual|mensal"),
        ("variable_index", @"indexador(?: variável)?", @"\S.{1,100}"),
        ("bacen_interest", @"taxa(?: de juros)?(?: do)? BACEN", @"\d+(?:[,.]\d+)?\s*%"),
        ("payment_term", @"prazo(?: de pagamento| da operação)?", @"\d+\s*(?:dias?|meses|mês|anos?|parcelas?)")
    ];

    private static readonly (string Key, Regex Pattern)[] Labels = Fields
        .Select(field => (field.Key, new Regex(
            $@"^\s*(?:{field.Label})\s*(?:[:–-]\s*|\s+)(?<value>{field.Value})(?:\s|:|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)))
        .ToArray();

    private static readonly string[] ReviewFields =
    [
        "current_balance", "renegotiation", "mcr_extension",
        "judicial_defense", "revision_action", "notes"
    ];

    public static ContractFields Extract(IReadOnlyList<string> pages)
    {
        var candidates = new Dictionary<string, List<ExtractedContractField>>(StringComparer.Ordinal);
        for (var page = 0; page < pages.Count; page++)
        {
            foreach (var rawLine in pages[page].Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length is 0 or > 350) continue;
                foreach (var (key, pattern) in Labels)
                {
                    var match = pattern.Match(line);
                    if (!match.Success) continue;
                    if (!candidates.TryGetValue(key, out var values))
                        candidates[key] = values = [];
                    values.Add(new(key, match.Groups["value"].Value.Trim(), page + 1, line));
                }
            }
        }

        var extracted = candidates.Values
            .Where(values => values.Select(field => field.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .Select(values => values[0])
            .OrderBy(field => field.Key, StringComparer.Ordinal)
            .ToArray();

        return new ContractFields(extracted, Fields.Select(field => field.Key)
            .Except(extracted.Select(field => field.Key), StringComparer.Ordinal)
            .Concat(ReviewFields).ToArray());
    }

    public static bool HasUsefulText(string text)
    {
        var words = Words().Matches(text).Select(match => match.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return words.Take(8).Count() == 8;
    }

    [GeneratedRegex(@"\p{L}{2,}", RegexOptions.NonBacktracking)]
    private static partial Regex Words();
}
