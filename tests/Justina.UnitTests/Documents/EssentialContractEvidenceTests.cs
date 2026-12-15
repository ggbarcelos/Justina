using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class EssentialContractEvidenceTests
{
    [Fact]
    public void ReadsQualifiedPartiesAndAnIndexedRateFromTheOriginalReadingOrder()
    {
        var page = new ContractPageText("", RawText: """
            1. EMITENTE:
            Razão ou denominação social: EMPRESA EXEMPLO DE
            SERVIÇOS LTDA
            CNPJ___: 00.000.000/0001-00
            2. CREDOR
            2.A CREDOR
            Razão Social: Banco Exemplo S.A.
            Encargos Financeiros: Taxa média do CDI acrescida de
            sobretaxa efetiva de 4,5 (quatro inteiros e cinco décimos)
            pontos percentuais ao ano.
            """);
        var fields = ContractFieldExtractor.ExtractDocument([page], null);

        Assert.Equal("EMPRESA EXEMPLO DE\nSERVIÇOS LTDA", fields.Extracted.Single(field => field.Key == "borrower").Value);
        Assert.Contains(fields.Extracted, field => field is { Key: "institution", Value: "Banco Exemplo S.A." });
        Assert.Contains(fields.Extracted, field => field is { Key: "variable_index", Value: "CDI" });
        Assert.Contains(fields.Extracted, field => field.Key == "contract_interest" &&
            field.Value.StartsWith("Taxa média do CDI", StringComparison.Ordinal) &&
            field.Value.EndsWith("pontos percentuais ao ano", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("5,3000", true)]
    [InlineData("8,3000", false)]
    public void UsesRepaymentScheduleOnlyWhenItsRatesAgree(string secondRate, bool agrees)
    {
        var page = new ContractPageText($"""
            Parcelas Principal + % Indexador + Tx Juros Vencimento
            1 0,00 + 100,00 % CDI + 5,3000 % a.a exp. 10/02/2026
            2 1.500,00 + 100,00 % CDI + {secondRate} % a.a exp. 10/02/2027

            """);
        var fields = ContractFieldExtractor.ExtractDocument([page], null);
        Assert.Equal(agrees, fields.Extracted.Any(field => field is { Key: "variable_index", Value: "CDI" }));
        Assert.Equal(agrees, fields.Extracted.Any(field => field.Key == "contract_interest"));
    }

    [Fact]
    public void KeepsConflictingQualifiedBorrowersPendingEvenWhenAiQuotesOneOfThem()
    {
        var pages = new[] { new ContractPageText("EMITENTE: Pessoa Exemplo, brasileira"),
            new ContractPageText("EMITENTE: Outra Pessoa, brasileiro") };
        var fields = ContractFieldExtractor.ExtractDocument(pages, null);
        var result = AiEvidenceValidator.Merge(fields, pages,
            [new("borrower", "Pessoa Exemplo", 1, "EMITENTE: Pessoa Exemplo, brasileira")]);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "borrower");
        Assert.Equal("conflicting", result.PendingReasons!["borrower"]);
    }

    [Fact]
    public void UsesFocusedReadingsOfTheCreditTableAndExcludesTheCetStatement()
    {
        var pages = new[]
        {
            new ContractPageText("", FocusedRecognizedText: """
                3 - Encargos Prefixados

                1- Valor Liberado/Solicitado | 2 - Prazo da Operação | Data | Taxa Efetiva

                R$ 650.000,00        60        03/09/2020        0,82% am.” 10,42%aa.
                """),
            new ContractPageText("""
                DEMONSTRATIVO DO CUSTO EFETIVO TOTAL
                Custo Efetivo Total (CET): 0,430000 % ao mês (dias corridos) 5,380000 % ao ano
                """)
        };
        var fields = ContractFieldExtractor.ExtractDocument(pages, null);

        Assert.Contains(fields.Extracted, field => field is { Key: "contract_amount", Value: "R$ 650.000,00", Page: 1 });
        Assert.Contains(fields.Extracted, field => field is { Key: "contract_interest", Value: "10,42%", Page: 1 });
        Assert.Contains(fields.Extracted, field => field is { Key: "interest_regime", Value: "Prefixados", Page: 1 });
    }

    [Fact]
    public void RequiresSourceAndDistinguishesFixedRateFromAMissingIndex()
    {
        var fields = new ContractFields(
        [
            new("institution", "Banco Exemplo", 1, "Credor: Banco Exemplo"),
            new("borrower", "Pessoa Exemplo", 1, "Mutuário: Pessoa Exemplo"),
            new("contract_number", "0012", 1, "Nº da cédula: 0012"),
            new("contract_amount", "R$ 25.000,00", 1, "Valor: R$ 25.000,00"),
            new("contract_interest", "12% a.a.", 2, "Juros: 12% a.a.")
        ], []);
        Assert.Equal(["variable_index"], ContractAnalysisReadiness.Evaluate(fields, []).MissingFields);
        Assert.True(ContractAnalysisReadiness.Evaluate(fields, [new("variable_index", "Sem indexador", "Página 2")]).Complete);
        Assert.True(ContractAnalysisReadiness.Evaluate(fields, [new("interest_regime", "Pré-fixada", "Página 2")]).Complete);
        Assert.False(ContractAnalysisReadiness.Evaluate(fields, [new("variable_index", "Sem indexador", null)]).Complete);
        Assert.False(ContractAnalysisReadiness.Evaluate(fields, [new("variable_index", "Não informado", "Página 2")]).Complete);
        Assert.False(ContractAnalysisReadiness.Evaluate(fields,
            [new("interest_regime", "Variável", "Página 2"), new("variable_index", "Sem indexador", "Página 3")]).Complete);
        Assert.False(ContractAnalysisReadiness.Evaluate(fields, [new("interest_regime", "Taxa fixa", null)]).Complete);
        Assert.True(ContractAnalysisReadiness.Evaluate(fields, [new("interest_regime", "Taxa fixa", "Quadro 2 do PDF")]).Complete);
        Assert.False(ContractAnalysisReadiness.Evaluate(fields,
            [new("interest_regime", "Taxa fixa", "Quadro 2"), new("variable_index", "CDI", "Cláusula 4")]).Complete);
        Assert.Contains("contract_amount", ContractAnalysisReadiness.Evaluate(fields,
            [new("contract_amount", "página 1", "Quadro 2")]).MissingFields);
    }
}
