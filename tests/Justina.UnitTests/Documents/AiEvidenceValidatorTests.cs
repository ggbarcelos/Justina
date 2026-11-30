using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class AiEvidenceValidatorTests
{
    [Fact]
    public void AcceptsAdditionalReviewFieldsOnlyWithLiteralPageEvidence()
    {
        var pages = new[] { new ContractPageText("Juros: 12% ao ano. Vencimento final: 31/12/2030.") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["contract_interest_period"]), pages,
        [
            new("annual_interest", "12%", 1, "Juros: 12% ao ano"),
            new("contract_interest_period", "ao ano", 1, "Juros: 12% ao ano"),
            new("final_due_date", "31/12/2030", 1, "Vencimento final: 31/12/2030"),
            new("renegotiation", "sim", 1, "renegociação: sim")
        ]);

        Assert.Equal(3, result.Extracted.Length);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "renegotiation");
        Assert.Empty(result.Pending);
    }

    [Fact]
    public void AcceptsOnlyKnownFieldsWithEvidenceOnTheIndicatedPage()
    {
        var local = new ContractFields([], ["institution", "borrower"]);
        var pages = new[] { new ContractPageText("Credor: Banco Exemplo") };
        var proposals = new[]
        {
            new ExtractedContractField("institution", "Banco Exemplo", 1, "Credor: Banco Exemplo"),
            new ExtractedContractField("borrower", "Pessoa", 1, "Trecho inventado"),
            new ExtractedContractField("unknown", "Banco", 1, "Credor: Banco Exemplo")
        };

        var result = AiEvidenceValidator.Merge(local, pages, proposals);

        Assert.Equal("institution", Assert.Single(result.Extracted).Key);
        Assert.Contains("borrower", result.Pending);
    }

    [Fact]
    public void ConflictingLocalAndAiValuesStayPending()
    {
        var local = new ContractFields([new("institution", "Banco A", 1, "Banco A")], []);
        var pages = new[] { new ContractPageText("Banco A e Banco B") };
        var result = AiEvidenceValidator.Merge(local, pages,
            [new("institution", "Banco B", 1, "Banco B")]);

        Assert.Empty(result.Extracted);
        Assert.Contains("institution", result.Pending);
    }

    [Fact]
    public void ConflictingAiProposalsRemoveTheLocalValue()
    {
        var local = new ContractFields([new("institution", "Banco A", 1, "Banco A")], []);
        var pages = new[] { new ContractPageText("Banco A e Banco B") };
        var result = AiEvidenceValidator.Merge(local, pages,
        [
            new("institution", "Banco A", 1, "Banco A"),
            new("institution", "Banco B", 1, "Banco B")
        ]);

        Assert.Empty(result.Extracted);
        Assert.Contains("institution", result.Pending);
    }

    [Fact]
    public void DoesNotAcceptValueMissingFromEvidence()
    {
        var local = new ContractFields([], ["institution"]);
        var pages = new[] { new ContractPageText("Credor: Banco A") };
        var result = AiEvidenceValidator.Merge(local, pages,
            [new("institution", "Banco B", 1, "Credor: Banco A")]);

        Assert.Empty(result.Extracted);
        Assert.Contains("institution", result.Pending);
    }

    [Fact]
    public void AcceptsEvidenceWhenOcrChangesWhitespace()
    {
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["institution"]),
            [new ContractPageText("Credor:\n  Banco    Exemplo")],
            [new("institution", "Banco Exemplo", 1, "Credor: Banco Exemplo")]);

        Assert.Equal("Banco Exemplo", Assert.Single(result.Extracted).Value);
    }

    [Fact]
    public void PreservesLocalValueWhenOcrAndAiDifferOnlyInSpacing()
    {
        var local = new ContractFields([new("borrower", "Maria    Silva", 1, "Emitente: Maria    Silva")], []);
        var result = AiEvidenceValidator.Merge(local,
            [new ContractPageText("Emitente: Maria    Silva")],
            [new("borrower", "Maria Silva", 1, "Emitente: Maria Silva")]);

        Assert.Equal(local.Extracted[0], Assert.Single(result.Extracted));
        Assert.Empty(result.Pending);
    }
}
