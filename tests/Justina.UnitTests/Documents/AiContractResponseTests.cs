using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class AiContractResponseTests
{
    [Fact]
    public void ParsesProposalsWithPageAndEvidence()
    {
        const string json = """{"fields":[{"key":"institution","value":"Banco A","page":1,"evidence":"Credor: Banco A"}]}""";
        Assert.True(AiContractResponse.TryRead(json, out var fields));
        Assert.Equal("Banco A", Assert.Single(fields).Value);
    }

    [Theory]
    [InlineData("texto")]
    [InlineData("{\"fields\":[{\"key\":\"institution\"}]}")]
    [InlineData("{\"fields\":null}")]
    [InlineData("{\"fields\":[{\"key\":\"institution\",\"value\":\"A\",\"page\":\"1\",\"evidence\":\"A\"}]}")]
    public void RejectsMalformedOrIncompleteResponses(string json) =>
        Assert.False(AiContractResponse.TryRead(json, out _));

    [Fact]
    public void PreservesValidProposalsWhenAnotherEntryIsIncomplete()
    {
        const string json = """
            {"fields":[{"key":"borrower"},{"key":"annual_interest","value":"12%","page":2,"evidence":"Juros anuais: 12%"}]}
            """;
        Assert.True(AiContractResponse.TryRead(json, out var fields));
        Assert.Equal("annual_interest", Assert.Single(fields).Key);
    }
}
