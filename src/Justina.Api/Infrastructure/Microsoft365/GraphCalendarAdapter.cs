using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Justina.Api.Infrastructure.Microsoft365;

/// <summary>Supplies an application token for Microsoft Graph.</summary>
public interface IGraphAccessTokenProvider
{
    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Calendar operations used by scheduling. Graph calls are deliberately kept outside
/// database transactions; callers own retries and reconcile uncertain creates by marker.
/// </summary>
public interface IGraphCalendarAdapter
{
    Task<GraphScheduleInfo> GetScheduleAsync(
        string mailbox,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        int availabilityViewIntervalMinutes = 30,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GraphCalendarEvent>> ListCalendarViewAsync(
        string mailbox,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        CancellationToken cancellationToken = default);

    Task<GraphCalendarEvent> CreateTeamsEventAsync(
        string mailbox,
        GraphCalendarEventDraft draft,
        string transactionId,
        string marker,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GraphCalendarEvent>> FindEventsByMarkerAsync(
        string mailbox,
        string marker,
        CancellationToken cancellationToken = default);

    Task<GraphCalendarEvent> GetEventAsync(
        string mailbox,
        string eventId,
        CancellationToken cancellationToken = default);

    Task<GraphEventRescheduleResult> RescheduleEventAsync(
        string mailbox,
        string ownEventId,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string timeZone,
        IReadOnlyCollection<GraphCalendarAttendeeDraft>? attendees = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A rejected Microsoft Graph request with only the provider's normalized diagnostic
/// fields. The response body is deliberately excluded because it can contain user data.
/// </summary>
public sealed class GraphCalendarApiException(
    string operation,
    HttpStatusCode statusCode,
    string? graphErrorCode)
    : HttpRequestException(
        $"Microsoft Graph {operation} failed with HTTP {(int)statusCode}"
        + (graphErrorCode is null ? "." : $" ({graphErrorCode})."),
        null,
        statusCode)
{
    public string Operation { get; } = operation;
    public string? GraphErrorCode { get; } = graphErrorCode;
}

/// <summary>
/// Microsoft Graph REST adapter for Outlook calendar availability and Teams events.
/// It sends one request per page and follows only next links on the configured Graph host.
/// </summary>
public sealed class GraphCalendarAdapter : IGraphCalendarAdapter
{
    public const string MarkerPropertyId = "String {A812E06B-2FD2-44BB-98AA-632604A4BDF1} Name JustinaOperationMarker";

    private const string EventSelect =
        "id,subject,start,end,type,seriesMasterId,changeKey,transactionId,isCancelled,showAs,isOnlineMeeting,onlineMeetingProvider,onlineMeeting,body,attendees,originalStartTime,recurrence";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly IGraphAccessTokenProvider _tokenProvider;
    private readonly Uri _graphBaseUri;

    public GraphCalendarAdapter(
        HttpClient httpClient,
        IGraphAccessTokenProvider tokenProvider,
        Uri? graphBaseUri = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(tokenProvider);

        _graphBaseUri = graphBaseUri ?? new Uri("https://graph.microsoft.com/v1.0/", UriKind.Absolute);
        if (!_graphBaseUri.IsAbsoluteUri
            || _graphBaseUri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(_graphBaseUri.Query)
            || !string.IsNullOrEmpty(_graphBaseUri.Fragment))
        {
            throw new ArgumentException("Microsoft Graph base URL must be an absolute HTTPS URL without a query or fragment.", nameof(graphBaseUri));
        }

        _graphBaseUri = new Uri(_graphBaseUri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        _httpClient = httpClient;
        _tokenProvider = tokenProvider;
    }

    /// <summary>Gets Graph free/busy data. It is not used to remove events from calendarView conflicts.</summary>
    public async Task<GraphScheduleInfo> GetScheduleAsync(
        string mailbox,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        int availabilityViewIntervalMinutes = 30,
        CancellationToken cancellationToken = default)
    {
        ValidateMailbox(mailbox);
        ValidateInterval(startAt, endAt);
        if (availabilityViewIntervalMinutes is < 5 or > 1440)
        {
            throw new ArgumentOutOfRangeException(
                nameof(availabilityViewIntervalMinutes),
                "Graph availability view interval must be between 5 and 1440 minutes.");
        }

        var requestBody = new GraphGetScheduleRequest
        {
            Schedules = [mailbox],
            StartTime = ToUtcGraphTime(startAt),
            EndTime = ToUtcGraphTime(endAt),
            AvailabilityViewInterval = availabilityViewIntervalMinutes
        };

        var uri = BuildUserUri(mailbox, "calendar/getSchedule");
        using var request = await CreateRequestAsync(HttpMethod.Post, uri, preferUtc: true, cancellationToken);
        request.Content = JsonContent(requestBody);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, "getSchedule", cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var result = await JsonSerializer.DeserializeAsync<GraphGetScheduleResponse>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (result?.Value is null)
        {
            throw new JsonException("Microsoft Graph getSchedule response did not contain a value collection.");
        }

        return new GraphScheduleInfo(result.Value);
    }

    /// <summary>
    /// Lists every calendarView page. Graph expands recurring series into occurrences and
    /// exceptions in this time range; type and seriesMasterId are retained on each result.
    /// </summary>
    public async Task<IReadOnlyList<GraphCalendarEvent>> ListCalendarViewAsync(
        string mailbox,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        CancellationToken cancellationToken = default)
    {
        ValidateMailbox(mailbox);
        ValidateInterval(startAt, endAt);

        var start = FormatUtc(startAt);
        var end = FormatUtc(endAt);
        var query = Query(
            ("startDateTime", start),
            ("endDateTime", end),
            ("$select", EventSelect),
            ("$top", "100"));
        var nextUri = BuildUserUri(mailbox, $"calendarView?{query}");
        var events = new List<GraphCalendarEvent>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        while (nextUri is not null)
        {
            EnsureGraphUri(nextUri);
            if (!visited.Add(nextUri.AbsoluteUri))
            {
                throw new HttpRequestException("Microsoft Graph returned a repeated calendarView next link.");
            }

            var page = await GetPageAsync(nextUri, "calendarView", cancellationToken).ConfigureAwait(false);
            if (page.Value is null)
            {
                throw new JsonException("Microsoft Graph calendarView page did not contain a value collection.");
            }

            foreach (var item in page.Value)
            {
                if (string.IsNullOrWhiteSpace(item.Id)
                    || (!item.IsCancelled && (!ToUtc(item.Start).HasValue || !ToUtc(item.End).HasValue)))
                {
                    throw new GraphCalendarConsistencyException(
                        "Microsoft Graph calendarView returned an event without a readable ID and interval.");
                }

                events.Add(item);
            }
            nextUri = GetNextLink(page.NextLink);
        }

        return events;
    }

    /// <summary>
    /// Creates a calendar-backed Teams event. The caller supplies stable operation IDs;
    /// this method does not automatically replay a POST after an uncertain response.
    /// </summary>
    public async Task<GraphCalendarEvent> CreateTeamsEventAsync(
        string mailbox,
        GraphCalendarEventDraft draft,
        string transactionId,
        string marker,
        CancellationToken cancellationToken = default)
    {
        ValidateMailbox(mailbox);
        ArgumentNullException.ThrowIfNull(draft);
        ValidateDraft(draft);
        ValidateStableValue(transactionId, nameof(transactionId), 64);
        ValidateStableValue(marker, nameof(marker), 512);

        var requestBody = new GraphCreateEventRequest
        {
            Subject = draft.Subject.Trim(),
            Body = new GraphEventBody { ContentType = "HTML", Content = draft.BodyHtml ?? string.Empty },
            Start = ToGraphTime(draft.StartAt, draft.TimeZone),
            End = ToGraphTime(draft.EndAt, draft.TimeZone),
            Attendees = draft.Attendees.Select(ToGraphAttendee).ToArray(),
            IsOnlineMeeting = true,
            OnlineMeetingProvider = "teamsForBusiness",
            TransactionId = transactionId,
            SingleValueExtendedProperties =
            [
                new GraphSingleValueExtendedProperty { Id = MarkerPropertyId, Value = marker }
            ]
        };

        var uri = BuildUserUri(mailbox, "events");
        using var request = await CreateRequestAsync(HttpMethod.Post, uri, preferUtc: true, cancellationToken);
        request.Content = JsonContent(requestBody);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, "create event", cancellationToken).ConfigureAwait(false);
        var created = await ReadEventAsync(response, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(created.Id))
        {
            throw new GraphCalendarConsistencyException("Microsoft Graph create event response did not contain an event ID.");
        }

        return created;
    }

    /// <summary>
    /// Reconciles by the operation marker across all Graph pages. Multiple matches are
    /// returned to the caller for explicit handling; no unlimited transactionId window is assumed.
    /// </summary>
    public async Task<IReadOnlyList<GraphCalendarEvent>> FindEventsByMarkerAsync(
        string mailbox,
        string marker,
        CancellationToken cancellationToken = default)
    {
        ValidateMailbox(mailbox);
        ValidateStableValue(marker, nameof(marker), 512);

        var escapedPropertyId = EscapeODataLiteral(MarkerPropertyId);
        var escapedMarker = EscapeODataLiteral(marker);
        var filter = $"singleValueExtendedProperties/Any(ep: ep/id eq '{escapedPropertyId}' and ep/value eq '{escapedMarker}')";
        var query = Query(
            ("$filter", filter),
            ("$select", EventSelect),
            ("$top", "100"));
        var nextUri = BuildUserUri(mailbox, $"events?{query}");
        var events = new List<GraphCalendarEvent>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        while (nextUri is not null)
        {
            EnsureGraphUri(nextUri);
            if (!visited.Add(nextUri.AbsoluteUri))
            {
                throw new HttpRequestException("Microsoft Graph returned a repeated marker reconciliation next link.");
            }

            var page = await GetPageAsync(nextUri, "marker reconciliation", cancellationToken).ConfigureAwait(false);
            if (page.Value is null)
            {
                throw new JsonException("Microsoft Graph marker page did not contain a value collection.");
            }

            // The exact extended-property filter is applied by Graph. Filtered collection
            // responses omit that property, so expanding it in the same request is unnecessary.
            events.AddRange(page.Value);
            nextUri = GetNextLink(page.NextLink);
        }

        return events;
    }

    public async Task<GraphCalendarEvent> GetEventAsync(
        string mailbox,
        string eventId,
        CancellationToken cancellationToken = default)
    {
        ValidateMailbox(mailbox);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        var select = Query(("$select", EventSelect));
        var expand = Query(("$expand", $"singleValueExtendedProperties($filter=id eq '{EscapeODataLiteral(MarkerPropertyId)}')"));
        var uri = BuildUserUri(mailbox, $"events/{Uri.EscapeDataString(eventId)}?{select}&{expand}");
        using var request = await CreateRequestAsync(HttpMethod.Get, uri, preferUtc: true, cancellationToken);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, "read event", cancellationToken).ConfigureAwait(false);

        var result = await ReadEventAsync(response, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(result.Id, eventId, StringComparison.Ordinal))
        {
            throw new GraphCalendarConsistencyException("Graph returned an event ID different from the requested ID.");
        }

        return result;
    }

    /// <summary>
    /// Revalidates a proposed interval against paginated calendarView before and after PATCH,
    /// excluding only the exact supplied event ID. PATCH changes interval and optional attendee
    /// list only; the Teams body is omitted so Graph retains its meeting blob. A fresh GET verifies
    /// interval/body/attendees. A conflict found after PATCH is returned with the updated event so
    /// the caller can keep the operation unresolved and reconcile. No If-Match header is sent.
    /// </summary>
    public async Task<GraphEventRescheduleResult> RescheduleEventAsync(
        string mailbox,
        string ownEventId,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string timeZone,
        IReadOnlyCollection<GraphCalendarAttendeeDraft>? attendees = null,
        CancellationToken cancellationToken = default)
    {
        ValidateMailbox(mailbox);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownEventId);
        ValidateInterval(startAt, endAt);
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZone);
        if (attendees is not null)
        {
            ValidateAttendees(attendees);
        }

        var current = await GetEventAsync(mailbox, ownEventId, cancellationToken).ConfigureAwait(false);
        ValidateCurrentTeamsEvent(current);
        var calendarEvents = await ListCalendarViewAsync(mailbox, startAt, endAt, cancellationToken).ConfigureAwait(false);
        var conflicts = FindBlockingEvents(calendarEvents, ownEventId, startAt, endAt);
        if (conflicts.Length > 0)
        {
            return GraphEventRescheduleResult.Conflict(current, conflicts);
        }

        var needsUpdate = ToUtc(current.Start) != startAt.ToUniversalTime()
            || ToUtc(current.End) != endAt.ToUniversalTime()
            || (attendees is not null && !HaveSameAttendees(
                attendees.Select(ToGraphAttendee), current.Attendees ?? []));
        var updated = current;
        if (needsUpdate)
        {
            var patch = new GraphUpdateEventRequest
            {
                Start = ToGraphTime(startAt, timeZone),
                End = ToGraphTime(endAt, timeZone),
                Attendees = attendees?.Select(ToGraphAttendee).ToArray()
            };
            var uri = BuildUserUri(mailbox, $"events/{Uri.EscapeDataString(ownEventId)}");
            using (var request = await CreateRequestAsync(HttpMethod.Patch, uri, preferUtc: true, cancellationToken))
            {
                request.Content = JsonContent(patch);
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                await EnsureSuccessAsync(response, "update event", cancellationToken).ConfigureAwait(false);
            }

            updated = await GetEventAsync(mailbox, ownEventId, cancellationToken).ConfigureAwait(false);
            VerifyRescheduleReadback(current, updated, startAt, endAt, attendees);
        }

        var finalCalendarEvents = await ListCalendarViewAsync(mailbox, startAt, endAt, cancellationToken).ConfigureAwait(false);
        var finalConflicts = FindBlockingEvents(finalCalendarEvents, ownEventId, startAt, endAt);
        return finalConflicts.Length > 0
            ? GraphEventRescheduleResult.Conflict(updated, finalConflicts)
            : GraphEventRescheduleResult.Updated(updated);
    }

    private static GraphCalendarEvent[] FindBlockingEvents(
        IEnumerable<GraphCalendarEvent> calendarEvents,
        string ownEventId,
        DateTimeOffset startAt,
        DateTimeOffset endAt) => calendarEvents
            .Where(item => !item.IsCancelled
                && !string.Equals(item.ShowAs, "free", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(item.Id, ownEventId, StringComparison.Ordinal)
                && Overlaps(item, startAt, endAt))
            .ToArray();

    private async Task<GraphCalendarEventPage> GetPageAsync(
        Uri uri,
        string operation,
        CancellationToken cancellationToken)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, uri, preferUtc: true, cancellationToken);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, operation, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<GraphCalendarEventPage>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new JsonException($"Microsoft Graph {operation} response was empty.");
    }

