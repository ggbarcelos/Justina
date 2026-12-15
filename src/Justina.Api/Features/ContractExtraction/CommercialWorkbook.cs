using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;

namespace Justina.Api.Features.ContractExtraction;

internal static class CommercialWorkbook
{
    internal sealed record Source(string Category, string Status, string? ResultJson, ContractReviewField[] Review);

    private static readonly (string Header, string Key)[] Columns =
    [
        ("Mutuário", "borrower"), ("Nº do contrato", "contract_number"),
        ("Título da operação", "operation_title"), ("Data da emissão", "issue_date"),
        ("Garantia", "collateral"), ("Avalista (Nome completo, CPF ou CNPJ)", "guarantor"),
        ("Prazo de pagamento contratado", "payment_term"), ("Taxa de juros contratada", "contract_interest"),
        ("Valor originalmente contratado", "contract_amount"), ("Saldo devedor vigente", "current_balance"),
        ("Instituição financeira", "institution"), ("Finalidade", "purpose"), ("Origem dos recursos", "funding_source"),
        ("Periodicidade", "contract_interest_period"), ("Regime dos juros", "interest_regime"),
        ("Indexador variável", "variable_index"), ("Taxa BACEN informada", "bacen_interest")
    ];

    internal static byte[] Create(IReadOnlyList<Source> sources)
    {
        var rows = sources.Select(source =>
        {
            var fields = new Dictionary<string, string>();
            if (source.ResultJson is not null && JsonSerializer.Deserialize<ContractFields>(source.ResultJson) is { } result)
                foreach (var field in result.Extracted.Where(f => ContractFieldExtractor.IsExtractionField(f.Key)))
                    fields[field.Key] = field.Value;
            foreach (var field in source.Review)
                fields[field.Key] = field.Value ?? "";
            return (source.Category, source.Status, Fields: fields,
                ReviewedBalance: source.Review.Any(f => f.Key == "current_balance"),
                Missing: ContractAnalysisReadiness.Evaluate(source.ResultJson is null ? null : JsonSerializer.Deserialize<ContractFields>(source.ResultJson), source.Review).MissingFields);
        }).ToArray();
        var contracts = rows.Where(r => r.Category != "statement").ToArray();
        var statements = rows.Where(r => r.Category == "statement")
            .ToLookup(r => r.Fields.GetValueOrDefault("contract_number"), StringComparer.OrdinalIgnoreCase);
        var numbers = contracts.ToLookup(r => r.Fields.GetValueOrDefault("contract_number"), StringComparer.OrdinalIgnoreCase);
        var data = new List<string[]> { Columns.Select(c => c.Header).ToArray() };
        var audit = new List<string[]> { new[] { "Contrato", "Extração do contrato", "Saldo do extrato", "Campos sem dados", "Pendências da revisão" } };
        var decisions = new List<string[]> { new[] { "Contrato", "Número", "Mutuário", "Alongamento do prazo de pagamento",
            "Redução de juros remuneratórios ou moratórios", "Risco alto de perda de bens", "Risco médio de perda de bens",
            "Defesa judicial do patrimônio", "Observações" } };
        foreach (var contract in contracts)
        {
            var number = contract.Fields.GetValueOrDefault("contract_number");
            var values = Columns.Select(c => contract.Fields.GetValueOrDefault(c.Key, "")).ToArray();
            // Never take the outstanding balance from the original financing agreement.
            var matches = statements[number].ToArray();
            values[9] = contract.ReviewedBalance ? values[9] : !string.IsNullOrWhiteSpace(number) && numbers[number].Count() == 1 && matches.Length == 1
                ? matches[0].Fields.GetValueOrDefault("current_balance", "") : "";
            var status = contract.Status switch
            {
                ContractExtractionEntity.Ready => "Concluída",
                ContractExtractionEntity.Failed => "Falhou",
                ContractExtractionEntity.Processing => "Em processamento",
                _ => "Na fila"
            };
            audit.Add([$"Contrato {data.Count}", status, contract.ReviewedBalance ? "Revisado pela equipe" : values[9].Length > 0 ? "Extraído" : "Sem saldo vigente identificado com segurança",
                string.Join(", ", Columns.Where((_, i) => values[i].Length == 0).Select(c => c.Header)),
                string.Join(", ", contract.Missing.Select(k => k switch {
                    "contract_interest_period" => "Periodicidade da taxa de juros",
                    "interest_regime" => "Regime dos juros",
                    _ => Columns.FirstOrDefault(c => c.Key == k).Header ?? k
                }))]);
            var answers = CommercialOpinion.Parse(contract.Fields.GetValueOrDefault(CommercialOpinion.Approved), true);
            string Answer(string key) => answers is null ? "" : answers[key].Answer == "yes"
                ? "Sim, existe probabilidade de viabilidade" : "Não, contrato sem viabilidade";
            decisions.Add([$"Contrato {data.Count}", values[1], values[0], Answer("extension"), Answer("reduction"),
                Answer("high_risk"), Answer("medium_risk"), Answer("defense"), contract.Fields.GetValueOrDefault("notes", "")]);
            data.Add(values);
        }
        return Package(data, audit, decisions);
    }

