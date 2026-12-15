using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Justina.Api.Features.ContractExtraction;

public sealed record ExtractedContractField(string Key, string Value, int Page, string Evidence,
    IReadOnlyList<string>? Sources = null);
public sealed record ContractExtractionSourceMetrics(int TotalFields, int PdfTextFields, int OcrFields,
    int AiAcceptedFields, int AiProposedFields, int AiAddedFields);
public sealed record ContractFields(ExtractedContractField[] Extracted, string[] Pending,
    IReadOnlyDictionary<string, string>? PendingReasons = null, bool AiUnavailable = false,
    ExtractedContractField[]? Candidates = null, ContractExtractionSourceMetrics? SourceMetrics = null);
public sealed record AiPendingField(string Key, string Reason);
public sealed record ContractPageText(string Text, string? RecognizedText = null, string? AlternateRecognizedText = null,
    string? RawText = null, string? FocusedRecognizedText = null, string? PartiesRecognizedText = null)
{
    internal IEnumerable<string> OpticalReadings() =>
        new[] { RecognizedText, AlternateRecognizedText, FocusedRecognizedText, PartiesRecognizedText }.OfType<string>();
}

public static partial class ContractFieldExtractor
{
    private static readonly CultureInfo BrazilianCulture = CultureInfo.GetCultureInfo("pt-BR");
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const string MoneyPattern = @"(?:R\$\s*(?:\d{1,3}(?:[. ]\d{3})+|\d+)(?:,[ \t]*\d{2})?|(?:\d{1,3}(?:[. ]\d{3})+|\d+),[ \t]*\d{2})";
    private const string CalendarDatePattern = @"\d{1,2}(?:[/.-]\d{1,2}[/.-]|\s+de\s+\p{L}{3,12}\s+de\s+)\d{4}";
    private const string PercentagePattern = @"\d{1,3}(?:[,.]\d{1,5})?\s*%";
    private const string PeriodPattern = @"a\s*\.\s*[am]\s*\.?|ao (?:ano|m[eê]s)|mensal|anual";
    private const string IndexPattern = @"CDI|SELIC|IPCA(?:-E)?|IGP-M|INPC|TR|TJLP|TLP|Taxa DI";

    private static readonly FieldRule[] Fields =
    [
        new("institution", @"institui[cç][aã]o (?:financeira|credora)|agente financeiro|banco credor|credor(?:a)?", TextValue()),
        new("borrower", @"mutu[aá]ri[oa]|emitente(?: \(s\)|/devedor)?|tomador(?: do cr[eé]dito)?|devedor(?: principal)?", TextValue()),
        new("contract_number", @"(?:n[uú]mero|n[.°ºo]*)\s*(?:(?:do|da|de)\s+)?(?:contrato|c[eé]dula|CCB)|(?:contrato|c[eé]dula|CCB)\s+n[.°ºo]*",
            Pattern(@"^(?<value>[\p{L}\d][\p{L}\d./-]{1,49})(?:\s|$)")),
        new("operation_title", @"t[ií]tulo da opera[cç][aã]o|denomina[cç][aã]o da opera[cç][aã]o|modalidade (?:da opera[cç][aã]o|do cr[eé]dito)", TextValue()),
        new("purpose", @"finalidade(?: da opera[cç][aã]o| do cr[eé]dito)?|destina[cç][aã]o (?:do cr[eé]dito|dos recursos)|destina-se (?:a|à|ao)", TextValue()),
        new("funding_source", @"origem (?:dos recursos|do cr[eé]dito)|fonte (?:dos recursos|de recursos)", TextValue()),
        new("issue_date", @"data (?:da|de) emiss[aã]o|emitid[oa] em|emiss[aã]o", DateValue()),
        new("contract_amount", @"valor (?:do contrato|contratado|financiado|da opera[cç][aã]o|do cr[eé]dito|da c[eé]dula|principal(?: contratado)?)|principal contratado", MoneyValue()),
        new("collateral", @"garantias?(?: oferecidas?| constitu[ií]das?)?", TextValue()),
        new("guarantor", @"avalista(?:s)?(?: solid[aá]ri[oa]s?)?", TextValue()),
        new("bacen_interest", @"taxa(?: m[eé]dia)?(?: de juros)?(?: do| de refer[eê]ncia do)?\s+BACEN|taxa de refer[eê]ncia do Banco Central",
            Pattern($@"^(?<value>{PercentagePattern})(?:\s|$|[.;])")),
        new("contract_interest", $@"taxa(?: nominal| efetiva| anual| mensal)? de juros(?: remunerat[oó]rios| contratada)?(?:\s+(?:{PeriodPattern}))?|juros remunerat[oó]rios(?: de)?", null),
        new("variable_index", @"indexador(?: vari[aá]vel)?|referencial de remunera[cç][aã]o", TextValue()),
        new("payment_term", @"prazo(?: total)?(?: de pagamento| da opera[cç][aã]o| de amortiza[cç][aã]o)?|quantidade de parcelas|n[úu]mero de parcelas|o associado pagar[aá] este empr[eé]stimo em",
            Pattern(@"^(?<value>\d{1,4}(?:\s*\([^)]{1,35}\))?(?:\s+(?:dias?|meses|m[eê]s|anos?|parcelas?)(?:\s+(?:mensais|anuais|quinzenais|semanais))?)?)(?:\s|[.,]|$)")),
        new("payment_term", @"vencimento (?:final|da opera[cç][aã]o)|data de vencimento final", DateValue()),
        new("current_balance", @"saldo devedor (?:vigente|atual|atualizado)(?:\s+(?:em|na data-base))?", null),
        new("historical_balance", @"saldo devedor (?:em|na data-base)|saldo devedor hist[oó]rico", null)
    ];