    private async Task<HttpRequestMessage> CreateRequestAsync(
        HttpMethod method,
        Uri uri,
        bool preferUtc,
        CancellationToken cancellationToken)
    {
        EnsureGraphUri(uri);
        var token = await _tokenProvider.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Microsoft Graph access token provider returned an empty token.");
        }

        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation(
            "Prefer",
            preferUtc ? "IdType=\"ImmutableId\", outlook.timezone=\"UTC\"" : "IdType=\"ImmutableId\"");
        return request;
    }

    private Uri BuildUserUri(string mailbox, string relativePath) =>
        string.Equals(mailbox, "me", StringComparison.OrdinalIgnoreCase)
            ? new(_graphBaseUri, $"me/{relativePath}")
            : new(_graphBaseUri, $"users/{Uri.EscapeDataString(mailbox)}/{relativePath}");

    private Uri? GetNextLink(string? nextLink)
    {
        if (string.IsNullOrWhiteSpace(nextLink))
        {
            return null;
        }

        if (!Uri.TryCreate(nextLink, UriKind.Absolute, out var nextUri))
        {
            throw new HttpRequestException("Microsoft Graph returned a non-absolute next link.");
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

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var graphCode = await TryReadGraphErrorCodeAsync(response, cancellationToken).ConfigureAwait(false);
            throw new GraphCalendarApiException(operation, response.StatusCode, graphCode);
        }
    }

