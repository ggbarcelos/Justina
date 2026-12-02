using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class ContractFieldSuggestionTests
{
    [Fact]
    public void UsesOnlyTheEvidenceForTheChosenValueAndKeepsItsConditions()
    {
        ExtractedContractField[] candidates =
        [
            new("contract_interest", "12%", 2, "CET: 12% a.a."),
            new("contract_interest", "8,5%", 3, "Juros remuneratórios: 8,5%   a.a. + CDI")
        ];

        Assert.True(ContractFieldSuggestion.TryRead("contract_interest", candidates,
            """{"parts":[{"index":1,"text":"8,5%   a.a. + CDI"}]}""", out var result));

        Assert.Equal("8,5% a.a. + CDI", result?.Value);
        Assert.Equal("Contrato · página 3", result?.Source);
    }

    [Theory]
    [InlineData("""{"parts":[{"index":0,"text":"8,5% a.m."}]}""")]
    [InlineData("""{"parts":[{"index":0,"text":"8% a.a."}]}""")]
    [InlineData("""{"parts":[{"index":1,"text":"8,5% a.a."}]}""")]
    [InlineData("""{"parts":[{"index":0,"text":"8,5%"},{"index":0,"text":"8,5% a.a."}]}""")]
    public void RejectsChangesToTheValueOrEvidenceAndInvalidIndexes(string response)
    {
        Assert.False(ContractFieldSuggestion.TryRead("contract_interest",
            [new("contract_interest", "8,5%", 2, "Taxa: 8,5% a.a.")], response, out var suggestion));
        Assert.Null(suggestion);
    }

    [Fact]
    public void FormatsComplementaryProposalsOnSeparateLinesWithTheirPages()
    {
        Assert.True(ContractFieldSuggestion.TryRead("collateral",
            [new("collateral", "Hipoteca", 2, "Hipoteca do imóvel rural"), new("collateral", "Penhor", 4, "Penhor de safra")],
            """{"parts":[{"index":1,"text":"Penhor de safra"},{"index":0,"text":"Hipoteca do imóvel rural"}]}""",
            out var suggestion));
        Assert.Equal("Penhor de safra\nHipoteca do imóvel rural", suggestion?.Value);
        Assert.Equal("Contrato · páginas 2, 4", suggestion?.Source);
    }

    [Fact]
    public void RepresentsUnresolvedAmbiguityWithoutSuggestingAValue()
    {
        Assert.True(ContractFieldSuggestion.TryRead("contract_amount",
            [new("contract_amount", "100,00", 2, "Valor: 100,00")], """{"parts":[]}""", out var suggestion));
        Assert.Null(suggestion);
    }
}
