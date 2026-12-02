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
        Assert.Contains("contract_interest_period", handler.Body);
        Assert.DoesNotContain("annual_interest", handler.Body);
        Assert.DoesNotContain("final_due_date", handler.Body);
        Assert.DoesNotContain("historical_balance_reference_date", handler.Body);
        Assert.DoesNotContain("renegotiation", handler.Body);
        Assert.Contains("Não calcule", System.Text.Json.JsonDocument.Parse(handler.Body).RootElement
            .GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("Bearer test-key", handler.Authorization);
    }

    [Theory]
    [InlineData("length", "{", "ai_response_truncated", "length")]
    [InlineData("content_filter", "", "ai_content_filtered", "content_filter")]
    [InlineData("stop", "{", "ai_invalid_json", "stop")]
    [InlineData("stop", "{}", "ai_invalid_schema", "stop")]
    [InlineData("stop", "{\"fields\":[{\"key\":\"institution\"}]}", "ai_incomplete_fields", "stop")]
    [InlineData("untrusted private text", "", "ai_empty_content", "unknown")]
    public async Task ClassifiesFailuresWithoutRetainingProviderContent(string reason, string content, string expected, string expectedReason)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            usage = new { cost = 0.002m },
            choices = new[] { new { finish_reason = reason, message = new { content } } }
        });
        using var http = new HttpClient(new StubHandler(payload));
        var result = await new OpenRouterContractClient(http).ExtractAsync("test-key", "test/model", "prompt",
            [new ContractPageText("Texto privado")], CancellationToken.None);
        Assert.Null(result.Fields);
        Assert.Equal(expected, result.FailureCode);
        Assert.Equal(expectedReason, result.FinishReason);
        Assert.Equal(0.002m, result.CostUsd);
        Assert.DoesNotContain("private", result.ToString());
    }

    [Fact]
    public async Task RejectsInvalidProviderEnvelope()
    {
        using var http = new HttpClient(new StubHandler("{invalid"));
        var result = await new OpenRouterContractClient(http).ExtractAsync("test-key", "test/model", "prompt",
            [new ContractPageText("Texto privado")], CancellationToken.None);
        Assert.Equal("ai_invalid_envelope", result.FailureCode);
        Assert.Null(result.CostUsd);
    }

    [Fact]
    public async Task ReadsPendingReasonAlongsideValidatedProposal()
    {
        var output = """{"fields":[{"key":"institution","value":"Banco A","page":1,"evidence":"Credor: Banco A"}],"pending":[{"key":"borrower","reason":"unreadable"}]}""";
        var payload = System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content = output } } } });
        using var http = new HttpClient(new StubHandler(payload));
        var pages = new[] { new ContractPageText("Credor: Banco A") };
        var response = await new OpenRouterContractClient(http).ExtractAsync("test-key", "test/model", "prompt", pages, CancellationToken.None);
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["institution", "borrower"]), pages, response.Fields!, response.Pending);
        Assert.Equal("Banco A", Assert.Single(result.Extracted).Value);
        Assert.Equal("unreadable", result.PendingReasons!["borrower"]);
    }

    [Fact]
    public async Task SendsTheAlternativeOcrAsASeparateReadingOfThePage()
    {
        var handler = new StubHandler();
        using var http = new HttpClient(handler);
        await new OpenRouterContractClient(http).ExtractAsync("test-key", "test/model", "prompt",
            [new ContractPageText("", "Número: 7712345678", "Número: 12345678")], CancellationToken.None);
        using var body = System.Text.Json.JsonDocument.Parse(handler.Body);
        var content = body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString();
        Assert.Contains("OCR: Número: 7712345678", content);
        Assert.Contains("OCR alternativo da mesma página: Número: 12345678", content);
    }

    [Fact]
    public async Task LunaRequiresStructuredOutputsWithoutRelaxingRetentionRestrictions()
    {
        var handler = new StubHandler();
        using var http = new HttpClient(handler);
        await new OpenRouterContractClient(http).ExtractAsync("test-key", "openai/gpt-6-luna", "prompt",
            [new ContractPageText("Credor: Banco A")], CancellationToken.None);

        using var body = System.Text.Json.JsonDocument.Parse(handler.Body);
        var provider = body.RootElement.GetProperty("provider");
        Assert.True(provider.GetProperty("require_parameters").GetBoolean());
        Assert.True(provider.GetProperty("zdr").GetBoolean());
        Assert.False(provider.GetProperty("allow_fallbacks").GetBoolean());
        var format = body.RootElement.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
    }

    private sealed class StubHandler(string? responseBody = null) : HttpMessageHandler
    {
        public string Body { get; private set; } = "";
        public string? Authorization { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Body = await request.Content!.ReadAsStringAsync(token);
            Authorization = request.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody ?? """
                    {"usage":{"cost":0.002},"choices":[{"message":{"content":"{\"fields\":[{\"key\":\"institution\",\"value\":\"Banco A\",\"page\":1,\"evidence\":\"Credor: Banco A\"}]}"}}]}
                    """, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