    private static async Task<string?> TryReadGraphErrorCodeAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (document.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String)
            {
                var value = code.GetString();
                return value is { Length: > 0 and <= 100 }
                    && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
                    ? value
                    : null;
            }
        }
        catch (JsonException)
        {
            // Keep provider response bodies out of exception text; status code is sufficient.
        }

        return null;
    }

    private static async Task<GraphCalendarEvent> ReadEventAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<GraphCalendarEvent>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new JsonException("Microsoft Graph event response was empty.");
    }

    private static void VerifyRescheduleReadback(
        GraphCalendarEvent before,
        GraphCalendarEvent after,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        IReadOnlyCollection<GraphCalendarAttendeeDraft>? requestedAttendees)
    {
        if (!ToUtc(before.Start).HasValue || !ToUtc(before.End).HasValue)
        {
            throw new GraphCalendarConsistencyException("Graph event interval could not be read before the update.");
        }

        if (ToUtc(after.Start) != startAt.ToUniversalTime() || ToUtc(after.End) != endAt.ToUniversalTime())
        {
            throw new GraphCalendarConsistencyException("Graph event readback did not match the requested interval.");
        }

        if (!Equals(before.Body, after.Body))
        {
            throw new GraphCalendarConsistencyException("Graph event body changed during the interval update; Teams meeting content could not be verified.");
        }

        if (before.IsOnlineMeeting == true
            && (after.IsOnlineMeeting != true
                || !string.Equals(before.OnlineMeetingProvider, after.OnlineMeetingProvider, StringComparison.Ordinal)
                || before.Body is null
                || after.Body is null
                || string.IsNullOrWhiteSpace(before.OnlineMeeting?.JoinUrl)
                || !string.Equals(before.OnlineMeeting!.JoinUrl, after.OnlineMeeting?.JoinUrl, StringComparison.Ordinal)))
        {
            throw new GraphCalendarConsistencyException("Graph event readback no longer verifies its Teams body, provider, or join URL.");
        }

        var expectedAttendees = requestedAttendees is null
            ? before.Attendees ?? []
            : requestedAttendees.Select(ToGraphAttendee).ToArray();
        if (!HaveSameAttendees(expectedAttendees, after.Attendees ?? []))
        {
            throw new GraphCalendarConsistencyException("Graph event readback did not preserve the expected participant set.");
        }

    }

    private static void ValidateCurrentTeamsEvent(GraphCalendarEvent current)
    {
        if (current.IsOnlineMeeting != true
            || !string.Equals(current.OnlineMeetingProvider, "teamsForBusiness", StringComparison.Ordinal)
            || current.Body is null
            || string.IsNullOrWhiteSpace(current.OnlineMeeting?.JoinUrl))
        {
            throw new GraphCalendarConsistencyException(
                "Graph event cannot be safely rescheduled without its Teams body, provider, and join URL.");
        }
    }

    private static bool HaveSameAttendees(
        IEnumerable<GraphCalendarAttendee> expected,
        IEnumerable<GraphCalendarAttendee> actual)
    {
        static string Key(GraphCalendarAttendee item) =>
            $"{item.EmailAddress?.Address?.Trim().ToLowerInvariant()}|{item.Type?.Trim().ToLowerInvariant()}";

        return expected.Select(Key).Order(StringComparer.Ordinal)
            .SequenceEqual(actual.Select(Key).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private static bool Overlaps(GraphCalendarEvent item, DateTimeOffset startAt, DateTimeOffset endAt)
    {
        var itemStart = ToUtc(item.Start);
        var itemEnd = ToUtc(item.End);
        return itemStart.HasValue
            && itemEnd.HasValue
            && itemStart.Value < endAt.ToUniversalTime()
            && startAt.ToUniversalTime() < itemEnd.Value;
    }

    private static DateTimeOffset? ToUtc(GraphDateTimeTimeZone? value)
    {
        if (string.IsNullOrWhiteSpace(value?.DateTime)
            || !DateTimeOffset.TryParse(
                value.DateTime,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return null;
        }

        return parsed.ToUniversalTime();
    }

    private static GraphDateTimeTimeZone ToUtcGraphTime(DateTimeOffset value) => new()
    {
        DateTime = FormatUtc(value),
        TimeZone = "UTC"
    };

    private static GraphDateTimeTimeZone ToGraphTime(DateTimeOffset value, string timeZone)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (TimeZoneNotFoundException exception)
        {
            throw new ArgumentException("Time zone is not recognized by this host.", nameof(timeZone), exception);
        }
        catch (InvalidTimeZoneException exception)
        {
            throw new ArgumentException("Time zone is invalid on this host.", nameof(timeZone), exception);
        }

        var local = TimeZoneInfo.ConvertTime(value, zone);
        return new GraphDateTimeTimeZone
        {
            DateTime = local.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            TimeZone = timeZone
        };
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static string Query(params (string Key, string Value)[] values) =>
        string.Join('&', values.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

    private static string EscapeODataLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static StringContent JsonContent<T>(T value) =>
        new(JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8, "application/json");

    private static GraphCalendarAttendee ToGraphAttendee(GraphCalendarAttendeeDraft attendee) => new()
    {
        EmailAddress = new GraphEmailAddress { Address = attendee.Address.Trim(), Name = attendee.Name?.Trim() },
        Type = attendee.Type.ToString().ToLowerInvariant()
    };

    private static void ValidateDraft(GraphCalendarEventDraft draft)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.TimeZone);
        ValidateInterval(draft.StartAt, draft.EndAt);
        ValidateAttendees(draft.Attendees);
        _ = ToGraphTime(draft.StartAt, draft.TimeZone);
        _ = ToGraphTime(draft.EndAt, draft.TimeZone);
    }

    private static void ValidateAttendees(IEnumerable<GraphCalendarAttendeeDraft> attendees)
    {
        ArgumentNullException.ThrowIfNull(attendees);
        var seenAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attendee in attendees)
        {
            ArgumentNullException.ThrowIfNull(attendee);
            ArgumentException.ThrowIfNullOrWhiteSpace(attendee.Address);
            if (!seenAddresses.Add(attendee.Address.Trim()))
            {
                throw new ArgumentException("An event cannot contain duplicate attendee addresses.", nameof(attendees));
            }
        }
    }

    private static void ValidateMailbox(string mailbox) => ArgumentException.ThrowIfNullOrWhiteSpace(mailbox);

    private static void ValidateStableValue(string value, string parameterName, int maxLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > maxLength || value.Any(char.IsControl))
        {
            throw new ArgumentException($"Value must contain at most {maxLength} non-control characters.", parameterName);
        }
    }

    private static void ValidateInterval(DateTimeOffset startAt, DateTimeOffset endAt)
    {
        if (startAt.ToUniversalTime() >= endAt.ToUniversalTime())
        {
            throw new ArgumentException("Calendar interval start must be earlier than its end.");
        }
    }

    private sealed class GraphGetScheduleRequest
    {
        public required string[] Schedules { get; init; }
        public required GraphDateTimeTimeZone StartTime { get; init; }
        public required GraphDateTimeTimeZone EndTime { get; init; }
        public required int AvailabilityViewInterval { get; init; }
    }

    private sealed class GraphGetScheduleResponse
    {
        public List<GraphScheduleEntry>? Value { get; init; }
    }

    private sealed class GraphCreateEventRequest
    {
        public required string Subject { get; init; }
        public required GraphEventBody Body { get; init; }
        public required GraphDateTimeTimeZone Start { get; init; }
        public required GraphDateTimeTimeZone End { get; init; }
        public required GraphCalendarAttendee[] Attendees { get; init; }
        public required bool IsOnlineMeeting { get; init; }
        public required string OnlineMeetingProvider { get; init; }
        public required string TransactionId { get; init; }
        public required GraphSingleValueExtendedProperty[] SingleValueExtendedProperties { get; init; }
    }

    private sealed class GraphUpdateEventRequest
    {
        public required GraphDateTimeTimeZone Start { get; init; }
        public required GraphDateTimeTimeZone End { get; init; }
        public GraphCalendarAttendee[]? Attendees { get; init; }
    }
}

