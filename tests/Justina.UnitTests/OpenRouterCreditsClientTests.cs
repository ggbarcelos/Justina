using System.Net;
using Justina.Api.Infrastructure.OpenRouter;

namespace Justina.UnitTests;

public sealed class OpenRouterCreditsClientTests
{
    [Fact]
    public async Task ReadsAccountBalanceUsingManagementKey()
    {
        var handler = new StubHandler("""{"data":{"total_credits":10.00,"total_usage":2.25}}""");
        var client = new OpenRouterCreditsClient(new HttpClient(handler));

        var balance = await client.GetBalanceAsync("test-management-key", CancellationToken.None);

        Assert.Equal(7.75m, balance.RemainingUsd);
        Assert.Equal("https://openrouter.ai/api/v1/credits", handler.Uri);
        Assert.Equal("Bearer test-management-key", handler.Authorization);
    }

    [Fact]
    public async Task RejectsIncompleteProviderResponse()
    {
        var client = new OpenRouterCreditsClient(new HttpClient(new StubHandler("""{"data":{"total_credits":10}}""")));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetBalanceAsync("key", CancellationToken.None));
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        public string? Uri { get; private set; }
        public string? Authorization { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri?.ToString();
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
