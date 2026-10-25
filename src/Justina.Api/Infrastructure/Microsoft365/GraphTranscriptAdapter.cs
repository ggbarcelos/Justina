using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Justina.Api.Infrastructure.Microsoft365;

/// <summary>Reads produced transcripts and their content from Microsoft Graph.</summary>
public interface IGraphTranscriptAdapter
{
    Task<GraphTranscriptCollectionResult> GetTranscriptsAsync(
        string userId,
        string onlineMeetingId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A complete Graph collection result. An empty collection means Graph has no transcript currently available to
/// collect. Access and transport failures are reported as exceptions.
/// </summary>
public sealed record GraphTranscriptCollectionResult(
    string UserId,
    string OnlineMeetingId,
    IReadOnlyList<GraphTranscriptArtifact> Transcripts)
{
    public bool IsPending => Transcripts.Count == 0;
}

/// <summary>
/// An actual transcript content response with enough source details to record its provenance.
/// Content is deliberately returned to the caller and is never logged by this adapter.
/// </summary>
public sealed record GraphTranscriptArtifact(
    string SourceOrigin,
    string SourceProvider,
    string UserId,
    string OnlineMeetingId,
    string TranscriptId,
    string? CallId,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? EndedAt,
    string? ContentCorrelationId,
    string ContentType,
    string Content,
    DateTimeOffset RetrievedAt,
    string ClientRequestId,
    string? GraphRequestId);

/// <summary>A Graph HTTP failure without response-body details.</summary>
public class GraphTranscriptApiException : HttpRequestException
{
    public GraphTranscriptApiException(
        string operation,
        HttpStatusCode statusCode,
        string? graphErrorCode,
        string clientRequestId,
        string? graphRequestId)
        : base($"Microsoft Graph {operation} failed with HTTP {(int)statusCode} ({statusCode}).", null, statusCode)
    {
        Operation = operation;
        GraphErrorCode = graphErrorCode;
        ClientRequestId = clientRequestId;
        GraphRequestId = graphRequestId;
    }

    public string Operation { get; }
    public string? GraphErrorCode { get; }
    public string ClientRequestId { get; }
    public string? GraphRequestId { get; }
}

/// <summary>
/// Graph tenant policy disabled transcript API access. This is an error, never an empty/pending result.
/// </summary>
public sealed class GraphAccessToTranscriptsDisabledException : GraphTranscriptApiException
{
    public GraphAccessToTranscriptsDisabledException(
        string operation,
        HttpStatusCode statusCode,
        string clientRequestId,
        string? graphRequestId)
        : base(operation, statusCode, "GraphAccessToTranscriptsDisabled", clientRequestId, graphRequestId)
    {
    }
}

/// <summary>Graph does not allow speaker-attributed text; the adapter retries using the documented unattributed format.</summary>
public sealed class GraphSpeakerAttributionNotAllowedException : GraphTranscriptApiException
{
    public GraphSpeakerAttributionNotAllowedException(
        string operation,
        HttpStatusCode statusCode,
        string clientRequestId,
        string? graphRequestId)
        : base(operation, statusCode, "SpeakerAttributionNotAllowed", clientRequestId, graphRequestId)
    {
    }
}

/// <summary>Microsoft Graph REST adapter for scheduled online meeting transcripts.</summary>
public sealed class GraphTranscriptAdapter : IGraphTranscriptAdapter
{
    public const string SpeakerAttributedContentType = "text/vtt";
    public const string UnattributedContentType = "application/vnd.microsoft.graph.transcript+text";
    public const string TranscriptSourceOrigin = "transcript";
    public const string TranscriptSourceProvider = "microsoft-graph";

    private const string TranscriptSelect =
        "id,meetingId,callId,createdDateTime,endDateTime,contentCorrelationId";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly IGraphAccessTokenProvider _tokenProvider;
    private readonly Uri _graphBaseUri;

    public GraphTranscriptAdapter(
        HttpClient httpClient,
        IGraphAccessTokenProvider tokenProvider,
        Uri? graphBaseUri = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(tokenProvider);

        _graphBaseUri = graphBaseUri ?? new Uri("https://graph.microsoft.com/v1.0/", UriKind.Absolute);
        if (!_graphBaseUri.IsAbsoluteUri
            || _graphBaseUri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(_graphBaseUri.UserInfo)
            || !string.IsNullOrEmpty(_graphBaseUri.Query)
            || !string.IsNullOrEmpty(_graphBaseUri.Fragment))
        {
            throw new ArgumentException(
                "Microsoft Graph base URL must be an absolute HTTPS URL without user information, a query, or a fragment.",
                nameof(graphBaseUri));
        }

        _graphBaseUri = new Uri(_graphBaseUri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        _httpClient = httpClient;
        _tokenProvider = tokenProvider;
    }

    /// <summary>
    /// Lists every transcript and retrieves each actual content stream. Graph-provided content URLs
    /// are not followed; content requests are built from the documented route and configured Graph origin.
    /// </summary>
    public async Task<GraphTranscriptCollectionResult> GetTranscriptsAsync(
        string userId,
        string onlineMeetingId,
        CancellationToken cancellationToken = default)
    {
        ValidatePathSegment(userId, nameof(userId));
        ValidatePathSegment(onlineMeetingId, nameof(onlineMeetingId));

        try
        {
            return await CollectTranscriptsAsync(userId, onlineMeetingId, cancellationToken).ConfigureAwait(false);
        }
        catch (GraphTranscriptApiException exception) when (IsTranscriptUnavailable(exception))
        {
            return PendingResult(userId, onlineMeetingId);
        }
    }

    private async Task<GraphTranscriptCollectionResult> CollectTranscriptsAsync(
        string userId,
        string onlineMeetingId,
        CancellationToken cancellationToken)
    {

        var nextUri = BuildTranscriptsUri(userId, onlineMeetingId);
        var visitedPages = new HashSet<string>(StringComparer.Ordinal);
        var metadata = new List<GraphTranscriptMetadata>();

        while (nextUri is not null)
        {
            EnsureGraphUri(nextUri);
            if (!visitedPages.Add(nextUri.AbsoluteUri))
            {
                throw new HttpRequestException("Microsoft Graph returned a repeated transcript next link.");
            }

            var page = await GetMetadataPageAsync(nextUri, cancellationToken).ConfigureAwait(false);
            if (page.Value is null)
            {
                throw new JsonException("Microsoft Graph transcript page did not contain a value collection.");
            }

            foreach (var transcript in page.Value)
            {
                ValidateMetadata(transcript, onlineMeetingId);
                metadata.Add(transcript);
            }

            nextUri = GetNextLink(page.NextLink);
        }

        if (metadata.Count == 0)
        {
            return PendingResult(userId, onlineMeetingId);
        }

        var artifacts = new List<GraphTranscriptArtifact>(metadata.Count);
        foreach (var transcript in metadata)
        {
            var content = await GetTranscriptContentAsync(
                userId,
                onlineMeetingId,
                transcript,
                cancellationToken).ConfigureAwait(false);
            artifacts.Add(new GraphTranscriptArtifact(
                TranscriptSourceOrigin,
                TranscriptSourceProvider,
                userId,
                onlineMeetingId,
                transcript.Id!,
                transcript.CallId,
                transcript.CreatedDateTime,
                transcript.EndDateTime,
                transcript.ContentCorrelationId,
                content.ContentType,
                content.Content,
                DateTimeOffset.UtcNow,
                content.ClientRequestId,
                content.GraphRequestId));
        }

        return new GraphTranscriptCollectionResult(
            userId,
            onlineMeetingId,
            Array.AsReadOnly(artifacts.ToArray()));
    }

    private static GraphTranscriptCollectionResult PendingResult(string userId, string onlineMeetingId) =>
        new(userId, onlineMeetingId, Array.Empty<GraphTranscriptArtifact>());

    private static bool IsTranscriptUnavailable(GraphTranscriptApiException exception) =>
        exception.GetType() == typeof(GraphTranscriptApiException)
        && exception.StatusCode == HttpStatusCode.NotFound
        && exception.Operation is "list transcripts" or "get transcript content";

    private async Task<GraphTranscriptMetadataPage> GetMetadataPageAsync(Uri uri, CancellationToken cancellationToken)
    {
        var response = await SendAsync(uri, "application/json", cancellationToken).ConfigureAwait(false);
        using (response.Response)
        {
            await EnsureSuccessAsync(response, "list transcripts", cancellationToken).ConfigureAwait(false);
            await using var stream = await response.Response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<GraphTranscriptMetadataPage>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new JsonException("Microsoft Graph transcript response was empty.");
        }
    }

    private async Task<GraphTranscriptContentResponse> GetTranscriptContentAsync(
        string userId,
        string onlineMeetingId,
        GraphTranscriptMetadata transcript,
        CancellationToken cancellationToken)
    {
        var uri = BuildTranscriptContentUri(userId, onlineMeetingId, transcript.Id!);
        try
        {
            return await ReadContentAsync(uri, SpeakerAttributedContentType, cancellationToken).ConfigureAwait(false);
        }
        catch (GraphSpeakerAttributionNotAllowedException)
        {
            return await ReadContentAsync(uri, UnattributedContentType, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<GraphTranscriptContentResponse> ReadContentAsync(
        Uri uri,
        string requestedContentType,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(uri, requestedContentType, cancellationToken).ConfigureAwait(false);
        using (response.Response)
        {
            await EnsureSuccessAsync(response, "get transcript content", cancellationToken).ConfigureAwait(false);
            var actualContentType = response.Response.Content.Headers.ContentType?.MediaType;
            if (!IsSupportedContentType(actualContentType))
            {
                throw new InvalidDataException("Microsoft Graph returned an unsupported transcript content type.");
            }

            var content = await response.Response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new InvalidDataException("Microsoft Graph returned empty transcript content.");
            }

            return new GraphTranscriptContentResponse(
                actualContentType!,
                content,
                response.ClientRequestId,
                GetHeader(response.Response, "request-id"));
        }
    }

    private async Task<GraphTranscriptHttpResponse> SendAsync(
        Uri uri,
        string accept,
        CancellationToken cancellationToken)
    {
        EnsureGraphUri(uri);
        var token = await _tokenProvider.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Microsoft Graph access token provider returned an empty token.");
        }

        var clientRequestId = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.TryAddWithoutValidation("client-request-id", clientRequestId);
        request.Headers.TryAddWithoutValidation("return-client-request-id", "true");

        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        return new GraphTranscriptHttpResponse(response, clientRequestId);
    }

    private static async Task EnsureSuccessAsync(
        GraphTranscriptHttpResponse response,
        string operation,
        CancellationToken cancellationToken)
    {
        if (response.Response.IsSuccessStatusCode)
        {
            return;
        }

        var graphErrorCode = await ReadGraphErrorCodeAsync(response.Response, cancellationToken).ConfigureAwait(false);
        var graphRequestId = GetHeader(response.Response, "request-id");
        if (string.Equals(graphErrorCode, "GraphAccessToTranscriptsDisabled", StringComparison.Ordinal))
        {
            throw new GraphAccessToTranscriptsDisabledException(
                operation,
                response.Response.StatusCode,
                response.ClientRequestId,
                graphRequestId);
        }

        if (string.Equals(graphErrorCode, "SpeakerAttributionNotAllowed", StringComparison.Ordinal))
        {
            throw new GraphSpeakerAttributionNotAllowedException(
                operation,
                response.Response.StatusCode,
                response.ClientRequestId,
                graphRequestId);
        }

        throw new GraphTranscriptApiException(
            operation,
            response.Response.StatusCode,
            graphErrorCode,
            response.ClientRequestId,
            graphRequestId);
    }

    private static async Task<string?> ReadGraphErrorCodeAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return FindInnerErrorCode(document.RootElement) ?? FindCode(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static string? FindInnerErrorCode(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, "innerError", StringComparison.OrdinalIgnoreCase))
                {
                    return FindCode(property.Value);
                }

                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    var nested = FindInnerErrorCode(property.Value);
                    if (!string.IsNullOrEmpty(nested))
                    {
                        return nested;
                    }
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindInnerErrorCode(item);
                if (!string.IsNullOrEmpty(nested))
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static string? FindCode(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, "code", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String)
                {
                    return property.Value.GetString();
                }
            }

            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    var nested = FindCode(property.Value);
                    if (!string.IsNullOrEmpty(nested))
                    {
                        return nested;
                    }
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindCode(item);
                if (!string.IsNullOrEmpty(nested))
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private Uri BuildTranscriptsUri(string userId, string onlineMeetingId)
    {
        var path = $"users/{Uri.EscapeDataString(userId)}/onlineMeetings/{Uri.EscapeDataString(onlineMeetingId)}/transcripts";
        var query = $"%24top=100&%24select={Uri.EscapeDataString(TranscriptSelect)}";
        return new Uri(_graphBaseUri, $"{path}?{query}");
    }

    private Uri BuildTranscriptContentUri(string userId, string onlineMeetingId, string transcriptId)
    {
        var path = $"users/{Uri.EscapeDataString(userId)}/onlineMeetings/{Uri.EscapeDataString(onlineMeetingId)}"
            + $"/transcripts/{Uri.EscapeDataString(transcriptId)}/content";
        var uri = new Uri(_graphBaseUri, path);
        EnsureGraphUri(uri);
        return uri;
    }

    private Uri? GetNextLink(string? nextLink)
    {
        if (string.IsNullOrWhiteSpace(nextLink))
        {
            return null;
        }

        if (!Uri.TryCreate(nextLink, UriKind.Absolute, out var nextUri))
        {
            throw new HttpRequestException("Microsoft Graph returned a non-absolute transcript next link.");
        }

        EnsureGraphUri(nextUri);
        return nextUri;
    }

    private void EnsureGraphUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, _graphBaseUri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, _graphBaseUri.Host, StringComparison.OrdinalIgnoreCase)
            || uri.Port != _graphBaseUri.Port
            || !uri.AbsolutePath.StartsWith(_graphBaseUri.AbsolutePath, StringComparison.Ordinal))
        {
            throw new HttpRequestException("Microsoft Graph URI is outside the configured Graph origin and API path.");
        }
    }