    private static readonly string[] ExpectedFields =
    [
        .. Fields.Select(field => field.Key).Where(key => key != "historical_balance").Distinct(),
        "default_interest", "late_penalty", "acceleration", "security_type", "secured_assets", "security_value", "rural_credit", "extension_terms", "prior_restructuring",
        "contract_interest_period", "renegotiation", "mcr_extension", "judicial_defense", "revision_action", "notes"
    ];

    private static readonly Regex TermUnit = Pattern(@"dias?|meses|m[eê]s|anos?|parcelas?");
    private static readonly Regex Period = Pattern(PeriodPattern);
    private static readonly Regex Rate = Pattern(PercentagePattern);
    private static readonly Regex InitialPeriod = Pattern($@"^\s*(?<period>{PeriodPattern})(?:\s*\.|\s|$|[),+/])");
    private static readonly Regex InterestFormula = Pattern(
        $@"^\s*(?:(?:{PercentagePattern}\s+d[oa]\s+)?(?<index>{IndexPattern})\s*(?:\+|mais|acrescid[oa] de)\s*)?(?<rate>{PercentagePattern})(?<tail>.*)$");
    private static readonly Regex IndexSuffix = Pattern(
        $@"^\s*(?:\+|mais|acrescid[oa] d[eoa])\s*(?:{PercentagePattern}\s+d[oa]\s+)?(?<index>{IndexPattern})(?:\s|$|[.,;])");
    private static readonly Regex AlternateInterest = Pattern(
        $@"^\s*(?:,|/|\(|e)\s*(?<rate>{PercentagePattern})\s*(?<period>{PeriodPattern})\s*\)?[.]?$");
    private static readonly Regex BalanceDate = Pattern(CalendarDatePattern);
    private static readonly Regex BalanceMoney = Pattern($@"(?:^|\s|:)\s*(?<value>{MoneyPattern})(?:\s|$|;|\.(?:\s|$))");
    private static readonly Regex KnownTitle = Pattern(@"^c[eé]dula (?:de cr[eé]dito (?:banc[aá]rio|rural|industrial|comercial)|de produto rural(?: com liquida[cç][aã]o financeira)?|rural (?:pignorat[ií]cia(?: e hipotec[aá]ria)?|hipotec[aá]ria))(?:[ \t]*\([A-Z]+\))?$");

    public static bool IsReviewField(string key) => ExpectedFields.Contains(key, StringComparer.Ordinal) ||
        key is "interest_regime" or "annual_interest" or "balance_reference_date" or "historical_balance" or
            "historical_balance_reference_date" or "final_due_date";

    public static bool IsInternalEvidence(string key) => key is
        "default_interest" or "late_penalty" or "acceleration" or "security_type" or "secured_assets" or "security_value" or "rural_credit" or "extension_terms" or "prior_restructuring";

    public static bool IsExtractionField(string key) => ExpectedFields.Contains(key, StringComparer.Ordinal) &&
        key is not ("renegotiation" or "mcr_extension" or "judicial_defense" or "revision_action" or "notes");