    private static byte[] Package(List<string[]> data, List<string[]> audit, List<string[]> decisions)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Write(string path, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(content);
            }
            Write("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                </Types>
                """);
            Write("_rels/.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Write("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Contratos" sheetId="1" r:id="rId1"/><sheet name="Conferência" sheetId="2" r:id="rId2"/><sheet name="Parecer comercial" sheetId="3" r:id="rId3"/></sheets>
                </workbook>
                """);
            Write("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
                  <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet3.xml"/>
                  <Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """);
            Write("xl/worksheets/sheet1.xml", Sheet(data, [36, 24, 35, 21, 38, 48, 36, 32, 36, 28, 35, 38, 30, 24, 24, 26, 30]));
            Write("xl/worksheets/sheet3.xml", Sheet(decisions, [18, 24, 36, 36, 36, 36, 36, 65]));
            Write("xl/styles.xml", """
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <fonts count="2"><font><sz val="11"/><color rgb="FF193E40"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font></fonts>
                  <fills count="5"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>
                    <fill><patternFill patternType="solid"><fgColor rgb="FF134D4C"/></patternFill></fill>
                    <fill><patternFill patternType="solid"><fgColor rgb="FFEAF4F0"/></patternFill></fill>
                    <fill><patternFill patternType="solid"><fgColor rgb="FF85572A"/></patternFill></fill></fills>
                  <borders count="1"><border/></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="4">
                    <xf xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
                    <xf xfId="0" fontId="1" fillId="2" applyFont="1" applyFill="1" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>
                    <xf xfId="0" fillId="3" applyFill="1" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
                    <xf xfId="0" fontId="1" fillId="4" applyFont="1" applyFill="1" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>
                  </cellXfs>
                  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                </styleSheet>
                """);
            Write("xl/worksheets/sheet2.xml", Sheet(audit, [18, 28, 55, 85, 65]));
        }
        return stream.ToArray();
    }

    private static string Sheet(List<string[]> rows, int[] widths)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        return new XElement(ns + "worksheet",
            new XElement(ns + "sheetViews", new XElement(ns + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(ns + "pane", new XAttribute("xSplit", 2), new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "C2"),
                    new XAttribute("state", "frozen"), new XAttribute("activePane", "bottomRight")))),
            new XElement(ns + "cols", widths.Select((width, i) => new XElement(ns + "col",
                new XAttribute("min", i + 1), new XAttribute("max", i + 1),
                new XAttribute("width", width), new XAttribute("customWidth", 1)))),
            new XElement(ns + "sheetData", rows.Select((row, index) => new XElement(ns + "row",
                index == 0 ? new XAttribute("ht", 42) : null,
                row.Select((value, column) => new XElement(ns + "c",
                    new XAttribute("s", index == 0 ? (widths.Length == 8 && column >= 3 ? 3 : 1) : index % 2 == 0 ? 2 : 0), new XAttribute("t", "inlineStr"),
                    new XElement(ns + "is", new XElement(ns + "t", new string(value.Where(System.Xml.XmlConvert.IsXmlChar).ToArray())))))))),
            new XElement(ns + "autoFilter", new XAttribute("ref", $"A1:{(char)('A' + widths.Length - 1)}{rows.Count}")))
            .ToString(SaveOptions.DisableFormatting);
    }
}
