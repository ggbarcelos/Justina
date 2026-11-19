using Justina.Api.Infrastructure.Microsoft365;
using System.Collections;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.IntegrationTests.Features.Scheduling;

[Collection(AuthApiTestCollection.Name)]
public sealed class SchedulingTests
{
    private static readonly DateTimeOffset FirstStart = new(2040, 5, 12, 14, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstEnd = FirstStart.AddHours(1);
    private static readonly string OptionsPath = BuildOptionsPath(Guid.Parse("00000000-0000-0000-0000-000000000099"));
    private static readonly string MeetingPath = $"/api/v1/attendances/00000000-0000-0000-0000-000000000099/meeting";
    private static readonly string OperationPath = "/api/v1/attendances/00000000-0000-0000-0000-000000000099/meeting/operations/00000000-0000-0000-0000-000000000098";

    [Theory]
    [InlineData("GET", "options")]
    [InlineData("POST", "meeting")]
    [InlineData("PUT", "meeting")]
    [InlineData("GET", "operation")]
    public async Task Every_scheduling_route_requires_a_session(string method, string route)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        using var client = factory.CreateInternalClient();
        var path = RoutePath(route);
        var csrf = method == "GET" ? null : await GetCsrfAsync(client, cancellationToken);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(CreateRequest(1));
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        }

        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        using var response = await client.SendAsync(request, cancellationToken);

