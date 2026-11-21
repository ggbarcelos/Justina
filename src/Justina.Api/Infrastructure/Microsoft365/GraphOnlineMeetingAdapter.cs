using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Justina.Api.Features.Leads;

namespace Justina.Api.Infrastructure.Microsoft365;

/// <summary>Creates an online Teams meeting without creating a calendar event.</summary>
public sealed class GraphOnlineMeetingAdapter : IMeetingLinkProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly IGraphAccessTokenProvider _tokenProvider;
    private readonly string _organizerUserId;
    private readonly Uri _graphBaseUri;

    public GraphOnlineMeetingAdapter(
        HttpClient httpClient,
        IGraphAccessTokenProvider tokenProvider,
        IConfiguration configuration,
        Uri? graphBaseUri = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _organizerUserId = configuration["Scheduling:OrganizerUserId"]?.Trim() ?? string.Empty;
        _graphBaseUri = graphBaseUri ?? new Uri("https://graph.microsoft.com/v1.0/", UriKind.Absolute);
        if (!_graphBaseUri.IsAbsoluteUri || _graphBaseUri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(_graphBaseUri.Query) || !string.IsNullOrEmpty(_graphBaseUri.Fragment))
            throw new ArgumentException("Microsoft Graph base URL must be HTTPS without a query or fragment.", nameof(graphBaseUri));
        _graphBaseUri = new Uri(_graphBaseUri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    public async Task<MeetingLinkResult> CreateOrGetAsync(MeetingLinkRequest meeting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        if (!Guid.TryParse(_organizerUserId, out _))
            throw new GraphOnlineMeetingConfigurationException("Scheduling:OrganizerUserId must contain the organizer's Microsoft Entra object ID.");
        if (string.IsNullOrWhiteSpace(meeting.ExternalId) || meeting.ExternalId.Length > 128
            || meeting.EndAt <= meeting.StartAt)
            throw new ArgumentException("The Teams meeting request is invalid.", nameof(meeting));

        var organizer = Uri.EscapeDataString(_organizerUserId);
        var uri = new Uri(_graphBaseUri, $"users/{organizer}/onlineMeetings/createOrGet");
        var accessToken = await _tokenProvider.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = JsonContent.Create(new
        {
            startDateTime = meeting.StartAt.ToUniversalTime(),
            endDateTime = meeting.EndAt.ToUniversalTime(),
            subject = meeting.Subject,
            externalId = meeting.ExternalId
        }, options: JsonOptions);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var code = await ReadGraphErrorCodeAsync(response, cancellationToken).ConfigureAwait(false);
            response.Headers.TryGetValues("request-id", out var requestIds);
            throw new GraphOnlineMeetingException(response.StatusCode, code,
                requestIds?.FirstOrDefault());
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var result = await JsonSerializer.DeserializeAsync<GraphOnlineMeetingResponse>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (!Uri.TryCreate(result?.JoinWebUrl, UriKind.Absolute, out var joinUrl)
            || joinUrl.Scheme != Uri.UriSchemeHttps || !string.Equals(joinUrl.Host, "teams.microsoft.com", StringComparison.OrdinalIgnoreCase))
            throw new JsonException("Microsoft Graph did not return a valid Teams join link.");

        return new MeetingLinkResult(joinUrl.AbsoluteUri);
    }

    private static async Task<string?> ReadGraphErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return document.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("code", out var code)
                ? code.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record GraphOnlineMeetingResponse([property: JsonPropertyName("joinWebUrl")] string? JoinWebUrl);
}

public sealed class GraphOnlineMeetingException(HttpStatusCode statusCode, string? graphErrorCode, string? graphRequestId)
    : HttpRequestException("Microsoft Graph online meeting creation failed.", null, statusCode)
{
    public string? GraphErrorCode { get; } = graphErrorCode;
    public string? GraphRequestId { get; } = graphRequestId;
}

public sealed class GraphOnlineMeetingConfigurationException(string message) : HttpRequestException(message);
