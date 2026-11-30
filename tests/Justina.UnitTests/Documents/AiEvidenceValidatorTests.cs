using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class AiEvidenceValidatorTests
{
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
}
