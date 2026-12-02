using System.Text;
using System.Text.RegularExpressions;

namespace Justina.Api.Features.ContractExtraction;

internal static partial class EssentialContractEvidence
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const string Percentage = @"\d{1,3}(?:[,.]\d{1,8})?[ \t]*%";
    private const string Annual = @"(?:a[ \t]*\.?[ \t]*a[.]?|ao[ \t]+ano)";
    private const string Monthly = @"(?:a[ \t]*\.?[ \t]*m[.]?|ao[ \t]+m[eê]s)";
    private const string Index = @"CDI|SELIC|IPCA(?:-E)?|IGP-M|INPC|TR|TJLP|TLP";
    private const string Money = @"R\$[ \t]*(?:\d{1,3}(?:\.\d{3})+|\d+),[ \t]*\d{2}";
    private const string Date = @"\d{2}/\d{2}/\d{4}";

    public static void Recover(IReadOnlyList<ContractPageText> pages, List<ExtractedContractField> fields,
        Dictionary<string, string> pending, List<ExtractedContractField> unresolved)
    {
        var native = new List<ExtractedContractField>();
        var optical = new List<ExtractedContractField>();
        for (var index = 0; index < pages.Count; index++)
        {
            var page = pages[index];
            Read(page.Text, index + 1, native);
            if (page.RawText is { } raw) Read(raw, index + 1, native);
            foreach (var reading in page.OpticalReadings()) Read(reading, index + 1, optical);
        }
        foreach (var group in native.Concat(optical).GroupBy(field => field.Key))
        {
            // In a page with native and scanned readings, use a qualified native clause first.
            // Keep competing qualified values from independent pages for human review.
            var candidates = group.Where(field => native.Contains(field) ||
                !native.Any(item => item.Key == field.Key && item.Page == field.Page)).ToArray();
            var first = candidates[0];
            fields.RemoveAll(field => field.Key == group.Key);
            if (candidates.Any(field => !AiEvidenceValidator.Equivalent(group.Key, first.Value, field.Value)))
            {
                pending[group.Key] = "conflicting";
                unresolved.AddRange(candidates);
            }
            else
                fields.Add(first);
        }
        if (pending.ContainsKey("contract_interest"))
            fields.RemoveAll(field => field.Key == "contract_interest_period");
    }

    private static void Read(string text, int page, List<ExtractedContractField> fields)
    {
        var reading = text.Normalize(NormalizationForm.FormC);
        if (CetStatement().IsMatch(reading)) return;
        AddAll(CompanyIssuer(), "borrower");
        AddAll(QualifiedIssuer(), "borrower");
        AddAll(CompanyCreditor(), "institution");
        AddAll(CooperativeCreditor(), "institution");

        foreach (Match clause in IndexedInterest().Matches(reading))
        {
            Add("contract_interest", clause, "rate");
            Add("contract_interest_period", clause, "period");
            Add("variable_index", clause, "index");
        }
        foreach (Match clause in FixedConditionalInterest().Matches(reading))
        {
            Add("contract_interest", clause, "rate");
            Add("contract_interest_period", clause, "period");
            Add("interest_regime", clause, "fixed");
        }
        foreach (Match clause in EffectiveLoanInterest().Matches(reading))
        {
            Add("contract_interest", clause, "rate");
            Add("contract_interest_period", clause, "period");
        }

        foreach (Match summary in FixedCreditTable().Matches(reading))
        {
            Add("contract_amount", summary, "amount");
            Add("contract_interest", summary, "rate");
            Add("contract_interest_period", summary, "period");
            Add("interest_regime", summary, "fixed");
        }

        foreach (Match schedule in IndexedRepaymentSchedule().Matches(reading))
        {
            var rows = IndexedRepaymentRow().Matches(schedule.Groups["rows"].Value);
            if (rows.Count < 2 || rows.Select(row => row.Groups["number"].Value).Distinct().Count() != rows.Count ||
                rows.Select(row => NormalizeFormula(row.Groups["rate"].Value)).Distinct().Count() != 1) continue;
            var row = rows[0];
            foreach (var (key, group) in new[] { ("contract_interest", "rate"), ("contract_interest_period", "period"), ("variable_index", "index") })
                fields.Add(new(key, row.Groups[group].Value, page, schedule.Value.Trim()));
        }

        void AddAll(Regex pattern, string key)
        {
            foreach (Match match in pattern.Matches(reading)) Add(key, match, "value");
        }

        void Add(string key, Match match, string group)
        {
            var value = match.Groups[group].Value.Trim();
            if (value.Length > 0) fields.Add(new(key, value, page, match.Value.Trim()));
        }
    }

    private static string NormalizeFormula(string value) => string.Concat(value.Where(character =>
        !char.IsWhiteSpace(character))).TrimEnd('.').ToUpperInvariant();

    [GeneratedRegex(@"^[ \t]*\d{1,2}\.[ \t]*emitente:[ \t]*\r?\n[ \t]*raz[aã]o[ \t]+ou[ \t]+denomina[cç][aã]o[ \t]+social:[ \t]*(?<value>[\p{L}\d .&'’-]{2,110}(?:\r?\n[ \t]*[\p{L}\d .&'’-]{2,90})?)\r?\n[ \t]*CNPJ[_ .]*:", Options | RegexOptions.Multiline)]
    private static partial Regex CompanyIssuer();

    [GeneratedRegex(@"^[ \t]*emitente:[ \t]*(?<value>[\p{L}][\p{L}\d .&'’-]{2,140}),[ \t]*brasileir[oa]\b", Options | RegexOptions.Multiline)]
    private static partial Regex QualifiedIssuer();

    [GeneratedRegex(@"^[ \t]*\d{1,2}\.[ \t]*credor[ \t]*\r?\n(?:[ \t]*\d{1,2}\.[A-Z][ \t]+credor[ \t]*\r?\n)?[ \t]*raz[aã]o social:[ \t]*(?<value>[\p{L}][\p{L}\d .&'’-]{1,135})[ \t]*$", Options | RegexOptions.Multiline)]
    private static partial Regex CompanyCreditor();

    [GeneratedRegex(@"pagar(?:ei|emos)[^.;:]{0,200}?\bpor esta c[eé]dula\b[^;:]{0,160}?\b[aáà]\s+(?<value>cooperativa\s+de\s+cr[eé]dito[\p{L}\d \t\r\n/.-]{3,120}),\s+institui", Options)]
    private static partial Regex CooperativeCreditor();

    [GeneratedRegex($@"\bencargos financeiros\s*[:\-][\s\S]{{0,300}}?(?<rate>taxa\s+m[eé]dia\s+(?:do\s+(?<index>{Index})|dos certificados de dep[oó]sitos\s+interbanc[aá]rios\s+\((?<index>{Index})\))\s*,?\s*acrescid[ao]s?\s+de\s+sobretaxa\s+efetiva\s+de\s+\d{{1,3}}(?:[,.]\d{{1,8}})?\s*(?:\([^()]{{0,160}}\)\s*)?pontos percentuais\s+(?<period>ao ano|ao m[eê]s))", Options)]
    private static partial Regex IndexedInterest();

    [GeneratedRegex($@"taxa efetiva de juros (?<fixed>prefixada)\s+de\s+(?<rate>{Percentage}\s*(?<period>{Annual})\s*\([^()]{{0,130}}\)\s+para pagamentos\s+realizados at[eé] o vencimento\s*\(com b[oô]nus de adimpl[eê]ncia\)\s+ou de\s+{Percentage}\s*{Annual}\s*\([^()]{{0,130}}\)\s+para pagamentos realizados ap[oó]s o prazo de\s+vencimento)", Options)]
    private static partial Regex FixedConditionalInterest();

    [GeneratedRegex($@"\bencargos:\s*o empr[eé]stimo est[aá] sujeito a juros [aà] taxa efetiva de\s+(?<rate>{Percentage})\s*(?:\([^()]{{0,185}}\)\s*)?(?<period>{Annual})\b", Options)]
    private static partial Regex EffectiveLoanInterest();

    [GeneratedRegex($@"(?:valor[ \t]+liberado[ \t]*/[ \t]*solicitado[^\r\n]{{0,180}}?(?<fixed>prefixados)[^\r\n]{{0,180}}|encargos[ \t]+(?<fixed>prefixados)[^\r\n]{{0,100}}\r?\n[ \t\r\n]{{0,30}}[^\r\n]{{0,30}}valor[ \t]+liberado[ \t]*/[ \t]*solicitado[^\r\n]{{0,180}})\r?\n(?:[^\r\n]{{0,160}}taxa de juros efetiva[^\r\n]{{0,80}}\r?\n)?[ \t\r\n]{{0,30}}(?<amount>{Money})[^\r\n]{{0,130}}?{Date}[^\r\n]{{0,70}}?{Percentage}\s*{Monthly}[^\r\n]{{0,20}}?(?<rate>{Percentage})\s*(?<period>{Annual})", Options)]
    private static partial Regex FixedCreditTable();

    [GeneratedRegex(@"^[ \t]*demonstrativo do custo efetivo total\b", Options | RegexOptions.Multiline)]
    private static partial Regex CetStatement();

    [GeneratedRegex(@"^[ \t]*parcelas[ \t]+principal[ \t]*\+[ \t]*%[ \t]*indexador[ \t]*\+[ \t]*tx[ \t]+juros[ \t]+vencimento[ \t]*\r?\n(?<rows>(?:[ \t]*\d[^\r\n]{1,130}\r?\n){2,4})", Options | RegexOptions.Multiline)]
    private static partial Regex IndexedRepaymentSchedule();

    [GeneratedRegex($@"^[ \t]*(?<number>\d{{1,3}})[ \t]+(?:\d{{1,3}}(?:\.\d{{3}})+|\d+),\d{{2}}[ \t]*\+[ \t]*(?<rate>{Percentage}[ \t]*(?<index>{Index})[ \t]*\+[ \t]*{Percentage}[ \t]*(?<period>{Annual}))[ \t]*(?:exp\.[ \t]*)?{Date}", Options | RegexOptions.Multiline)]
    private static partial Regex IndexedRepaymentRow();
}
