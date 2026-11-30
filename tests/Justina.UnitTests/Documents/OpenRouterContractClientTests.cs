using System.Net;
using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class OpenRouterContractClientTests
{
    [Fact]
    public async Task SendsConfiguredModelWithRetentionRestrictionsAndReadsCost()
    {
        var handler = new StubHandler();
        using var http = new HttpClient(handler);
        var client = new OpenRouterContractClient(http);
        var result = await client.ExtractAsync("test-key", "openai/model", "Instruções",
            [new ContractPageText("Credor: Banco A")], CancellationToken.None);

        Assert.Equal("Banco A", Assert.Single(result.Fields!).Value);
        Assert.Equal(0.002m, result.CostUsd);
        var validated = AiEvidenceValidator.Merge(new ContractFields([], ["institution"]),
            [new ContractPageText("Credor: Banco A")], result.Fields!);
        Assert.Equal("Banco A", Assert.Single(validated.Extracted).Value);
        Assert.Empty(validated.Pending);
        Assert.Contains("\"zdr\":true", handler.Body);
        Assert.Contains("\"data_collection\":\"deny\"", handler.Body);
        Assert.Contains("\"model\":\"openai/model\"", handler.Body);
        Assert.Contains("annual_interest", handler.Body);
        Assert.Contains("contract_interest_period", handler.Body);
        Assert.Contains("final_due_date", handler.Body);
        Assert.Contains("historical_balance_reference_date", handler.Body);
        Assert.Contains("renegotiation", handler.Body);
        Assert.Contains("Não calcule", System.Text.Json.JsonDocument.Parse(handler.Body).RootElement
            .GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("Bearer test-key", handler.Authorization);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public string Body { get; private set; } = "";
        public string? Authorization { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Body = await request.Content!.ReadAsStringAsync(token);
            Authorization = request.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"usage":{"cost":0.002},"choices":[{"message":{"content":"{\"fields\":[{\"key\":\"institution\",\"value\":\"Banco A\",\"page\":1,\"evidence\":\"Credor: Banco A\"}]}"}}]}
                    """, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