    private static void ValidateMetadata(GraphTranscriptMetadata transcript, string requestedMeetingId)
    {
        if (string.IsNullOrWhiteSpace(transcript.Id))
        {
            throw new InvalidDataException("Microsoft Graph returned a transcript without an ID.");
        }

        if (!string.IsNullOrWhiteSpace(transcript.MeetingId)
            && !string.Equals(transcript.MeetingId, requestedMeetingId, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Microsoft Graph returned a transcript for a different meeting.");
        }
    }

    private static bool IsSupportedContentType(string? contentType) =>
        string.Equals(contentType, SpeakerAttributedContentType, StringComparison.OrdinalIgnoreCase)
        || string.Equals(contentType, UnattributedContentType, StringComparison.OrdinalIgnoreCase);

    private static string? GetHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static void ValidatePathSegment(string value, string parameterName) =>
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);

    private sealed class GraphTranscriptMetadataPage
    {
        [JsonPropertyName("value")]
        public GraphTranscriptMetadata[]? Value { get; init; }

        [JsonPropertyName("@odata.nextLink")]
        public string? NextLink { get; init; }
    }

    private sealed class GraphTranscriptMetadata
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("meetingId")]
        public string? MeetingId { get; init; }

        [JsonPropertyName("callId")]
        public string? CallId { get; init; }

        [JsonPropertyName("createdDateTime")]
        public DateTimeOffset? CreatedDateTime { get; init; }

        [JsonPropertyName("endDateTime")]
        public DateTimeOffset? EndDateTime { get; init; }

        [JsonPropertyName("contentCorrelationId")]
        public string? ContentCorrelationId { get; init; }
    }

    private sealed record GraphTranscriptHttpResponse(HttpResponseMessage Response, string ClientRequestId);

    private sealed record GraphTranscriptContentResponse(
        string ContentType,
        string Content,
        string ClientRequestId,
        string? GraphRequestId);
}
