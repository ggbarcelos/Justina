using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;

namespace Justina.Api.Features.ContractExtraction;

internal static class CommercialWorkbook
{
    internal sealed record Source(string Category, string Status, string? ResultJson);

    private static readonly (string Header, string Key)[] Columns =
    [
        ("Mutuário", "borrower"), ("Nº do contrato", "contract_number"),
        ("Título da operação", "operation_title"), ("Data da emissão", "issue_date"),
        ("Garantia", "collateral"), ("Avalista (Nome completo, CPF ou CNPJ)", "guarantor"),
        ("Prazo de pagamento contratado", "payment_term"), ("Taxa de juros contratada", "contract_interest"),
        ("Valor originalmente contratado", "contract_amount"), ("Saldo devedor vigente", "current_balance")
    ];

    internal static byte[] Create(IReadOnlyList<Source> sources)
    {
        var rows = sources.Select(source => (source.Category, source.Status,
            Fields: (source.ResultJson is null ? null : JsonSerializer.Deserialize<ContractFields>(source.ResultJson))
                ?.Extracted.ToDictionary(f => f.Key, f => f.Value) ?? new Dictionary<string, string>())).ToArray();
        var contracts = rows.Where(r => r.Category != "statement").ToArray();
        var statements = rows.Where(r => r.Category == "statement")
            .ToLookup(r => r.Fields.GetValueOrDefault("contract_number"), StringComparer.OrdinalIgnoreCase);
        var numbers = contracts.ToLookup(r => r.Fields.GetValueOrDefault("contract_number"), StringComparer.OrdinalIgnoreCase);
        var data = new List<string[]> { Columns.Select(c => c.Header).ToArray() };
        var audit = new List<string[]> { new[] { "Contrato", "Extração do contrato", "Saldo do extrato", "Campos sem dados" } };
        foreach (var contract in contracts)
        {
            var number = contract.Fields.GetValueOrDefault("contract_number");
            var values = Columns.Select(c => contract.Fields.GetValueOrDefault(c.Key, "")).ToArray();
            // Never take the outstanding balance from the original financing agreement.
            var matches = statements[number].ToArray();
            values[^1] = !string.IsNullOrWhiteSpace(number) && numbers[number].Count() == 1 && matches.Length == 1
                ? matches[0].Fields.GetValueOrDefault("current_balance", "") : "";
            var status = contract.Status switch
            {
                ContractExtractionEntity.Ready => "Concluída",
                ContractExtractionEntity.Failed => "Falhou",
                ContractExtractionEntity.Processing => "Em processamento",
                _ => "Na fila"
            };
            audit.Add([$"Contrato {data.Count}", status, values[^1].Length > 0 ? "Extraído" : "Sem saldo vigente identificado com segurança",
                string.Join(", ", Columns.Where((_, i) => values[i].Length == 0).Select(c => c.Header))]);
            data.Add(values);
        }
        return Package(data, audit);
    }

    private static byte[] Package(List<string[]> data, List<string[]> audit)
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
                </Types>
                """);
            Write("_rels/.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Write("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Contratos" sheetId="1" r:id="rId1"/><sheet name="Conferência" sheetId="2" r:id="rId2"/></sheets>
                </workbook>
                """);
            Write("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
                </Relationships>
                """);
            Write("xl/worksheets/sheet1.xml", Sheet(data, [36, 24, 35, 21, 38, 48, 36, 32, 36, 28]));
            Write("xl/worksheets/sheet2.xml", Sheet(audit, [18, 28, 55, 85]));
        }
        return stream.ToArray();
    }

    private static string Sheet(List<string[]> rows, int[] widths)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        return new XElement(ns + "worksheet",
            new XElement(ns + "sheetViews", new XElement(ns + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(ns + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"),
                    new XAttribute("state", "frozen"), new XAttribute("activePane", "bottomLeft")))),
            new XElement(ns + "cols", widths.Select((width, i) => new XElement(ns + "col",
                new XAttribute("min", i + 1), new XAttribute("max", i + 1),
                new XAttribute("width", width), new XAttribute("customWidth", 1)))),
            new XElement(ns + "sheetData", rows.Select(row => new XElement(ns + "row",
                row.Select(value => new XElement(ns + "c", new XAttribute("t", "inlineStr"),
                    new XElement(ns + "is", new XElement(ns + "t", value))))))),
            new XElement(ns + "autoFilter", new XAttribute("ref", $"A1:{(char)('A' + widths.Length - 1)}{rows.Count}")))
            .ToString(SaveOptions.DisableFormatting);
    }
}
