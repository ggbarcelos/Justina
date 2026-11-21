using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Microsoft365;
using Microsoft.Extensions.Configuration;

namespace Justina.Api.IntegrationTests.Infrastructure.Microsoft365;

public sealed class GraphOnlineMeetingAdapterTests
{
    private static readonly Guid OrganizerUserId = Guid.Parse("3a6cd79b-a15f-4c55-9a12-cd00d618b9a7");

    [Fact]
    public async Task Creates_a_standalone_online_meeting_for_the_configured_organizer()
    {
        HttpRequestMessage? capturedRequest = null;
        string? capturedBody = null;
        using var handler = new GraphResponseHandler(async (request, cancellationToken) =>
        {
            capturedRequest = request;
            capturedBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return JsonResponse(HttpStatusCode.Created, """
                { "joinWebUrl": "https://teams.microsoft.com/l/meetup-join/meeting" }
                """);
        });
        using var client = new HttpClient(handler);
        var adapter = CreateAdapter(client);

        var result = await adapter.CreateOrGetAsync(new MeetingLinkRequest("justina-attendance-option",
            "Reunião Justina", DateTimeOffset.Parse("2027-01-10T13:00:00Z"),
            DateTimeOffset.Parse("2027-01-10T14:00:00Z")), CancellationToken.None);

        Assert.Equal("https://teams.microsoft.com/l/meetup-join/meeting", result.JoinUrl);
        Assert.NotNull(capturedRequest);
        Assert.Equal(HttpMethod.Post, capturedRequest.Method);
        Assert.Equal($"https://graph.microsoft.com/v1.0/users/{OrganizerUserId:D}/onlineMeetings/createOrGet",
            capturedRequest.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", capturedRequest.Headers.Authorization!.Scheme);
        Assert.Equal("test-access-token", capturedRequest.Headers.Authorization.Parameter);
        using var body = JsonDocument.Parse(capturedBody!);
        Assert.Equal("justina-attendance-option", body.RootElement.GetProperty("externalId").GetString());
        Assert.False(body.RootElement.TryGetProperty("participants", out _));
    }

    [Fact]
    public async Task Preserves_graph_status_and_sanitized_correlation_id_for_diagnostics()
    {
        using var handler = new GraphResponseHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.Forbidden,
            """{ "error": { "code": "Forbidden", "message": "Policy denied" } }""", "graph-request-123")));
        using var client = new HttpClient(handler);
        var adapter = CreateAdapter(client);

        var exception = await Assert.ThrowsAsync<GraphOnlineMeetingException>(() => adapter.CreateOrGetAsync(
            new MeetingLinkRequest("justina-attendance-option", "Reunião Justina",
                DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(1).AddHours(1)), CancellationToken.None));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Equal("Forbidden", exception.GraphErrorCode);
        Assert.Equal("graph-request-123", exception.GraphRequestId);
        Assert.DoesNotContain("Policy denied", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejects_an_missing_organizer_object_id_before_calling_graph()
    {
        using var handler = new GraphResponseHandler((_, _) => throw new InvalidOperationException("Graph must not be called."));
        using var client = new HttpClient(handler);
        var adapter = new GraphOnlineMeetingAdapter(client, new FixtureTokenProvider(),
            new ConfigurationBuilder().Build());

        await Assert.ThrowsAsync<GraphOnlineMeetingConfigurationException>(() => adapter.CreateOrGetAsync(
            new MeetingLinkRequest("justina-attendance-option", "Reunião Justina",
                DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(1).AddHours(1)), CancellationToken.None));
    }

    private static GraphOnlineMeetingAdapter CreateAdapter(HttpClient client)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Scheduling:OrganizerUserId"] = OrganizerUserId.ToString("D")
        }).Build();
        return new GraphOnlineMeetingAdapter(client, new FixtureTokenProvider(), config);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string content, string? requestId = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
        if (requestId is not null) response.Headers.TryAddWithoutValidation("request-id", requestId);
        return response;
    }

    private sealed class FixtureTokenProvider : IGraphAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult("test-access-token");
    }

    private sealed class GraphResponseHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
