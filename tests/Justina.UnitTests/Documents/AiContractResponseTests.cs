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
}
