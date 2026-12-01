using System.Net;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class BacenRateClientTests
{
    [Fact]
    public async Task Fetches_and_preserves_rate_month_and_sao_paulo_consultation_date()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """[{"data":"01/09/2026","valor":"13.57"}]""");
        var result = await Client(handler).GetLatestAsync(CancellationToken.None);
        Assert.Equal("ok", result.Status);
        Assert.Equal("2026-11-30", result.ConsultationDate);
        Assert.Equal("2026-09", result.ReferenceMonth);
        Assert.Equal(13.57m, result.AnnualRate);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal(BacenRateClient.Source, handler.Url);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result));
        Assert.Equal(13.57m, json.RootElement.GetProperty("taxa_percentual_aa").GetDecimal());
        Assert.Equal(20769, json.RootElement.GetProperty("serie_sgs").GetInt32());
    }

    [Theory]
    [InlineData("[]", "sem_dado")]
    [InlineData("{}", "erro_consulta")]
    [InlineData("[{\"data\":\"31/02/2026\",\"valor\":\"13.57\"}]", "erro_consulta")]
    [InlineData("[{\"data\":\"01/09/2026\",\"valor\":\"13,57\"}]", "erro_consulta")]
    [InlineData("[{\"data\":\"01/09/2026\",\"valor\":\"-1\"}]", "erro_consulta")]
    [InlineData("not json", "erro_consulta")]
    public async Task Rejects_absent_or_invalid_data(string body, string status)
    {
        var result = await Client(new StubHandler(HttpStatusCode.OK, body)).GetLatestAsync(CancellationToken.None);
        Assert.Equal(status, result.Status);
        Assert.Null(result.AnnualRate);
        Assert.Null(result.ReferenceMonth);
        Assert.NotNull(result.Message);
    }

    [Fact]
    public async Task Http_failure_is_reported_without_fabricating_a_rate()
    {
        var result = await Client(new StubHandler(HttpStatusCode.ServiceUnavailable, ""))
            .GetLatestAsync(CancellationToken.None);
        Assert.Equal("erro_consulta", result.Status);
        Assert.Null(result.AnnualRate);
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Client(new StubHandler(HttpStatusCode.OK, "[]")).GetLatestAsync(cancel.Token));
    }

    private static BacenRateClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler), new FixedClock());

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 1, 1, 30, 0, TimeSpan.Zero);
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Url { get; private set; }
        public HttpMethod? Method { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Url = request.RequestUri?.ToString();
            Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