    internal static IEnumerable<string> ExtractionKeys => ExpectedFields.Where(IsExtractionField);

    public static ContractFields Extract(IReadOnlyList<string> pages) =>
        ExtractDocument(pages.Select(text => new ContractPageText(text)).ToArray(), null);

    public static ContractFields ExtractDocument(IReadOnlyList<ContractPageText> pages, DateOnly? asOf)
    {
        var candidates = new Dictionary<string, List<ExtractedContractField>>(StringComparer.Ordinal);
        var interest = new List<(ExtractedContractField Rate, string? Period)>();
        for (var page = 0; page < pages.Count; page++)
        {
            if (page == 0)
                ReadCover(pages[0], candidates);
            ReadText(pages[page].Text, page + 1, asOf, candidates, interest);
            if (pages[page].RecognizedText is { } recognized)
                ReadText(recognized, page + 1, asOf, candidates, interest);
            if (pages[page].AlternateRecognizedText is { } alternate)
                ReadText(alternate, page + 1, asOf, candidates, interest);

            // Prefer the PDF text for this clause when present; a second OCR of the same
            // page can introduce spelling differences into an otherwise identical name.
            var clauses = CreditorClause().Matches(pages[page].Text);
            if (clauses.Count == 0 && pages[page].RecognizedText is { } ocr)
                clauses = CreditorClause().Matches(ocr);
            if (clauses.Count == 0 && pages[page].AlternateRecognizedText is { } alternateOcr)
                clauses = CreditorClause().Matches(alternateOcr);
            foreach (Match clause in clauses)
            {
                var name = clause.Groups["name"].Value;
                if (name.Length <= 180 && clause.Length <= 500)
                    Add(candidates, new("institution", name, page + 1, clause.Value));
            }
        }

        var extracted = candidates.Values.Select(Resolve).OfType<ExtractedContractField>().ToList();
        AddInterest(interest, extracted);
        if (!extracted.Any(field => field.Key == "current_balance"))
            extracted.RemoveAll(field => field.Key == "balance_reference_date");
        if (!extracted.Any(field => field.Key == "historical_balance"))
            extracted.RemoveAll(field => field.Key == "historical_balance_reference_date");
        var hasExplicitTitle = extracted.Any(field => field.Key == "operation_title");
        var documentTitle = extracted.FindIndex(field => field.Key == "document_title");
        if (documentTitle >= 0)
        {
            if (hasExplicitTitle) extracted.RemoveAt(documentTitle);
            else extracted[documentTitle] = extracted[documentTitle] with { Key = "operation_title" };
        }

        extracted.RemoveAll(field => !IsExtractionField(field.Key));
        var pendingReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var recoveryCandidates = new List<ExtractedContractField>();
        EssentialContractEvidence.Recover(pages, extracted, pendingReasons, recoveryCandidates);
        var (isChoiceTable, selectedPurpose) = ReadPurposeOptions(pages);
        if (isChoiceTable) extracted.RemoveAll(field => field.Key == "purpose");
        if (selectedPurpose is not null) extracted.Add(selectedPurpose);
        if (isChoiceTable && selectedPurpose is null) pendingReasons["purpose"] = "ambiguous";
        var covered = extracted.Select(field => field.Key);
        var pending = ExpectedFields.Except(covered, StringComparer.Ordinal).ToArray();
        var unresolved = candidates.Values.SelectMany(value => value)
            .Concat(interest.Select(value => value.Rate))
            .Concat(recoveryCandidates)
            .Where(field => pending.Contains(field.Key, StringComparer.Ordinal));
        var retained = AiEvidenceValidator.VerifiedCandidates(pages, unresolved);
        return new ContractFields(extracted.OrderBy(field => field.Key, StringComparer.Ordinal).ToArray(),
            pending, pendingReasons.Count == 0 ? null : pendingReasons, Candidates: retained);
    }

