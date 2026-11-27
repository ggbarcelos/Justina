using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class ContractFieldExtractorTests
{
    [Fact]
    public void Captures_evidence_without_substituting_original_amount_or_contracted_rate_for_reference_fields()
    {
        var result = ContractFieldExtractor.Extract(
        [
            """
            Nº do contrato: 00042-A
            Data de emissão: 01/02/2025
            Valor contratado: R$ 27.000,00
            """,
            """
            Taxa de juros contratada a.a.: 12,9%
            Indexador variável: CDI
            """
        ]);

        Assert.Contains(result.Extracted, field => field.Key == "contract_number" && field.Value == "00042-A" && field.Page == 1);
        Assert.Contains(result.Extracted, field => field.Key == "contract_amount" && field.Value == "R$ 27.000,00");
        Assert.Contains(result.Extracted, field => field.Key == "contract_interest" &&
            field is { Value: "12,9%", Page: 2, Evidence: "Taxa de juros contratada a.a.: 12,9%" });
        Assert.Contains(result.Extracted, field => field.Key == "contract_interest_period" && field.Value == "a.a.");
        Assert.Contains(result.Extracted, field => field.Key == "variable_index" && field.Value == "CDI");
        Assert.Contains("current_balance", result.Pending);
        Assert.Contains("bacen_interest", result.Pending);
        Assert.Contains("mcr_extension", result.Pending);
    }

    [Fact]
    public void Captures_explicit_bacen_rate_separately_from_contracted_interest()
    {
        var result = ContractFieldExtractor.Extract(
            ["Taxa de juros contratada: 12,9% a.a.", "Taxa de juros BACEN: 15,2% a.a."]);
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest", Value: "12,9%", Page: 1 });
        Assert.Contains(result.Extracted, field => field is { Key: "bacen_interest", Value: "15,2%", Page: 2 });
        Assert.DoesNotContain("bacen_interest", result.Pending);
    }

    [Fact]
    public void Conflicting_values_remain_pending_and_noisy_text_needs_ocr()
    {
        var result = ContractFieldExtractor.Extract(["Prazo de pagamento: 12 meses", "Prazo de pagamento: 36 meses"]);
        Assert.Contains("payment_term", result.Pending);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "payment_term");
        Assert.False(ContractFieldExtractor.HasUsefulText("XXXXX XXXXX XXXXX XXXXX XXXXX XXXXX XXXXX XXXXX"));
        Assert.True(ContractFieldExtractor.HasUsefulText("Cédula de crédito rural com garantia por aval de terceiros"));
    }
}
