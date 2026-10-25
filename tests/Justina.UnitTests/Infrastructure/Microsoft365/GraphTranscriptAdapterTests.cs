using System.Net;
using System.Text;
using Justina.Api.Infrastructure.Microsoft365;

namespace Justina.UnitTests.Infrastructure.Microsoft365;

public sealed class GraphTranscriptAdapterTests
{
    private const string UserId = "organizer@example.com";
    private const string MeetingId = "MSo-meeting-id";
    private const string GraphBaseUrl = "https://graph.test/v1.0/";

    [Fact]
    public async Task GetTranscriptsAsync_follows_pages_and_returns_each_received_content_with_provenance()
    {
        var retrievalStartedAt = DateTimeOffset.UtcNow;
        var listPage = 0;
        var handler = new RecordingHandler((request, _) =>
        {
            Assert.Equal("Bearer test-token", request.Authorization);
            if (request.Uri.AbsolutePath.EndsWith("/transcripts", StringComparison.Ordinal))
            {
                Assert.Equal("application/json", request.Accept);
                listPage++;
                return listPage switch
                {
                    1 => Json(HttpStatusCode.OK, """
                        {"value":[{"id":"transcript-1","meetingId":"MSo-meeting-id","callId":"call-1","createdDateTime":"2026-10-21T10:00:00Z","endDateTime":"2026-10-21T10:30:00Z","contentCorrelationId":"corr-1","transcriptContentUrl":"https://outside.example/content"}],"@odata.nextLink":"https://graph.test/v1.0/users/organizer%40example.com/onlineMeetings/MSo-meeting-id/transcripts?$skiptoken=page-two"}
                        """),
                    2 => Json(HttpStatusCode.OK, """
                        {"value":[{"id":"transcript-2","meetingId":"MSo-meeting-id","callId":"call-2","createdDateTime":"2026-10-21T11:00:00Z","endDateTime":"2026-10-21T11:20:00Z","contentCorrelationId":"corr-2"}]}
                        """),
                    _ => throw new InvalidOperationException("Unexpected transcript page request.")
                };
            }

            Assert.Contains("/transcripts/transcript-", request.Uri.AbsolutePath, StringComparison.Ordinal);
            Assert.Equal(GraphTranscriptAdapter.SpeakerAttributedContentType, request.Accept);
            var content = request.Uri.AbsolutePath.EndsWith("transcript-1/content", StringComparison.Ordinal)
                ? "WEBVTT\n\n00:00:01.000 --> 00:00:02.000\n<v Speaker 1>{\"spokenText\":\"first transcript\"}"
                : "WEBVTT\n\n00:00:03.000 --> 00:00:04.000\n<v Speaker 2>{\"spokenText\":\"second transcript\"}";
            return Text(HttpStatusCode.OK, content, GraphTranscriptAdapter.SpeakerAttributedContentType, "graph-request-content");
        });

        var result = await CreateAdapter(handler).GetTranscriptsAsync(
            UserId,
            MeetingId,
            TestContext.Current.CancellationToken);
        var retrievalCompletedAt = DateTimeOffset.UtcNow;

        Assert.False(result.IsPending);
        Assert.Equal(UserId, result.UserId);
        Assert.Equal(MeetingId, result.OnlineMeetingId);
        Assert.Equal(2, result.Transcripts.Count);
        Assert.Equal(2, listPage);
        Assert.Equal("transcript-1", result.Transcripts[0].TranscriptId);
        Assert.Equal("call-1", result.Transcripts[0].CallId);
        Assert.Equal("corr-1", result.Transcripts[0].ContentCorrelationId);
        Assert.Equal(DateTimeOffset.Parse("2026-10-21T10:00:00Z"), result.Transcripts[0].CreatedAt);
        Assert.Equal(DateTimeOffset.Parse("2026-10-21T10:30:00Z"), result.Transcripts[0].EndedAt);
        Assert.Contains("first transcript", result.Transcripts[0].Content, StringComparison.Ordinal);
        Assert.Equal(GraphTranscriptAdapter.SpeakerAttributedContentType, result.Transcripts[0].ContentType);
        Assert.Equal("graph-request-content", result.Transcripts[0].GraphRequestId);
        Assert.Equal(GraphTranscriptAdapter.TranscriptSourceOrigin, result.Transcripts[0].SourceOrigin);
        Assert.All(result.Transcripts, item => Assert.Equal(GraphTranscriptAdapter.TranscriptSourceProvider, item.SourceProvider));
        Assert.All(result.Transcripts, item =>
        {
            Assert.Equal(TimeSpan.Zero, item.RetrievedAt.Offset);
            Assert.InRange(item.RetrievedAt, retrievalStartedAt, retrievalCompletedAt);
        });
        Assert.All(handler.Requests, request => Assert.Equal("graph.test", request.Uri.Host));
        Assert.All(result.Transcripts, item => Assert.False(string.IsNullOrWhiteSpace(item.ClientRequestId)));
    }

