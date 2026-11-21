using System.Net;
using System.Text;
using System.Text.Json;
using Justina.Api.Infrastructure.Microsoft365;

namespace Justina.UnitTests.Infrastructure.Microsoft365;

public sealed class GraphCalendarAdapterTests
{
    private static readonly DateTimeOffset StartAt = DateTimeOffset.Parse("2026-11-02T13:00:00Z");
    private static readonly DateTimeOffset EndAt = DateTimeOffset.Parse("2026-11-02T14:00:00Z");

    [Fact]
    public async Task GetScheduleAsync_posts_UTC_window_and_deserializes_schedule_items()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Contains("/users/organizer%40example.com/calendar/getSchedule", request.Uri.AbsoluteUri, StringComparison.Ordinal);
            Assert.Equal("Bearer test-token", request.Authorization);
            using var body = JsonDocument.Parse(request.Body!);
            Assert.Equal("organizer@example.com", body.RootElement.GetProperty("schedules")[0].GetString());
            Assert.Equal("UTC", body.RootElement.GetProperty("startTime").GetProperty("timeZone").GetString());
            Assert.Equal("2026-11-02T13:00:00.0000000Z", body.RootElement.GetProperty("startTime").GetProperty("dateTime").GetString());
            return Json(HttpStatusCode.OK, """
                {"value":[{"scheduleId":"organizer@example.com","availabilityView":"2","scheduleItems":[{"start":{"dateTime":"2026-11-02T13:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-11-02T13:30:00.0000000","timeZone":"UTC"},"status":"busy","subject":"Hearing","location":"Room 1"}]}]}
                """);
        });

        var result = await CreateAdapter(handler).GetScheduleAsync(
            "organizer@example.com", StartAt, EndAt, cancellationToken: TestContext.Current.CancellationToken);

        var schedule = Assert.Single(result.Schedules);
        Assert.Equal("2", schedule.AvailabilityView);
        Assert.Equal("busy", Assert.Single(schedule.ScheduleItems!).Status);
    }

    [Fact]
    public async Task ListCalendarViewAsync_follows_pages_and_keeps_occurrences_and_exceptions()
    {
        var page = 0;
        var handler = new RecordingHandler((request, _) =>
        {
            page++;
            if (page == 1)
            {
                Assert.Contains("calendarView", request.Uri.AbsolutePath, StringComparison.Ordinal);
                Assert.Contains("%24select", request.Uri.Query, StringComparison.Ordinal);
            }
            return page switch
            {
                1 => Json(HttpStatusCode.OK, """
                    {"value":[{"id":"occurrence-1","type":"occurrence","seriesMasterId":"series-1","start":{"dateTime":"2026-11-02T13:00:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-02T13:30:00Z","timeZone":"UTC"}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/users/organizer%40example.com/calendarView?$skiptoken=page-two"}
                    """),
                2 => Json(HttpStatusCode.OK, """
                    {"value":[{"id":"exception-1","type":"exception","seriesMasterId":"series-1","start":{"dateTime":"2026-11-02T13:30:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-02T14:00:00Z","timeZone":"UTC"}}]}
                    """),
                _ => throw new InvalidOperationException("Unexpected Graph request.")
            };
        });

        var events = await CreateAdapter(handler).ListCalendarViewAsync(
            "organizer@example.com", StartAt, EndAt, TestContext.Current.CancellationToken);

        Assert.Equal(2, events.Count);
        Assert.Equal("occurrence", events[0].Type);
        Assert.Equal("exception", events[1].Type);
        Assert.All(events, item => Assert.Equal("series-1", item.SeriesMasterId));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task CreateTeamsEventAsync_sends_stable_transaction_marker_attendees_and_teams_settings()
    {
        CapturedRequest? createRequest = null;
        var handler = new RecordingHandler((request, _) =>
        {
            createRequest = request;
            return Json(HttpStatusCode.Created, """
                {"id":"created-id","subject":"Intake","start":{"dateTime":"2026-11-02T13:00:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-02T14:00:00Z","timeZone":"UTC"},"transactionId":"stable-transaction","isOnlineMeeting":true,"onlineMeetingProvider":"teamsForBusiness","onlineMeeting":{"joinUrl":"https://teams.example/join"}}
                """);
        });
        var draft = new GraphCalendarEventDraft(
            "Intake",
            StartAt,
            EndAt,
            "UTC",
            [new GraphCalendarAttendeeDraft("client@example.com", "Client")],
            "Initial notes");

        var created = await CreateAdapter(handler).CreateTeamsEventAsync(
            "organizer@example.com",
            draft,
            "stable-transaction",
            "meeting-marker",
            TestContext.Current.CancellationToken);

        Assert.Equal("created-id", created.Id);
        Assert.True(created.IsOnlineMeeting);
        using var body = JsonDocument.Parse(createRequest!.Body!);
        var json = body.RootElement;
        Assert.Equal("stable-transaction", json.GetProperty("transactionId").GetString());
        Assert.True(json.GetProperty("isOnlineMeeting").GetBoolean());
        Assert.Equal("teamsForBusiness", json.GetProperty("onlineMeetingProvider").GetString());
        Assert.Equal("Initial notes", json.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal("client@example.com", json.GetProperty("attendees")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.Equal("meeting-marker", json.GetProperty("singleValueExtendedProperties")[0].GetProperty("value").GetString());
        Assert.Equal(GraphCalendarAdapter.MarkerPropertyId, json.GetProperty("singleValueExtendedProperties")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task FindEventsByMarkerAsync_follows_all_pages_and_filters_exact_marker()
    {
        var page = 0;
        var handler = new RecordingHandler((request, _) =>
        {
            page++;
            if (page == 1)
            {
                Assert.Contains("singleValueExtendedProperties", Uri.UnescapeDataString(request.Uri.Query), StringComparison.Ordinal);
            }
            return page switch
            {
                1 => Json(HttpStatusCode.OK, """
                    {"value":[{"id":"match-one","singleValueExtendedProperties":[{"id":"String {A812E06B-2FD2-44BB-98AA-632604A4BDF1} Name JustinaOperationMarker","value":"marker-1"}]}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/users/organizer%40example.com/events?$skiptoken=page-two"}
                    """),
                2 => Json(HttpStatusCode.OK, """
                    {"value":[{"id":"match-two","singleValueExtendedProperties":[{"id":"String {A812E06B-2FD2-44BB-98AA-632604A4BDF1} Name JustinaOperationMarker","value":"marker-1"}]},{"id":"other","singleValueExtendedProperties":[{"id":"String {A812E06B-2FD2-44BB-98AA-632604A4BDF1} Name JustinaOperationMarker","value":"marker-2"}]}]}
                    """),
                _ => throw new InvalidOperationException("Unexpected Graph request.")
            };
        });

        var events = await CreateAdapter(handler).FindEventsByMarkerAsync(
            "organizer@example.com", "marker-1", TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "match-one", "match-two" }, events.Select(item => item.Id));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task RescheduleEventAsync_excludes_only_exact_own_id_and_preserves_body_and_participants()
    {
        var eventReadCount = 0;
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Get && request.Uri.AbsolutePath.EndsWith("/events/own-id", StringComparison.Ordinal))
            {
                eventReadCount++;
                return eventReadCount == 1
                    ? Json(HttpStatusCode.OK, EventJson("own-id", StartAt, EndAt, "<html>Teams meeting blob</html>", "client@example.com"))
                    : Json(HttpStatusCode.OK, EventJson("own-id", StartAt.AddDays(1), EndAt.AddDays(1), "<html>Teams meeting blob</html>", "client@example.com"));
            }

            if (request.Method == HttpMethod.Get && request.Uri.AbsolutePath.EndsWith("/calendarView", StringComparison.Ordinal))
            {
                // The event has the same subject and interval but is not the owned event ID.
                return Json(HttpStatusCode.OK, """
                    {"value":[{"id":"own-id","subject":"Intake","type":"singleInstance","start":{"dateTime":"2026-11-02T13:00:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-02T14:00:00Z","timeZone":"UTC"}}]}
                    """);
            }

            if (request.Method == HttpMethod.Patch)
            {
                using var patch = JsonDocument.Parse(request.Body!);
                Assert.False(patch.RootElement.TryGetProperty("body", out var bodyProperty));
                Assert.False(patch.RootElement.TryGetProperty("attendees", out var attendeesProperty));
                Assert.False(request.Headers.ContainsKey("If-Match"));
                return Json(HttpStatusCode.OK, "{}");
            }

            throw new InvalidOperationException($"Unexpected request {request.Method} {request.Uri}.");
        });

        var result = await CreateAdapter(handler).RescheduleEventAsync(
            "organizer@example.com",
            "own-id",
            StartAt.AddDays(1),
            EndAt.AddDays(1),
            "UTC",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.HasConflict);
        Assert.Equal("own-id", result.Event.Id);
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task RescheduleEventAsync_does_not_patch_when_another_overlapping_event_exists()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Get && request.Uri.AbsolutePath.EndsWith("/events/own-id", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, EventJson("own-id", StartAt, EndAt, "body", "client@example.com"));
            }

            if (request.Method == HttpMethod.Get && request.Uri.AbsolutePath.EndsWith("/calendarView", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, """
                    {"value":[{"id":"different-event","subject":"Same subject","type":"exception","seriesMasterId":"other-series","start":{"dateTime":"2026-11-03T13:15:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-03T13:45:00Z","timeZone":"UTC"}}]}
                    """);
            }

            throw new InvalidOperationException("A conflicting reschedule must not PATCH the event.");
        });

        var result = await CreateAdapter(handler).RescheduleEventAsync(
            "organizer@example.com",
            "own-id",
            StartAt.AddDays(1),
            EndAt.AddDays(1),
            "UTC",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.HasConflict);
        Assert.Equal("different-event", Assert.Single(result.ConflictingEvents).Id);
        Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task RescheduleEventAsync_reports_a_third_party_event_that_appears_after_patch()
    {
        var eventReadCount = 0;
        var calendarReadCount = 0;
        var handler = new RecordingHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Get && request.Uri.AbsolutePath.EndsWith("/events/own-id", StringComparison.Ordinal))
            {
                eventReadCount++;
                return eventReadCount == 1
                    ? Json(HttpStatusCode.OK, EventJson("own-id", StartAt, EndAt, "<html>Teams meeting blob</html>", "client@example.com"))
                    : Json(HttpStatusCode.OK, EventJson("own-id", StartAt.AddDays(1), EndAt.AddDays(1), "<html>Teams meeting blob</html>", "client@example.com"));
            }

            if (request.Method == HttpMethod.Get && request.Uri.AbsolutePath.EndsWith("/calendarView", StringComparison.Ordinal))
            {
                calendarReadCount++;
                return calendarReadCount == 1
                    ? Json(HttpStatusCode.OK, """
                        {"value":[{"id":"own-id","start":{"dateTime":"2026-11-03T13:00:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-03T14:00:00Z","timeZone":"UTC"}}]}
                        """)
                    : Json(HttpStatusCode.OK, """
                        {"value":[{"id":"own-id","start":{"dateTime":"2026-11-03T13:00:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-03T14:00:00Z","timeZone":"UTC"}},{"id":"external-event","subject":"External booking","start":{"dateTime":"2026-11-03T13:15:00Z","timeZone":"UTC"},"end":{"dateTime":"2026-11-03T13:45:00Z","timeZone":"UTC"}}]}
                        """);
            }

            if (request.Method == HttpMethod.Patch)
            {
                return Json(HttpStatusCode.OK, "{}");
            }

            throw new InvalidOperationException("Unexpected Graph request.");
        });

        var result = await CreateAdapter(handler).RescheduleEventAsync(
            "organizer@example.com",
            "own-id",
            StartAt.AddDays(1),
            EndAt.AddDays(1),
            "UTC",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.HasConflict);
        Assert.Equal("own-id", result.Event.Id);
        Assert.Equal("external-event", Assert.Single(result.ConflictingEvents).Id);
        Assert.Contains(handler.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task Pagination_rejects_next_link_outside_configured_graph_origin()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {"value":[],"@odata.nextLink":"https://attacker.example/steal?token=true"}
            """));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            CreateAdapter(handler).ListCalendarViewAsync(
                "organizer@example.com", StartAt, EndAt, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Graph_api_failures_expose_only_normalized_diagnostics()
    {
        var response = Json(HttpStatusCode.BadRequest, """
            {"error":{"code":"ErrorInvalidRequest","message":"private attendee details"}}
            """);
        var handler = new RecordingHandler((_, _) => response);
        var draft = new GraphCalendarEventDraft(
            "Intake",
            StartAt,
            EndAt,
            "UTC",
            [new GraphCalendarAttendeeDraft("private@example.com", "Private attendee")],
            "Initial notes");

        var exception = await Assert.ThrowsAsync<GraphCalendarApiException>(() =>
            CreateAdapter(handler).CreateTeamsEventAsync(
                "organizer@example.com",
                draft,
                "stable-transaction",
                "meeting-marker",
                TestContext.Current.CancellationToken));

        Assert.Equal("create event", exception.Operation);
        Assert.Equal((HttpStatusCode?)HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("ErrorInvalidRequest", exception.GraphErrorCode);
        Assert.DoesNotContain("private attendee", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private@example.com", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static GraphCalendarAdapter CreateAdapter(RecordingHandler handler) =>
        new(new HttpClient(handler), new StubTokenProvider());

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static string EventJson(
        string id,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string body,
        string attendee) => JsonSerializer.Serialize(new
        {
            id,
            subject = "Intake",
            start = new { dateTime = startAt.UtcDateTime.ToString("O"), timeZone = "UTC" },
            end = new { dateTime = endAt.UtcDateTime.ToString("O"), timeZone = "UTC" },
            type = "singleInstance",
            changeKey = "change-1",
            isOnlineMeeting = true,
            onlineMeetingProvider = "teamsForBusiness",
            onlineMeeting = new { joinUrl = "https://teams.example/join" },
            body = new { contentType = "html", content = body },
            attendees = new[]
            {
                new
                {
                    emailAddress = new { address = attendee, name = "Client" },
                    type = "required",
                    status = new { response = "none", time = "2026-11-01T00:00:00Z" }
                }
            }
        });

    private sealed class StubTokenProvider : IGraphAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult("test-token");
    }

    private sealed class RecordingHandler(Func<CapturedRequest, CancellationToken, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var captured = new CapturedRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization?.ToString(),
                request.Headers.ToDictionary(item => item.Key, item => item.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            Requests.Add(captured);
            return responseFactory(captured, cancellationToken);
        }
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        Uri Uri,
        string? Authorization,
        IReadOnlyDictionary<string, string[]> Headers,
        string? Body)
    {
        public bool HeadersContains(string headerName) => Headers.ContainsKey(headerName);
    }
}