public enum GraphCalendarAttendeeType
{
    Required,
    Optional,
    Resource
}

public sealed record GraphCalendarAttendeeDraft(
    string Address,
    string? Name = null,
    GraphCalendarAttendeeType Type = GraphCalendarAttendeeType.Required);

public sealed record GraphCalendarEventDraft(
    string Subject,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string TimeZone,
    IReadOnlyCollection<GraphCalendarAttendeeDraft> Attendees,
    string? BodyHtml = null);

public sealed record GraphScheduleInfo(IReadOnlyList<GraphScheduleEntry> Schedules);

public sealed record GraphEventRescheduleResult(
    bool HasConflict,
    GraphCalendarEvent Event,
    IReadOnlyList<GraphCalendarEvent> ConflictingEvents)
{
    internal static GraphEventRescheduleResult Conflict(
        GraphCalendarEvent current,
        IReadOnlyList<GraphCalendarEvent> conflicts) => new(true, current, conflicts);

    internal static GraphEventRescheduleResult Updated(GraphCalendarEvent updated) => new(false, updated, []);
}

public sealed class GraphCalendarEvent
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("subject")]
    public string? Subject { get; init; }

    [JsonPropertyName("start")]
    public GraphDateTimeTimeZone? Start { get; init; }

    [JsonPropertyName("end")]
    public GraphDateTimeTimeZone? End { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("seriesMasterId")]
    public string? SeriesMasterId { get; init; }

    [JsonPropertyName("changeKey")]
    public string? ChangeKey { get; init; }

    [JsonPropertyName("transactionId")]
    public string? TransactionId { get; init; }

    [JsonPropertyName("isCancelled")]
    public bool IsCancelled { get; init; }

    [JsonPropertyName("showAs")]
    public string? ShowAs { get; init; }

    [JsonPropertyName("isOnlineMeeting")]
    public bool? IsOnlineMeeting { get; init; }

    [JsonPropertyName("onlineMeetingProvider")]
    public string? OnlineMeetingProvider { get; init; }

    [JsonPropertyName("onlineMeeting")]
    public GraphOnlineMeetingInfo? OnlineMeeting { get; init; }

    [JsonPropertyName("body")]
    public GraphEventBody? Body { get; init; }

    [JsonPropertyName("attendees")]
    public GraphCalendarAttendee[]? Attendees { get; init; }

    [JsonPropertyName("singleValueExtendedProperties")]
    public GraphSingleValueExtendedProperty[]? SingleValueExtendedProperties { get; init; }

    public string? GetMarker() => SingleValueExtendedProperties?
        .FirstOrDefault(item => string.Equals(item.Id, GraphCalendarAdapter.MarkerPropertyId, StringComparison.Ordinal))?
        .Value;
}