        AssertSchedulingStatus(response, HttpStatusCode.Unauthorized, $"anonymous {method} {path}");
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    public async Task Meeting_commands_reject_missing_csrf_before_parsing_the_body(string method)
    {
        using var factory = new SchedulingApiFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), MeetingPath)
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A valid CSRF token is required.", await AccessEndpointTestSupport.ReadProblemTitleAsync(
            response, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Accepted_request_is_durable_202_with_location_and_does_not_claim_confirmation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 1, cancellationToken);

        // If Graph is unavailable, the request still records a durable intention.
        // The API must not turn a post-acceptance external failure into a fresh 503.
        factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var expectedVersion = await ReadAttendanceRevisionAsync(factory, scenario.AttendanceIds[0], cancellationToken);
        using var response = await SendMeetingAsync(
            scenario.Client,
            HttpMethod.Post,
            scenario.AttendanceIds[0],
            scenario.Csrf,
            Guid.NewGuid().ToString("N"),
            expectedVersion,
            FirstStart,
            FirstEnd,
            cancellationToken);

        var accepted = await AssertAcceptedPendingAsync(response, scenario.Client, scenario.AttendanceIds[0], cancellationToken);
        Assert.True(factory.ExternalTransport.Requests.Count <= 1,
            "The HTTP admission path must not run a second independent Graph attempt after durably accepting the operation.");
        Assert.NotEqual(Guid.Empty, accepted.OperationId);
    }

    [Fact]
    public async Task Replay_with_original_revision_returns_the_same_pending_operation_before_revision_validation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 1, cancellationToken);
        var attendanceId = scenario.AttendanceIds[0];
        var expectedVersion = await ReadAttendanceRevisionAsync(factory, attendanceId, cancellationToken);
        var key = Guid.NewGuid().ToString("N");

        using var first = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, attendanceId, scenario.Csrf, key, expectedVersion,
            FirstStart, FirstEnd, cancellationToken);
        var accepted = await AssertAcceptedPendingAsync(first, scenario.Client, attendanceId, cancellationToken);

        // Advance the attendance revision outside this command to make its original
        // expectedVersion stale while preserving the idempotency key and payload.
        await AdvanceAttendanceRevisionAsync(factory, attendanceId, scenario.User.AdminUserId, cancellationToken);

        using var replay = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, attendanceId, scenario.Csrf, key, expectedVersion,
            FirstStart, FirstEnd, cancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var replayed = await ReadOperationAsync(replay, cancellationToken);
        var replayOperationId = replayed.OperationId
            ?? ReadOperationId(replayed.Root, ResolveResponseLocation(replay, scenario.Client));
        Assert.Equal(accepted.OperationId, replayOperationId);
        Assert.Equal("pending", replayed.State);
        AssertNoConfirmedMeeting(replayed.Root);
    }

    [Fact]
    public async Task New_idempotency_key_with_a_stale_revision_returns_conflict_for_a_non_overlapping_interval()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 2, cancellationToken);
        var firstAttendanceId = scenario.AttendanceIds[0];
        var firstVersion = await ReadAttendanceRevisionAsync(factory, firstAttendanceId, cancellationToken);
        using var firstReservation = await SendMeetingAsync(
            scenario.Client,
            HttpMethod.Post,
            firstAttendanceId,
            scenario.Csrf,
            Guid.NewGuid().ToString("N"),
            firstVersion,
            FirstStart,
            FirstEnd,
            cancellationToken);
        _ = await AssertAcceptedPendingAsync(firstReservation, scenario.Client, firstAttendanceId, cancellationToken);

        var staleAttendanceId = scenario.AttendanceIds[1];
        var originalVersion = await ReadAttendanceRevisionAsync(factory, staleAttendanceId, cancellationToken);

        await AdvanceAttendanceRevisionAsync(factory, staleAttendanceId, scenario.User.AdminUserId, cancellationToken);

        using var staleCommand = await SendMeetingAsync(
            scenario.Client,
            HttpMethod.Post,
            staleAttendanceId,
            scenario.Csrf,
            Guid.NewGuid().ToString("N"),
            originalVersion,
            FirstStart.AddDays(2),
            FirstEnd.AddDays(2),
            cancellationToken);

        AssertSchedulingStatus(staleCommand, HttpStatusCode.Conflict, "a new key with a stale expectedVersion and non-overlapping interval");
    }

    [Fact]
    public async Task Polling_reauthorizes_and_an_operation_from_another_attendance_is_hidden()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 2, cancellationToken);
        var attendanceId = scenario.AttendanceIds[0];
        var expectedVersion = await ReadAttendanceRevisionAsync(factory, attendanceId, cancellationToken);

        using var acceptedResponse = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, attendanceId, scenario.Csrf, Guid.NewGuid().ToString("N"),
            expectedVersion, FirstStart, FirstEnd, cancellationToken);
        var accepted = await AssertAcceptedPendingAsync(acceptedResponse, scenario.Client, attendanceId, cancellationToken);

        using var authorizedPoll = await scenario.Client.GetAsync(accepted.Location, cancellationToken);
        AssertSchedulingStatus(authorizedPoll, HttpStatusCode.OK, "polling an operation within the authorized attendance");
        var polled = await ReadOperationAsync(authorizedPoll, cancellationToken);
        Assert.Equal(accepted.OperationId, ReadRequiredOperationId(polled.Root));
        Assert.Equal("pending", polled.State);
        Assert.True(polled.Root.TryGetProperty("requestedInterval", out var requestedInterval),
            "Operation polling must return the requested interval.");
        Assert.Equal(JsonValueKind.Object, requestedInterval.ValueKind);
        Assert.True(requestedInterval.TryGetProperty("start", out _));
        Assert.True(requestedInterval.TryGetProperty("end", out _));
        AssertExplicitNullConfirmedMeeting(polled.Root);

        factory.SetAccessDecision(ResourceAccessDecision.Forbidden);
        using var revokedPoll = await scenario.Client.GetAsync(accepted.Location, cancellationToken);
        AssertSchedulingStatus(revokedPoll, HttpStatusCode.Forbidden, "poll after resource authorization is revoked");

        factory.SetAccessDecision(ResourceAccessDecision.Allowed);
        using var crossAttendancePoll = await scenario.Client.GetAsync(
            OperationLocation(scenario.Client, scenario.AttendanceIds[1], accepted.OperationId),
            cancellationToken);
        AssertSchedulingStatus(crossAttendancePoll, HttpStatusCode.NotFound, "polling an operation through another attendance");

        using var unknownOperationPoll = await scenario.Client.GetAsync(
            OperationLocation(scenario.Client, attendanceId, Guid.NewGuid()),
            cancellationToken);
        AssertSchedulingStatus(unknownOperationPoll, HttpStatusCode.NotFound, "polling an unknown operation");

        using var unknownAttendancePoll = await scenario.Client.GetAsync(
            OperationLocation(scenario.Client, Guid.NewGuid(), accepted.OperationId),
            cancellationToken);
        AssertSchedulingStatus(unknownAttendancePoll, HttpStatusCode.NotFound, "polling through an unknown attendance");
    }

    [Fact]
    public async Task A_granted_session_without_the_scheduling_action_is_forbidden()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 1, cancellationToken);
        factory.SetAccessDecision(ResourceAccessDecision.Forbidden);

        using var response = await scenario.Client.GetAsync(
            BuildOptionsPath(scenario.AttendanceIds[0]),
            cancellationToken);

        AssertSchedulingStatus(response, HttpStatusCode.Forbidden, "session without the requested scheduling action");
    }

    [Fact]
    public async Task Local_overlap_and_same_key_with_a_different_payload_return_conflict()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 2, cancellationToken);
        var firstAttendance = scenario.AttendanceIds[0];
        var firstVersion = await ReadAttendanceRevisionAsync(factory, firstAttendance, cancellationToken);
        var key = Guid.NewGuid().ToString("N");

        using var first = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, firstAttendance, scenario.Csrf, key, firstVersion,
            FirstStart, FirstEnd, cancellationToken);
        _ = await AssertAcceptedPendingAsync(first, scenario.Client, firstAttendance, cancellationToken);

        using var overlap = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, scenario.AttendanceIds[1], scenario.Csrf,
            Guid.NewGuid().ToString("N"),
            await ReadAttendanceRevisionAsync(factory, scenario.AttendanceIds[1], cancellationToken),
            FirstStart.AddMinutes(30), FirstEnd.AddMinutes(30), cancellationToken);
        AssertSchedulingStatus(overlap, HttpStatusCode.Conflict, "a second attendance reserving an overlapping local interval");

        using var activeReschedule = await SendMeetingAsync(
            scenario.Client, HttpMethod.Put, firstAttendance, scenario.Csrf, Guid.NewGuid().ToString("N"),
            firstVersion, FirstStart.AddDays(1), FirstEnd.AddDays(1), cancellationToken);
        AssertSchedulingStatus(activeReschedule, HttpStatusCode.Conflict, "rescheduling while the meeting already has an active mutation");

        using var payloadMismatch = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, firstAttendance, scenario.Csrf, key, firstVersion,
            FirstStart.AddDays(1), FirstEnd.AddDays(1), cancellationToken);
        AssertSchedulingStatus(payloadMismatch, HttpStatusCode.Conflict, "reusing the idempotency key with a different payload");
    }

    [Theory]
    [InlineData("conflict")]
    [InlineData("failed")]
    public async Task Terminal_replay_returns_the_same_operation_with_200_and_its_terminal_state(string terminalState)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 1, cancellationToken);
        var attendanceId = scenario.AttendanceIds[0];
        var expectedVersion = await ReadAttendanceRevisionAsync(factory, attendanceId, cancellationToken);
        var key = Guid.NewGuid().ToString("N");

        using var first = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, attendanceId, scenario.Csrf, key, expectedVersion,
            FirstStart, FirstEnd, cancellationToken);
        var accepted = await AssertAcceptedPendingAsync(first, scenario.Client, attendanceId, cancellationToken);
        await SetOperationStateAsync(factory, accepted.OperationId, terminalState, cancellationToken);
        await AdvanceAttendanceRevisionAsync(factory, attendanceId, scenario.User.AdminUserId, cancellationToken);

        using var replay = await SendMeetingAsync(
            scenario.Client, HttpMethod.Post, attendanceId, scenario.Csrf, key, expectedVersion,
            FirstStart, FirstEnd, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = await ReadOperationAsync(replay, cancellationToken);
        Assert.Equal((Guid?)accepted.OperationId, replayed.OperationId);
        Assert.Equal(terminalState, replayed.State);
        AssertNoConfirmedMeeting(replayed.Root);
    }

    [Fact]
    public async Task Availability_failure_returns_503_without_creating_a_durable_operation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 1, cancellationToken);
        var operationCountBefore = await CountSchedulingOperationsAsync(
            factory, scenario.AttendanceIds[0], cancellationToken);
        factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        using var response = await scenario.Client.GetAsync(
            BuildOptionsPath(scenario.AttendanceIds[0]),
            cancellationToken);

        AssertSchedulingStatus(response, HttpStatusCode.ServiceUnavailable, "unreliable Graph availability query");
        var operationCountAfter = await CountSchedulingOperationsAsync(
            factory, scenario.AttendanceIds[0], cancellationToken);
        Assert.Equal(operationCountBefore, operationCountAfter);
    }

    [Fact]
    public async Task Availability_success_returns_options_without_persisting_a_reservation_or_operation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, attendanceCount: 1, cancellationToken);
        var attendanceId = scenario.AttendanceIds[0];
        var operationCountBefore = await CountSchedulingOperationsAsync(factory, attendanceId, cancellationToken);
        var reservationCountBefore = await CountSchedulingReservationsAsync(factory, cancellationToken);

        // An unoccupied schedule and empty calendar window let the endpoint exercise
        // its successful Graph-read path. The contract defines the HTTP result and
        // non-reservation behavior, but intentionally leaves the options DTO open.
        factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                value = new[]
                {
                    new
                    {
                        scheduleId = "organizer@example.test",
                        availabilityView = "000000000000",
                        scheduleItems = Array.Empty<object>()
                    }
                }
            })
        });
        factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { value = Array.Empty<object>() })
        });

        using var response = await scenario.Client.GetAsync(
            BuildOptionsPath(attendanceId),
            cancellationToken);

        AssertSchedulingStatus(response, HttpStatusCode.OK, "reliable Graph availability query");
        Assert.True(response.Headers.CacheControl?.NoStore == true,
            "Authenticated business responses must not be cached.");
        Assert.NotEmpty(factory.ExternalTransport.Requests);

        var operationCountAfter = await CountSchedulingOperationsAsync(factory, attendanceId, cancellationToken);
        var reservationCountAfter = await CountSchedulingReservationsAsync(factory, cancellationToken);
        Assert.Equal(operationCountBefore, operationCountAfter);
        Assert.Equal(reservationCountBefore, reservationCountAfter);
    }

    private static string RoutePath(string route) => route switch
    {
        "options" => OptionsPath,
        "meeting" => MeetingPath,
        "operation" => OperationPath,
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown scheduling route.")
    };

    private static string BuildOptionsPath(Guid attendanceId) =>
        $"/api/v1/attendances/{attendanceId:D}/schedule-options"
        + $"?start={Uri.EscapeDataString(FirstStart.ToString("O"))}"
        + $"&end={Uri.EscapeDataString(FirstEnd.ToString("O"))}"
        + "&timeZone=America%2FSao_Paulo&durationMinutes=60";

    private static string BuildMeetingPath(Guid attendanceId) =>
        $"/api/v1/attendances/{attendanceId:D}/meeting";

    private static string BuildOperationPath(Guid attendanceId, Guid operationId) =>
        $"/api/v1/attendances/{attendanceId:D}/meeting/operations/{operationId:D}";

    private static object CreateRequest(long expectedVersion) => new
    {
        start = FirstStart,
        end = FirstEnd,
        timeZone = "America/Sao_Paulo",
        participants = new[] { "cliente@example.test" },
        expectedVersion
    };

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var response = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(response?.Token));
        return response!.Token;
    }

    private static async Task<HttpResponseMessage> SendMeetingAsync(
        HttpClient client,
        HttpMethod method,
        Guid attendanceId,
        string csrf,
        string idempotencyKey,
        long expectedVersion,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, BuildMeetingPath(attendanceId))
        {
            Content = JsonContent.Create(new
            {
                start,
                end,
                timeZone = "America/Sao_Paulo",
                participants = new[] { "cliente@example.test" },
                expectedVersion
            })
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<AcceptedOperation> AssertAcceptedPendingAsync(
        HttpResponseMessage response,
        HttpClient client,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        AssertSchedulingStatus(response, HttpStatusCode.Accepted, "durable meeting command acceptance");
        Assert.NotNull(response.Headers.Location);
        var location = ResolveResponseLocation(response, client);
        Assert.Equal(
            $"/api/v1/attendances/{attendanceId:D}/meeting/operations",
            location.AbsolutePath[..location.AbsolutePath.LastIndexOf('/')]);

        var document = await ReadOperationAsync(response, cancellationToken);
        Assert.Equal("pending", document.State);
        AssertNoConfirmedMeeting(document.Root);
        var operationId = ReadOperationId(document.Root, location);
        return new AcceptedOperation(operationId, location);
    }

    private static async Task<OperationDocument> ReadOperationAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement.Clone();
        var state = root.TryGetProperty("state", out var stateElement) ? stateElement.GetString() : null;
        Assert.False(string.IsNullOrWhiteSpace(state), "Scheduling operation representation must expose its state.");
        Guid? operationId = root.TryGetProperty("operationId", out var id) ? id.GetGuid() : null;
        return new OperationDocument(root, state!, operationId);
    }

    private static Uri ResolveResponseLocation(HttpResponseMessage response, HttpClient client)
    {
        Assert.NotNull(response.Headers.Location);
        return response.Headers.Location!.IsAbsoluteUri
            ? response.Headers.Location
            : new Uri(client.BaseAddress!, response.Headers.Location);
    }

    private static Guid ReadOperationId(JsonElement root, Uri location)
    {
        if (root.TryGetProperty("operationId", out var id))
        {
            return id.GetGuid();
        }

        var lastSegment = location.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[^1];
        Assert.True(Guid.TryParse(lastSegment, out var operationId), "Location must end with the opaque operation ID.");
        return operationId;
    }

    private static Guid ReadRequiredOperationId(JsonElement root)
    {
        Assert.True(root.TryGetProperty("operationId", out var id),
            "A successful operation poll must include operationId in its JSON representation.");
        Assert.Equal(JsonValueKind.String, id.ValueKind);
        return id.GetGuid();
    }

    private static Uri OperationLocation(HttpClient client, Guid attendanceId, Guid operationId) =>
        new(client.BaseAddress!, BuildOperationPath(attendanceId, operationId));

    private static void AssertNoConfirmedMeeting(JsonElement root)
    {
        Assert.False(
            root.TryGetProperty("confirmedMeeting", out var confirmedMeeting)
            && confirmedMeeting.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined,
            "An accepted or failed request must not report a confirmed meeting.");
    }

    private static void AssertExplicitNullConfirmedMeeting(JsonElement root)
    {
        Assert.True(root.TryGetProperty("confirmedMeeting", out var confirmedMeeting),
            "Operation polling must include confirmedMeeting explicitly.");
        Assert.Equal(JsonValueKind.Null, confirmedMeeting.ValueKind);
    }

    private static async Task<SchedulingScenario> CreateScenarioAsync(
        SchedulingApiFactory factory,
        int attendanceCount,
        CancellationToken cancellationToken)
    {
        Assert.InRange(attendanceCount, 1, 2);
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
        var attendanceIds = new List<Guid>(attendanceCount)
        {
            await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId, cancellationToken)
        };
        if (attendanceCount == 2)
        {
            attendanceIds.Add(await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId, cancellationToken));
        }

        return new SchedulingScenario(factory, user, partnerId, client, csrf, attendanceIds, cancellationToken);
    }

    private static async Task<long> ReadAttendanceRevisionAsync(
        JustinaWebApplicationFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        var attendance = await LeadFlowTestSupport.ReadAttendanceAsync(factory, attendanceId, cancellationToken);
        var revision = attendance.GetType().GetProperty("Revision")?.GetValue(attendance);
        Assert.IsType<long>(revision);
        return (long)revision!;
    }

    private static async Task AdvanceAttendanceRevisionAsync(
        JustinaWebApplicationFactory factory,
        Guid attendanceId,
        Guid assignedUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var attendance = await dbContext.Attendances.SingleAsync(item => item.Id == attendanceId, cancellationToken);
        attendance.Assign(assignedUserId, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task SetOperationStateAsync(
        JustinaWebApplicationFactory factory,
        Guid operationId,
        string state,
        CancellationToken cancellationToken)
    {
        var apiAssembly = typeof(JustinaDbContext).Assembly;
        var entityType = apiAssembly.GetType("Justina.Api.Features.Scheduling.SchedulingOperationEntity");
        Assert.True(entityType is not null,
            "T106 test-first expectation: SchedulingOperationEntity must be mapped before terminal replay can be seeded.");

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var mappedEntity = dbContext.Model.GetEntityTypes().SingleOrDefault(item => item.ClrType == entityType);
        Assert.True(mappedEntity is not null, "SchedulingOperationEntity must be part of the EF model.");
        var setMethod = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(method => method.Name == "Set" && method.IsGenericMethodDefinition && method.GetParameters().Length == 0)
            .MakeGenericMethod(entityType!);
        var set = (IEnumerable)setMethod.Invoke(dbContext, null)!;
        var operation = set.Cast<object>().SingleOrDefault(item => ReadGuid(item, "Id") == operationId);
        Assert.True(operation is not null, $"Scheduling operation {operationId:D} must be durable before replay.");
        var stateProperty = operation!.GetType().GetProperty("State");
        Assert.True(stateProperty is not null, "SchedulingOperationEntity must expose its persisted state.");
        var convertedState = stateProperty!.PropertyType.IsEnum
            ? Enum.Parse(stateProperty.PropertyType, state, ignoreCase: true)
            : state;
        stateProperty.SetValue(operation, convertedState);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task<int> CountSchedulingOperationsAsync(
        JustinaWebApplicationFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        var entityType = typeof(JustinaDbContext).Assembly
            .GetType("Justina.Api.Features.Scheduling.SchedulingOperationEntity");
        Assert.True(entityType is not null,
            "T106 test-first expectation: SchedulingOperationEntity must be mapped to verify that availability reads do not reserve time.");

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var mappedEntity = dbContext.Model.GetEntityTypes().SingleOrDefault(item => item.ClrType == entityType);
        Assert.True(mappedEntity is not null, "SchedulingOperationEntity must be part of the EF model.");
        var setMethod = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(method => method.Name == "Set" && method.IsGenericMethodDefinition && method.GetParameters().Length == 0)
            .MakeGenericMethod(entityType!);
        var set = (IEnumerable)setMethod.Invoke(dbContext, null)!;
        var attendanceProperty = entityType!.GetProperty("AttendanceId");
        Assert.True(attendanceProperty is not null,
            "SchedulingOperationEntity must be scoped to its attendance for idempotency and ownership checks.");
        cancellationToken.ThrowIfCancellationRequested();
        return set.Cast<object>().Count(item =>
            attendanceProperty!.GetValue(item) is Guid operationAttendanceId
            && operationAttendanceId == attendanceId);
    }

    private static async Task<int> CountSchedulingReservationsAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        var entityType = typeof(JustinaDbContext).Assembly
            .GetType("Justina.Api.Features.Scheduling.MeetingReservationEntity");
        Assert.True(entityType is not null,
            "T106 test-first expectation: MeetingReservationEntity must be mapped to verify that availability reads do not reserve time.");

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var mappedEntity = dbContext.Model.GetEntityTypes().SingleOrDefault(item => item.ClrType == entityType);
        Assert.True(mappedEntity is not null, "MeetingReservationEntity must be part of the EF model.");
        var setMethod = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(method => method.Name == "Set" && method.IsGenericMethodDefinition && method.GetParameters().Length == 0)
            .MakeGenericMethod(entityType!);
        var set = (IEnumerable)setMethod.Invoke(dbContext, null)!;
        cancellationToken.ThrowIfCancellationRequested();
        return set.Cast<object>().Count();
    }

    private static Guid ReadGuid(object instance, string propertyName)
    {
        var value = instance.GetType().GetProperty(propertyName)?.GetValue(instance);
        Assert.IsType<Guid>(value);
        return (Guid)value!;
    }

    private static void AssertSchedulingStatus(HttpResponseMessage response, HttpStatusCode expected, string operation)
    {
        Assert.True(
            response.StatusCode == expected,
            $"T035 scheduling contract: {operation} expected {(int)expected}, observed {(int)response.StatusCode}. "
            + "A 404 is the known tests-first baseline while T039 has not mapped the route yet.");
    }

    private sealed record AcceptedOperation(Guid OperationId, Uri Location);

    private sealed record OperationDocument(JsonElement Root, string State, Guid? OperationId);

    private sealed class SchedulingScenario : IAsyncDisposable
    {
        private readonly SchedulingApiFactory factory;
        private readonly Guid partnerId;
        private readonly CancellationToken cancellationToken;

        public SchedulingScenario(
            SchedulingApiFactory factory,
            AppIdentityUser user,
            Guid partnerId,
            HttpClient client,
            string csrf,
            IReadOnlyList<Guid> attendanceIds,
            CancellationToken cancellationToken)
        {
            this.factory = factory;
            this.partnerId = partnerId;
            this.cancellationToken = cancellationToken;
            User = user;
            Client = client;
            Csrf = csrf;
            AttendanceIds = attendanceIds;
        }

        public AppIdentityUser User { get; }
        public HttpClient Client { get; }
        public string Csrf { get; }
        public IReadOnlyList<Guid> AttendanceIds { get; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            foreach (var attendanceId in AttendanceIds)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId, cancellationToken);
            }

            await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId, cancellationToken);
            await factory.DeleteUserAsync(User.Id, cancellationToken);
        }
    }
}

internal sealed class SchedulingApiFactory : JustinaWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped<IGraphCalendarAdapter>(_ => new GraphCalendarAdapter(CreateExternalHttpClient(), new FixtureToken()));
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton<SchedulingTestResourceAccessPolicy>();
            services.AddSingleton<IResourceAccessPolicy>(provider =>
                provider.GetRequiredService<SchedulingTestResourceAccessPolicy>());
        });
    }

    private sealed class FixtureToken : IGraphAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult("fixture");
    }

    public void SetAccessDecision(ResourceAccessDecision decision) =>
        Services.GetRequiredService<SchedulingTestResourceAccessPolicy>().Decision = decision;
}

internal sealed class SchedulingTestResourceAccessPolicy : IResourceAccessPolicy
{
    private int decision = (int)ResourceAccessDecision.Allowed;

    public ResourceAccessDecision Decision
    {
        get => (ResourceAccessDecision)Volatile.Read(ref decision);
        set => Volatile.Write(ref decision, (int)value);
    }

    public ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(Decision);
}