    [Fact]
    public async Task GetTranscriptsAsync_returns_pending_when_graph_collection_is_empty()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """{"value":[]}"""));

        var result = await CreateAdapter(handler).GetTranscriptsAsync(
            UserId,
            MeetingId,
            TestContext.Current.CancellationToken);

        Assert.True(result.IsPending);
        Assert.Empty(result.Transcripts);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetTranscriptsAsync_returns_pending_when_graph_transcript_collection_is_not_found()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.NotFound, """{"error":{"code":"ErrorItemNotFound"}}"""));

        var result = await CreateAdapter(handler).GetTranscriptsAsync(
            UserId,
            MeetingId,
            TestContext.Current.CancellationToken);

        Assert.True(result.IsPending);
        Assert.Empty(result.Transcripts);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetTranscriptsAsync_returns_pending_without_partial_artifacts_when_content_is_not_found()
    {
        var contentRequests = 0;
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.Uri.AbsolutePath.EndsWith("/transcripts", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, """
                    {"value":[{"id":"transcript-1","meetingId":"MSo-meeting-id"},{"id":"transcript-2","meetingId":"MSo-meeting-id"}]}
                    """);
            }

            contentRequests++;
            return contentRequests == 1
                ? Text(HttpStatusCode.OK, "00:00:01.000 --> 00:00:02.000 {\"spokenText\":\"first\"}", GraphTranscriptAdapter.UnattributedContentType)
                : Json(HttpStatusCode.NotFound, """{"error":{"code":"ErrorItemNotFound"}}""");
        });

        var result = await CreateAdapter(handler).GetTranscriptsAsync(
            UserId,
            MeetingId,
            TestContext.Current.CancellationToken);

        Assert.True(result.IsPending);
        Assert.Empty(result.Transcripts);
        Assert.Equal(2, contentRequests);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task GetTranscriptsAsync_propagates_disabled_transcript_access_from_collection_request()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.Forbidden, """
            {"error":{"code":"Forbidden","message":"ignored","innerError":{"code":"GraphAccessToTranscriptsDisabled"}}}
            """));

        var exception = await Assert.ThrowsAsync<GraphAccessToTranscriptsDisabledException>(() =>
            CreateAdapter(handler).GetTranscriptsAsync(UserId, MeetingId, TestContext.Current.CancellationToken));

        Assert.Equal("GraphAccessToTranscriptsDisabled", exception.GraphErrorCode);
        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode!.Value);
        Assert.DoesNotContain("ignored", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTranscriptsAsync_propagates_disabled_transcript_access_from_content_request()
    {
        var handler = new RecordingHandler((request, _) => request.Uri.AbsolutePath.EndsWith("/transcripts", StringComparison.Ordinal)
            ? Json(HttpStatusCode.OK, """{"value":[{"id":"transcript-1","meetingId":"MSo-meeting-id"}]}""")
            : Json(HttpStatusCode.Forbidden, """
                {"error":{"code":"Forbidden","innerError":{"code":"GraphAccessToTranscriptsDisabled"}}}
                """));

        await Assert.ThrowsAsync<GraphAccessToTranscriptsDisabledException>(() =>
            CreateAdapter(handler).GetTranscriptsAsync(UserId, MeetingId, TestContext.Current.CancellationToken));

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task GetTranscriptsAsync_retries_without_speaker_attribution_using_documented_format()
    {
        var contentAttempts = 0;
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.Uri.AbsolutePath.EndsWith("/transcripts", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, """{"value":[{"id":"transcript-1","meetingId":"MSo-meeting-id"}]}""");
            }

            contentAttempts++;
            return contentAttempts == 1
                ? Json(HttpStatusCode.Forbidden, """
                    {"error":{"innerError":{"code":"SpeakerAttributionNotAllowed"}}}
                    """)
                : Text(HttpStatusCode.OK, "00:00:01.000 --> 00:00:02.000 {\"spokenText\":\"unattributed\"}",
                    GraphTranscriptAdapter.UnattributedContentType);
        });

        var result = await CreateAdapter(handler).GetTranscriptsAsync(
            UserId,
            MeetingId,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, contentAttempts);
        Assert.Equal(GraphTranscriptAdapter.UnattributedContentType, Assert.Single(result.Transcripts).ContentType);
        Assert.Contains("unattributed", result.Transcripts[0].Content, StringComparison.Ordinal);
        Assert.Equal(GraphTranscriptAdapter.SpeakerAttributedContentType, handler.Requests[1].Accept);
        Assert.Equal(GraphTranscriptAdapter.UnattributedContentType, handler.Requests[2].Accept);
    }

    [Fact]
    public async Task GetTranscriptsAsync_rejects_next_link_outside_configured_graph_host()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {"value":[],"@odata.nextLink":"https://outside.example/v1.0/users/next"}
            """));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateAdapter(handler).GetTranscriptsAsync(UserId, MeetingId, TestContext.Current.CancellationToken));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetTranscriptsAsync_rejects_same_host_next_link_outside_configured_graph_api_path()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {"value":[],"@odata.nextLink":"https://graph.test/beta/users/next"}
            """));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateAdapter(handler).GetTranscriptsAsync(UserId, MeetingId, TestContext.Current.CancellationToken));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetTranscriptsAsync_propagates_server_failure_instead_of_returning_pending()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.ServiceUnavailable, """{"error":{"code":"ServiceUnavailable"}}"""));

        var exception = await Assert.ThrowsAsync<GraphTranscriptApiException>(() =>
            CreateAdapter(handler).GetTranscriptsAsync(UserId, MeetingId, TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode!.Value);
    }

    private static GraphTranscriptAdapter CreateAdapter(RecordingHandler handler) =>
        new(new HttpClient(handler), new StubTokenProvider(), new Uri(GraphBaseUrl));

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string body, string? requestId = null)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (requestId is not null)
        {
            response.Headers.TryAddWithoutValidation("request-id", requestId);
        }

        return response;
    }

    private static HttpResponseMessage Text(HttpStatusCode statusCode, string body, string contentType, string? requestId = null)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType)
        };
        if (requestId is not null)
        {
            response.Headers.TryAddWithoutValidation("request-id", requestId);
        }

        return response;
    }

    private sealed class StubTokenProvider : IGraphAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult("test-token");
    }

    private sealed record CapturedRequest(Uri Uri, string? Authorization, string? Accept);

    private sealed class RecordingHandler(Func<CapturedRequest, CancellationToken, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var captured = new CapturedRequest(
                request.RequestUri!,
                request.Headers.Authorization?.ToString(),
                request.Headers.Accept.SingleOrDefault()?.MediaType);
            Requests.Add(captured);
            return Task.FromResult(responseFactory(captured, cancellationToken));
        }
    }
}