public sealed class GraphCalendarEventPage
{
    [JsonPropertyName("value")]
    public List<GraphCalendarEvent>? Value { get; init; }

    [JsonPropertyName("@odata.nextLink")]
    public string? NextLink { get; init; }
}

public sealed class GraphScheduleEntry
{
    [JsonPropertyName("scheduleId")]
    public string? ScheduleId { get; init; }

    [JsonPropertyName("availabilityView")]
    public string? AvailabilityView { get; init; }

    [JsonPropertyName("scheduleItems")]
    public GraphScheduleItem[]? ScheduleItems { get; init; }

    [JsonPropertyName("error")]
    public GraphScheduleError? Error { get; init; }
}

public sealed class GraphScheduleItem
{
    [JsonPropertyName("start")]
    public GraphDateTimeTimeZone? Start { get; init; }

    [JsonPropertyName("end")]
    public GraphDateTimeTimeZone? End { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("subject")]
    public string? Subject { get; init; }

    [JsonPropertyName("location")]
    public string? Location { get; init; }
}

public sealed class GraphScheduleError
{
    [JsonPropertyName("responseCode")]
    public string? ResponseCode { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

public sealed class GraphDateTimeTimeZone
{
    [JsonPropertyName("dateTime")]
    public string? DateTime { get; init; }

    [JsonPropertyName("timeZone")]
    public string? TimeZone { get; init; }
}

public sealed class GraphCalendarAttendee
{
    [JsonPropertyName("emailAddress")]
    public GraphEmailAddress? EmailAddress { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("status")]
    public GraphResponseStatus? Status { get; init; }
}

public sealed class GraphEmailAddress
{
    [JsonPropertyName("address")]
    public string? Address { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

public sealed class GraphResponseStatus
{
    [JsonPropertyName("response")]
    public string? Response { get; init; }

    [JsonPropertyName("time")]
    public string? Time { get; init; }
}

public sealed class GraphOnlineMeetingInfo
{
    [JsonPropertyName("joinUrl")]
    public string? JoinUrl { get; init; }
}

public sealed class GraphEventBody : IEquatable<GraphEventBody>
{
    [JsonPropertyName("contentType")]
    public string? ContentType { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }

    public bool Equals(GraphEventBody? other) => other is not null
        && string.Equals(ContentType, other.ContentType, StringComparison.Ordinal)
        && string.Equals(Content, other.Content, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is GraphEventBody other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(ContentType, Content);
}

public sealed class GraphSingleValueExtendedProperty
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("value")]
    public string? Value { get; init; }
}

public sealed class GraphCalendarConsistencyException(string message) : InvalidOperationException(message);