    internal static (bool IsChoiceTable, ExtractedContractField? Selected) ReadPurposeOptions(IReadOnlyList<ContractPageText> pages)
    {
        if (pages.Count == 0) return (false, null);
        var cover = pages[0];
        var readings = cover.OpticalReadings().Prepend(cover.Text)
            .Select(text => text.Normalize(NormalizationForm.FormC)).ToArray();
        if (!readings.Any(text => text.Contains("Produção Agropecuária", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("Primeira Industrialização de Produtos Rurais", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("Finalidade do Crédito", StringComparison.OrdinalIgnoreCase))) return (false, null);

        var marked = readings.SelectMany(text => MarkedPurpose().Matches(text))
            .DistinctBy(match => match.Groups["value"].Value, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return (true, marked.Length == 1
            ? new ExtractedContractField("purpose", marked[0].Groups["value"].Value, 1, marked[0].Value)
            : null);
    }

    private static void ReadCover(ContractPageText page, Dictionary<string, List<ExtractedContractField>> candidates)
    {
        var native = page.Text.Normalize(NormalizationForm.FormC);
        var ocr = page.RecognizedText?.Normalize(NormalizationForm.FormC) ?? "";
        var alternate = page.AlternateRecognizedText?.Normalize(NormalizationForm.FormC) ?? "";
        Read(TitleIdentifier(), "contract_number");
        Read(TitleIdentifier(), "document_title", "title");
        Read(LoanTitleIdentifier(), "contract_number");
        Read(LoanTitleIdentifier(), "document_title", "title");
        Read(CoverIdentifier(), "contract_number");
        Read(CoverSummary(), "contract_number");
        Read(CoverSummary(), "issue_date", "date");
        Read(CoverSummary(), "contract_amount", "amount");
        Read(CoverAmount(), "contract_amount");
        Read(CoverCreditor(), "institution");
        Read(CreditorTable(), "institution");
        Read(CoverBorrower(), "borrower");
        Read(IssuerTable(), "borrower");

        void Read(Regex pattern, string key, string group = "value")
        {
            var nativeMatches = pattern.Matches(native);
            var matches = nativeMatches.Count > 0 ? nativeMatches.Cast<Match>() :
                pattern.Matches(ocr).Concat(pattern.Matches(alternate));
            foreach (var match in matches)
            {
                var value = match.Groups[group].Value.Trim();
                if (value.Length > 0 && (key != "issue_date" || TryDate(value, out _)) &&
                    (key != "document_title" || pattern == LoanTitleIdentifier() || KnownTitle.IsMatch(value)))
                    Add(candidates, new(key, value, 1, match.Value.Trim()));
            }
        }
    }

    private static void ReadText(string text, int page, DateOnly? asOf,
        Dictionary<string, List<ExtractedContractField>> candidates,
        List<(ExtractedContractField Rate, string? Period)> interest)
    {
        var lines = text.Normalize(NormalizationForm.FormC).Replace("\f", "", StringComparison.Ordinal)
            .Split('\n').Select(line => line.Trim()).ToArray();
        for (var row = 0; row < lines.Length; row++)
        {
            var line = lines[row];
            if (line.Length is 0 or > 1000) continue;
            if (KnownTitle.IsMatch(line))
                Add(candidates, new("document_title", line, page, line));

            // In some text PDFs the section title is followed by a name and its
            // CPF/CNPJ line, while the row label appears later in reading order.
            if (row + 2 < lines.Length && IssuerSection().IsMatch(line) &&
                IssuerName().IsMatch(lines[row + 1]) && TaxIdLabel().IsMatch(lines[row + 2]))
                Add(candidates, new("borrower", lines[row + 1], page, $"{line}\n{lines[row + 1]}"));

            // Layout extraction can split a nominal disbursement label around its
            // value. Require the complete adjacent label and exactly one amount.
            if (row + 2 < lines.Length && NominalDisbursementStart().IsMatch(line) &&
                NominalDisbursementEnd().IsMatch(lines[row + 2]))
            {
                var amounts = ExplicitMoney().Matches(lines[row + 1]);
                if (amounts.Count == 1)
                    Add(candidates, new("contract_amount", amounts[0].Value.Trim(), page,
                        $"{line}\n{lines[row + 1]}\n{lines[row + 2]}"));
            }

            var cells = Columns().Split(line);
            var nextRow = row + 1;
            if (nextRow < lines.Length && lines[nextRow].Length == 0) nextRow++;
            var next = nextRow < lines.Length && lines[nextRow].Length <= 350 ? lines[nextRow] : string.Empty;
            var nextCells = Columns().Split(next);
            var matched = cells.Select(MatchCell).ToArray();
            var hasPairedRow = matched.Length == nextCells.Length && matched.All(cell => cell is { Value: "" })
                && nextCells.All(value => !string.IsNullOrWhiteSpace(value) && MatchCell(value) is null);

            for (var column = 0; column < matched.Length; column++)
            {
                if (matched[column] is not { } cell) continue;
                if (cell.Value.Length > 0)
                {
                    Capture(cell, cell.Value, cells[column], page, asOf, candidates, interest);
                    continue;
                }
                if (column + 1 < cells.Length && matched[column + 1] is null && cells[column + 1].Length > 0)
                    Capture(cell, cells[column + 1], $"{cells[column]}  {cells[column + 1]}", page, asOf, candidates, interest);
                else if (hasPairedRow)
                    Capture(cell, nextCells[column], $"{line}\n{next}", page, asOf, candidates, interest);
            }

            // A labelled clause can occur within a paragraph after a sentence or section delimiter.
            if (cells.Length == 1 && matched[0] is null)
            {
                foreach (var clause in Clauses().Split(line))
                    if (MatchCell(clause) is { Value.Length: > 0 } found)
                        Capture(found, found.Value, clause, page, asOf, candidates, interest);
            }
        }
    }

    private static FieldCell? MatchCell(string cell)
    {
        foreach (var field in Fields)
        {
            var match = field.Label.Match(cell.Trim());
            if (!match.Success) continue;
            var label = match.Groups["label"].Value;
            var body = match.Groups["body"].Value.Trim();
            // A mention such as "emitente e avalistas" in a clause does not label a party.
            if (body.Length > 0 && field.Key is "institution" or "borrower" &&
                BarePartyLabel().IsMatch(label) && !match.Groups["separator"].Success)
                return null;
            return new(field, label, body);
        }
        return null;
    }

    private static void Capture(FieldCell cell, string value, string evidence, int page, DateOnly? asOf,
        Dictionary<string, List<ExtractedContractField>> candidates,
        List<(ExtractedContractField Rate, string? Period)> interest)
    {
        if (value.Trim().Length is 0 or > 350 || evidence.Length > 500) return;
        if (cell.Rule.Key == "contract_interest")
        {
            CaptureInterest(cell.Label, value, evidence, page, candidates, interest);
            return;
        }

        if (cell.Rule.Key is "current_balance" or "historical_balance")
        {
            var dateText = BalanceDate.Match(value).Value;
            var amount = BalanceMoney.Match(value).Groups["value"].Value;
            if (amount.Length == 0 || !TryDate(dateText, out var date) || date > asOf) return;
            var current = cell.Rule.Key == "current_balance" && date == asOf;
            Add(candidates, new(current ? "current_balance" : "historical_balance", amount, page, evidence));
            Add(candidates, new(current ? "balance_reference_date" : "historical_balance_reference_date", dateText, page, evidence));
            return;
        }

        var extracted = cell.Rule.Value!.Match(value.Trim()).Groups["value"].Value.Trim();
        if (extracted.Length == 0 || NonValueProse().IsMatch(extracted)) return;
        var key = cell.Rule.Key;
        if (key == "institution" && GenericInstitutionClause().IsMatch(extracted)) return;
        if (key == "borrower" && page == 1 && IssuerQualification().Match(extracted) is { Success: true } qualification)
            extracted = qualification.Groups["name"].Value.Trim();
        if (key == "borrower" && PartyAttributeLabel().IsMatch(extracted)) return;
        if (key == "issue_date" && !TryDate(extracted, out _)) return;
        if (key == "payment_term" && TryDate(extracted, out _)) key = "final_due_date";
        if (key == "payment_term" && !TermUnit.IsMatch(extracted))
        {
            if (!cell.Label.Contains("parcelas", StringComparison.OrdinalIgnoreCase)) return;
            extracted += " parcelas";
        }
        Add(candidates, new(key, extracted, page, evidence));
    }

    private static void CaptureInterest(string label, string value, string evidence, int page,
        Dictionary<string, List<ExtractedContractField>> candidates,
        List<(ExtractedContractField Rate, string? Period)> interest)
    {
        var match = InterestFormula.Match(value);
        if (!match.Success) return;
        var tail = match.Groups["tail"].Value;
        var headerPeriod = Period.Match(label).Value;
        var initialPeriod = InitialPeriod.Match(tail);
        var valuePeriod = initialPeriod.Groups["period"].Value;
        if (headerPeriod.Length > 0 && valuePeriod.Length > 0 && PeriodKey(headerPeriod) != PeriodKey(valuePeriod))
            return;

        var period = valuePeriod.Length > 0 ? valuePeriod : headerPeriod;
        var periodCapture = initialPeriod.Groups["period"];
        var remainder = tail[(periodCapture.Index + periodCapture.Length)..];
        var suffix = IndexSuffix.Match(remainder);
        var alternate = AlternateInterest.Match(remainder);
        if (Rate.IsMatch(remainder[suffix.Length..]) && (!alternate.Success || period.Length == 0))
            return;

        var index = match.Groups["index"].Value;
        if (index.Length == 0) index = suffix.Groups["index"].Value;
        var rateValue = index.Length > 0 ? value.Trim() : match.Groups["rate"].Value.Trim();
        interest.Add((new("contract_interest", rateValue, page, evidence),
            period.Length == 0 ? null : period));
        if (alternate.Success && period.Length > 0)
            interest.Add((new("contract_interest", alternate.Groups["rate"].Value.Trim(), page, evidence),
                alternate.Groups["period"].Value));

        if (index.Length > 0) Add(candidates, new("variable_index", index, page, evidence));
    }

    private static void AddInterest(List<(ExtractedContractField Rate, string? Period)> interest,
        List<ExtractedContractField> fields)
    {
        var annual = interest.Where(item => item.Period is not null && PeriodKey(item.Period) == "annual").ToArray();
        var monthly = interest.Where(item => item.Period is not null && PeriodKey(item.Period) == "monthly").ToArray();
        var source = annual.Length > 0 && monthly.Length > 0 && interest.All(item => item.Period is not null)
            ? annual : interest.ToArray();
        var rate = Resolve(source.Select(item => item.Rate).ToList());
        if (rate is null) return;
        fields.Add(rate);
        var periods = source.Where(item => item.Period is not null).ToArray();
        if (periods.Select(item => PeriodKey(item.Period!)).Distinct().Count() == 1)
            fields.Add(periods[0].Rate with { Key = "contract_interest_period", Value = periods[0].Period! });
    }

    private static bool TryDate(string text, out DateOnly date) => DateOnly.TryParseExact(
        text, ["d/M/yyyy", "d.M.yyyy", "d-M-yyyy", "d 'de' MMMM 'de' yyyy"], BrazilianCulture,
        DateTimeStyles.None, out date);

    private static string PeriodKey(string period)
    {
        var clean = period.Trim().ToLowerInvariant().Replace(" ", "").Replace(".", "");
        return clean is "aa" or "aoano" or "anual" ? "annual" : "monthly";
    }

    internal static bool EquivalentInterestPeriods(string left, string right) =>
        Period.Match(left) is { Success: true, Index: 0 } first && first.Length == left.Length &&
        Period.Match(right) is { Success: true, Index: 0 } second && second.Length == right.Length &&
        PeriodKey(left) == PeriodKey(right);

    private static string Canonical(ExtractedContractField field)
    {
        var value = Regex.Replace(field.Value, @"\s+", " ").Trim();
        return field.Key switch
        {
            "contract_amount" or "current_balance" or "historical_balance" =>
                NormalizeNumber(value.Replace("R$", "").Replace(".", "").Replace(",", ".").Replace(" ", "")),
            "contract_interest" or "bacen_interest" => NormalizeNumber(value.Replace("%", "").Replace(",", ".").Trim()),
            "issue_date" or "final_due_date" or "balance_reference_date" when TryDate(value, out var date) =>
                date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "institution" => RemoveAccents(CorporateSuffix().Replace(value, " SA")),
            "borrower" or "operation_title" or "document_title" or "purpose" or "funding_source" or "collateral" or "guarantor" =>
                RemoveAccents(value),
            _ => value
        };
    }

    private static string RemoveAccents(string value) =>
        string.Concat(value.Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));

    private static string NormalizeNumber(string text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            ? number.ToString("G29", CultureInfo.InvariantCulture) : text;

    private static ExtractedContractField? Resolve(List<ExtractedContractField> fields) =>
        fields.Select(Canonical).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() == 1 ? fields[0] : null;

    private static void Add(Dictionary<string, List<ExtractedContractField>> candidates, ExtractedContractField field)
    {
        if (!candidates.TryGetValue(field.Key, out var fields))
            candidates[field.Key] = fields = [];
        fields.Add(field);
    }

    public static bool HasUsefulText(string text) =>
        Words().Matches(text).Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).Count() == 8
        && text.Count(character => character is '\uFFFD' or '\0') <= text.Length / 50;

    private static Regex Pattern(string pattern) => new(pattern, Options);
    private static Regex TextValue() => Pattern(@"^(?<value>[\p{L}\d][^;]{0,179})(?:\s|[.;]|$)");
    private static Regex DateValue() => Pattern($@"^(?<value>{CalendarDatePattern})(?:\s|$|[.;])");
    private static Regex MoneyValue() => Pattern($@"^(?<value>{MoneyPattern})(?:\s|$|;|\.(?:\s|$))");

    private sealed class FieldRule(string key, string label, Regex? value)
    {
        public string Key { get; } = key;
        public Regex Label { get; } = Pattern(
            $@"^\s*(?:\d{{1,2}}[.)]\s*)?(?<label>{label})(?:(?<separator>\s*[:=–—]\s*|\s+-\s+)|\s+|$)(?<body>.*)$");
        public Regex? Value { get; } = value;
    }

    private sealed record FieldCell(FieldRule Rule, string Label, string Value);

    [GeneratedRegex(@"[ \t\u00A0]{2,}|\t|\s*[|;]\s*", Options)]
    private static partial Regex Columns();
    [GeneratedRegex(@"(?:[.!?]\s+|\s+(?:fica estipulado que|a presente c[eé]dula foi)\s+)", Options)]
    private static partial Regex Clauses();
    [GeneratedRegex(@"^(?:dever[aá]|poder[aá]|ser[aá]|responde|responder[aá]|obriga-se|declara|autoriza|assume)\b", Options)]
    private static partial Regex NonValueProse();
    [GeneratedRegex(@"\p{L}{2,}", RegexOptions.NonBacktracking)]
    private static partial Regex Words();
    [GeneratedRegex(@"^ou\s+entidade\b", Options)]
    private static partial Regex GenericInstitutionClause();
    [GeneratedRegex(@"^(?:endere[cç]o|cnpj|cpf)\b", Options)]
    private static partial Regex PartyAttributeLabel();
    [GeneratedRegex(@"^(?:credor(?:a)?|emitente|devedor|tomador)$", Options)]
    private static partial Regex BarePartyLabel();
    [GeneratedRegex(@"\b(?:emitid[ao]\b[^.!?;]{0,240}?\bem\s+favor\s+d[oa]|pagar(?:ei(?:\(remos\))?|emos)\s+por\s+esta\s+c[eé]dula\b[^;!?]{0,240}?\bao)\s+(?<name>banco\s+[\p{L}\d\s&-]{1,120}?\s+S\s*(?:\.\s*A\s*\.|/\s*A\b))", Options)]
    private static partial Regex CreditorClause();
    [GeneratedRegex(@"^\d{1,2}\s*[.)-]\s*emitente(?:\(s\)|s)?\s*$", Options)]
    private static partial Regex IssuerSection();
    [GeneratedRegex(@"^[\p{L}][\p{L}\s.&'’-]{2,179}$", Options)]
    private static partial Regex IssuerName();
    [GeneratedRegex(@"^(?:cnpj\s*/\s*cpf|cpf\s*/\s*cnpj|cnpj|cpf)\s*:", Options)]
    private static partial Regex TaxIdLabel();
    [GeneratedRegex(@"^desembolso\s+do\s+valor\s*$", Options)]
    private static partial Regex NominalDisbursementStart();
    [GeneratedRegex(@"^total\s+nominal\s*$", Options)]
    private static partial Regex NominalDisbursementEnd();
    [GeneratedRegex(@"R\$\s*(?:\d{1,3}(?:\.\d{3})+|\d+)(?:,\d{2})?", Options)]
    private static partial Regex ExplicitMoney();

    [GeneratedRegex(@"^[ \t]*(?<title>C[eé]dula (?:de (?:cr[eé]dito |produto rural)|rural )[\p{L}\t ]{0,70}?)[ \t]+n[.º°o]{1,3}[ \t]*(?<value>[\p{L}\d./-]{2,49})[ \t]*$", Options | RegexOptions.Multiline)]
    private static partial Regex TitleIdentifier();

    [GeneratedRegex(@"^[ \t]*(?:n[uú]mero[ \t]*\.{2,}[ \t]*:|introdu[cç][aã]o:[ \t]+nr\.)[ \t]*(?<value>[\p{L}\d./-]{2,49})[ \t]*$", Options | RegexOptions.Multiline)]
    private static partial Regex CoverIdentifier();

    [GeneratedRegex(@"^[ \t]*(?<title>C[eé]dula de cr[eé]dito banc[aá]rio[ \t]+empr[eé]stimo[ \t]+-[ \t]+capital de giro[ \t]+aval)[ \t]+-[ \t]+(?<value>\d{6,20})[ \t]*$", Options | RegexOptions.Multiline)]
    private static partial Regex LoanTitleIdentifier();

    [GeneratedRegex($@"^[ \t]*n[uú]mero[ \t]+data d[ae] emiss[aã]o[ \t]+vencimento[ \t]+valor[ \t]*\(R\$\)[ \t]*\r?\n[ \t]*(?<value>[\p{{L}}\d./-]{{2,49}})[ \t]+(?<date>{CalendarDatePattern})[ \t]+{CalendarDatePattern}[ \t]+(?<amount>{MoneyPattern})[ \t]*$", Options | RegexOptions.Multiline)]
    private static partial Regex CoverSummary();

    [GeneratedRegex($@"^[ \t]*\d\.[ \t]*dados da opera[cç][aã]o de cr[eé]dito[ \t]*:[ \t]*\r?\n[ \t]*valor[ \t]*\.+[ \t]*:[ \t]*(?<value>{MoneyPattern})(?:[ \t(]|$)", Options | RegexOptions.Multiline)]
    private static partial Regex CoverAmount();

    [GeneratedRegex(@"^[ \t]*\d\.[ \t]*credor[ \t]*\r?\n[ \t]*raz[aã]o social:[ \t]*(?<value>[\p{L}][\p{L}\d .&'’-]{1,179})[ \t]*$", Options | RegexOptions.Multiline)]
    private static partial Regex CoverCreditor();

    [GeneratedRegex(@"^[ \t]*\d[ \t]*-[ \t]*credor[ \t]*\r?\n(?:[ \t]*\r?\n)?[ \t]*raz[aã]o social[^\r\n]{0,100}\r?\n(?:[ \t]*\r?\n)?[ \t]*(?<value>banco[ \t]+[\p{L}\d &-]{1,100}?[ \t]+s\.[ \t]*a\.)(?:[ \t]|$)", Options | RegexOptions.Multiline)]
    private static partial Regex CreditorTable();

    [GeneratedRegex(@"^[ \t]*\d[ \t]*-[ \t]*emitente[ \t]*\r?\n(?:[ \t]*\r?\n)?[ \t]*nome[ \t]+(?:CPF|CNPJ)(?:/MF)?[ \t]*\r?\n(?:[ \t]*\r?\n)?[ \t]*(?<value>[\p{L}][\p{L}\d .&'’-]{1,100}?)[ \t]{2,}[|— \t]*\d{2,3}\.\d{3}\.\d{3}(?:/\d{4})?-\d{2}\b", Options | RegexOptions.Multiline)]
    private static partial Regex IssuerTable();

    [GeneratedRegex(@"^[ \t]*emitente\(s\),[ \t]*doravante designado\(s\) associado\(s\):[ \t]*\r?\n[ \t]*(?<value>[\p{L}][\p{L}\d .&'’-]{1,179}),[ \t]*inscrit[oa]\(a\)[ \t]+no[ \t]+(?:CPF|CNPJ)\b", Options | RegexOptions.Multiline)]
    private static partial Regex CoverBorrower();

    [GeneratedRegex(@"^(?<name>[^,]{1,160}),[ \t]*(?:brasileir[ao]|inscrit[ao]\(a\))\b", Options)]
    private static partial Regex IssuerQualification();

    [GeneratedRegex(@"[ \t]+s[ \t]*(?:[./][ \t]*)?a\.?$", Options)]
    private static partial Regex CorporateSuffix();

    [GeneratedRegex(@"(?:\[[ \t]*x[ \t]*\]|\([ \t]*x[ \t]*\)|[☒☑])[ \t]*(?<value>produ[cç][aã]o agropecu[aá]ria|primeira industrializa[cç][aã]o de produtos rurais|CPR \d+\.\d+)", Options)]
    private static partial Regex MarkedPurpose();
}
