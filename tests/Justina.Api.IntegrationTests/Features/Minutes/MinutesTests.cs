using System.Net;
using System.Net.Http.Json;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.Scheduling;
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

namespace Justina.Api.IntegrationTests.Features.Minutes;

[Collection(AuthApiTestCollection.Name)]
public sealed class MinutesTests
{
    private static readonly Guid RouteAttendanceId = Guid.Parse("00000000-0000-0000-0000-000000000099");

    [Fact]
    public void Meeting_record_write_action_is_disabled_and_not_partner_assignable_by_default()
    {
        var action = JustinaAdministrationCatalog.Default.Actions.Single(item =>
            item.Grant.ActionKey == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords);

        Assert.False(action.IsEnabled);
        Assert.False(action.IsPartnerAssignable);
    }

    [Theory]
    [InlineData("POST", "occurrence")]
    [InlineData("POST", "content-authorization")]
    [InlineData("POST", "content-authorization/revoke")]
    [InlineData("POST", "content")]
    [InlineData("POST", "minutes/generate")]
    [InlineData("PUT", "minutes")]
    [InlineData("GET", "minutes")]
    [InlineData("POST", "minutes/confirm")]
    public async Task Every_occurrence_authorization_content_and_minutes_route_requires_a_session(
        string method,
        string relativeRoute)
    {
        using var factory = new MinutesApiFactory();
        using var client = factory.CreateInternalClient();
        var path = RoutePath(relativeRoute);
        var csrf = await GetCsrfAsync(client, TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET")
        {
            request.Content = JsonContent.Create(RequestBody(relativeRoute));
        }

        request.Headers.Add("X-CSRF-Token", csrf);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Minutes_review_uses_attendance_scoped_consult_permission_and_is_not_cacheable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        await using var scenario = await CreateManualScenarioAsync(factory, cancellationToken);
        await CreateConfirmedMeetingAsync(factory, scenario.AttendanceId, scenario.User.AdminUserId, cancellationToken);
        factory.AccessPolicy.ConsultMeetingPermissionGranted = true;
        factory.AccessPolicy.ClearRequests();

        using var response = await scenario.Client.GetAsync(
            RoutePath("minutes", scenario.AttendanceId),
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ConsultMeeting
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.Meeting
            && request.Target.AttendanceId == scenario.AttendanceId);
        Assert.DoesNotContain(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords);
        Assert.DoesNotContain(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes);
    }

    [Fact]
    public async Task Authorization_registration_fails_closed_while_the_business_policy_is_unapproved()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            RoutePath("content-authorization", scenario.AttendanceId),
            scenario.Csrf,
            RequestBody("content-authorization"),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Automatic_minutes_return_403_without_the_specific_AI_permission()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        factory.SetGenerateMinutesPermission(granted: false);

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            RoutePath("minutes/generate", scenario.AttendanceId),
            scenario.Csrf,
            RequestBody("minutes/generate"),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow);
    }

    [Fact]
    public async Task Automatic_minutes_return_409_without_current_meeting_content_authorization()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(
            factory, scenario.AttendanceId, scenario.User.AdminUserId, cancellationToken);

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            RoutePath("minutes/generate", scenario.AttendanceId),
            scenario.Csrf,
            new { meetingId, version = 1 },
            cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Manual_minute_put_succeeds_without_content_use_authorization_when_common_access_is_allowed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        await using var scenario = await CreateManualScenarioAsync(factory, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(
            factory,
            scenario.AttendanceId,
            scenario.User.AdminUserId,
            cancellationToken);
        // This fresh meeting has no ContentUseAuthorization record; only common resource access is allowed below.
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;
        factory.AccessPolicy.ClearRequests();

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Put,
            RoutePath("minutes", scenario.AttendanceId),
            scenario.Csrf,
            new
            {
                meetingId,
                expectedVersion = 0,
                fields = new[]
                {
                    new { name = "service", value = "consultoria" }
                }
            },
            cancellationToken);

        // The contract defines 200 as a new minute version and does not define a response DTO shape.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.Meeting);
        Assert.DoesNotContain(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ConsultMeeting);
        Assert.DoesNotContain(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes);
    }

    [Fact]
    public async Task Consultation_permission_alone_does_not_write_minutes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        await using var scenario = await CreateManualScenarioAsync(factory, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(
            factory,
            scenario.AttendanceId,
            scenario.User.AdminUserId,
            cancellationToken);
        factory.AccessPolicy.ConsultMeetingPermissionGranted = true;

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Put,
            RoutePath("minutes", scenario.AttendanceId),
            scenario.Csrf,
            new
            {
                meetingId,
                expectedVersion = 0,
                fields = new[] { new { name = "service", value = "consulta" } }
            },
            cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords);
        Assert.DoesNotContain(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ConsultMeeting);
        Assert.Equal(0, await CountMinutesAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Content_association_rejects_when_the_server_has_no_source_resolver()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        await using var scenario = await CreateManualScenarioAsync(factory, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(
            factory,
            scenario.AttendanceId,
            scenario.User.AdminUserId,
            cancellationToken);
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            RoutePath("content", scenario.AttendanceId),
            scenario.Csrf,
            ContentRequest(meetingId, Guid.NewGuid(), "graph-content-no-resolver", "private/source/no-resolver"),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await CountMeetingContentsAsync(factory, meetingId, cancellationToken));
    }

    [Fact]
    public async Task Content_association_requires_an_exact_server_verified_source_tuple()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory(useTestContentSourceResolver: true);
        await using var scenario = await CreateManualScenarioAsync(factory, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(
            factory,
            scenario.AttendanceId,
            scenario.User.AdminUserId,
            cancellationToken);
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;
        var sourceId = Guid.NewGuid();
        const string contentId = "graph-content-verified";
        const string reference = "private/source/verified";
        factory.ContentSourceResolver.VerifiedSource = new VerifiedMeetingContentSource(
            meetingId,
            contentId,
            "private/source/other",
            "transcript",
            "transcript",
            DateTimeOffset.UtcNow);

        using var mismatched = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            RoutePath("content", scenario.AttendanceId),
            scenario.Csrf,
            ContentRequest(meetingId, sourceId, contentId, reference),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, mismatched.StatusCode);
        Assert.Equal(0, await CountMeetingContentsAsync(factory, meetingId, cancellationToken));

        factory.ContentSourceResolver.VerifiedSource = new VerifiedMeetingContentSource(
            meetingId,
            contentId,
            reference,
            "transcript",
            "transcript",
            DateTimeOffset.UtcNow);
        using var verified = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            RoutePath("content", scenario.AttendanceId),
            scenario.Csrf,
            ContentRequest(meetingId, sourceId, contentId, reference),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, verified.StatusCode);
        Assert.Equal(1, await CountMeetingContentsAsync(factory, meetingId, cancellationToken));
    }

    [Fact]
    public async Task Revocation_requires_an_approved_role_and_does_not_write_a_fallback_role()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory(useTestRolePolicy: true);
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;
        await CreateConfirmedMeetingAsync(factory, scenario.AttendanceId, scenario.User.AdminUserId, cancellationToken);
        var meetingId = await GetMeetingIdAsync(factory, scenario.AttendanceId, cancellationToken);
        var authorizationId = await SeedContentAuthorizationAsync(
            factory,
            meetingId,
            scenario.User.AdminUserId,
            cancellationToken);

        using var denied = await SendRevocationAsync(scenario, authorizationId, cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(1, await ReadAuthorizationVersionAsync(factory, authorizationId, cancellationToken));

        factory.RolePolicy.IsApproved = true;
        using var approved = await SendRevocationAsync(scenario, authorizationId, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(2, await ReadAuthorizationVersionAsync(factory, authorizationId, cancellationToken));
    }

    private static object ContentRequest(Guid meetingId, Guid sourceId, string contentId, string reference) => new
    {
        meetingId,
        sourceId,
        type = "transcript",
        origin = "transcript",
        contentId,
        reference
    };

    private static async Task<int> CountMeetingContentsAsync(
        MinutesApiFactory factory,
        Guid meetingId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JustinaDbContext>().MeetingContents.CountAsync(
            content => content.MeetingId == meetingId,
            cancellationToken);
    }

    private static async Task<int> CountMinutesAsync(
        MinutesApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JustinaDbContext>().Minutes.CountAsync(
            minute => minute.AttendanceId == attendanceId,
            cancellationToken);
    }

    private static async Task<Guid> GetMeetingIdAsync(
        MinutesApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.Meetings.AsNoTracking()
            .Where(meeting => meeting.AttendanceId == attendanceId)
            .Select(meeting => meeting.Id)
            .SingleAsync(cancellationToken);
    }

    private static async Task<Guid> SeedContentAuthorizationAsync(
        MinutesApiFactory factory,
        Guid meetingId,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var now = DateTimeOffset.UtcNow;
        var sourceId = Guid.NewGuid();
        dbContext.MeetingContents.Add(new MeetingContent(
            sourceId,
            meetingId,
            "transcript",
            "transcript",
            "private/revocation-test/source",
            actorUserId,
            now,
            now,
            "revocation-test-content"));
        var authorization = ContentUseAuthorization.Record(
            meetingId,
            sourceId,
            "synthetic-purpose",
            actorUserId,
            "administrator",
            actorRoleVerified: true,
            "audit:synthetic-evidence",
            now);
        dbContext.ContentUseAuthorizations.Add(authorization);
        await dbContext.SaveChangesAsync(cancellationToken);
        return authorization.Id;
    }

    private static async Task<HttpResponseMessage> SendRevocationAsync(
        MinutesScenario scenario,
        Guid authorizationId,
        CancellationToken cancellationToken) =>
        await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            RoutePath("content-authorization/revoke", scenario.AttendanceId),
            scenario.Csrf,
            new { authorizationId, version = 1, reason = "withdrawn" },
            cancellationToken);

    private static async Task<long> ReadAuthorizationVersionAsync(
        MinutesApiFactory factory,
        Guid authorizationId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return (await dbContext.ContentUseAuthorizations.AsNoTracking()
            .SingleAsync(item => item.Id == authorizationId, cancellationToken)).Version;
    }

    private static async Task<MinutesScenario> CreateScenarioAsync(
        MinutesApiFactory factory,
        CancellationToken cancellationToken)
    {
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
        var attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId, cancellationToken);
        return new MinutesScenario(client, user, attendanceId, csrf);
    }

    private static async Task<MinutesScenario> CreateManualScenarioAsync(
        MinutesApiFactory factory,
        CancellationToken cancellationToken)
    {
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(
            emailConfirmed: true,
            cancellationToken: cancellationToken,
            administrator: false);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        return new MinutesScenario(client, user, attendanceId, csrf);
    }

    private static async Task<Guid> CreateAttendanceAsync(
        MinutesApiFactory factory,
        Guid partnerId,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var now = DateTimeOffset.UtcNow;
        var leadId = Guid.NewGuid();
        var attendanceId = Guid.NewGuid();
        dbContext.Leads.Add(new LeadEntity(
            leadId,
            partnerId,
            actorUserId,
            "Manual minute test",
            "+5511999999999",
            $"lead-{leadId:N}@example.test",
            "Integration test attendance",
            "internal",
            now));
        dbContext.Attendances.Add(new AttendanceEntity(
            attendanceId,
            leadId,
            partnerId,
            actorUserId,
            assignedToUserId: null,
            createdAt: now));
        await dbContext.SaveChangesAsync(cancellationToken);
        return attendanceId;
    }

    private static async Task<Guid> CreateConfirmedMeetingAsync(
        MinutesApiFactory factory,
        Guid attendanceId,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var id = Guid.NewGuid();
        var createdAt = DateTimeOffset.UtcNow;
        var confirmedStartAt = createdAt.AddDays(1);
        var confirmedEndAt = confirmedStartAt.AddHours(1);
        var meeting = new MeetingEntity(
            id,
            attendanceId,
            actorUserId,
            "integration-tenant",
            "organizer@example.test",
            confirmedStartAt,
            confirmedEndAt,
            "UTC",
            createdAt);
        meeting.MarkConfirmationPending(createdAt.AddSeconds(1));
        meeting.ConfirmVerified(
            confirmedStartAt,
            confirmedEndAt,
            "UTC",
            $"graph-event-{id:N}",
            null,
            $"https://teams.microsoft.com/l/meetup-join/{id:N}",
            createdAt.AddSeconds(2));
        dbContext.Meetings.Add(meeting);
        await dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var response = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(response?.Token));
        return response!.Token;
    }

    private static string RoutePath(string relativeRoute, Guid? attendanceId = null)
    {
        var suffix = relativeRoute switch
        {
            "occurrence" => "meeting/occurrence",
            "content-authorization" => "meeting/content-authorization",
            "content-authorization/revoke" => "meeting/content-authorization/revoke",
            "content" => "meeting/content",
            "minutes/generate" => "minutes/generate",
            "minutes" => "minutes",
            "minutes/confirm" => "minutes/confirm",
            _ => throw new ArgumentOutOfRangeException(nameof(relativeRoute), relativeRoute, "Unknown T043 route.")
        };

        return $"/api/v1/attendances/{(attendanceId ?? RouteAttendanceId):D}/{suffix}";
    }

    private static object RequestBody(string relativeRoute) => relativeRoute switch
    {
        "occurrence" => new { occurred = true, expectedVersion = 1 },
        "content-authorization" => new
        {
            meetingId = Guid.NewGuid(),
            sourceId = Guid.NewGuid(),
            purpose = "purpose-under-review",
            evidenceReference = "audit:evidence"
        },
        "content-authorization/revoke" => new { authorizationId = Guid.NewGuid(), version = 1, reason = "withdrawn" },
        "content" => new
        {
            meetingId = Guid.NewGuid(),
            sourceId = Guid.NewGuid(),
            type = "transcript",
            origin = "transcript",
            contentId = "graph-artifact-1",
            reference = "private/meeting-content/1"
        },
        "minutes/generate" => new { meetingId = Guid.NewGuid(), version = 1 },
        "minutes" => new
        {
            meetingId = Guid.NewGuid(),
            expectedVersion = 0,
            fields = new[] { new { name = "service", value = "consultoria" } }
        },
        "minutes/confirm" => new { version = 1 },
        _ => throw new ArgumentOutOfRangeException(nameof(relativeRoute), relativeRoute, "Unknown T043 body.")
    };

    private sealed class MinutesScenario(
        HttpClient client,
        AppIdentityUser user,
        Guid attendanceId,
        string csrf) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public AppIdentityUser User { get; } = user;
        public Guid AttendanceId { get; } = attendanceId;
        public string Csrf { get; } = csrf;

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class MinutesApiFactory : JustinaWebApplicationFactory
{
    private readonly bool useTestContentSourceResolver;
    private readonly bool useTestRolePolicy;

    public MinutesApiFactory(bool useTestContentSourceResolver = false, bool useTestRolePolicy = false)
    {
        this.useTestContentSourceResolver = useTestContentSourceResolver;
        this.useTestRolePolicy = useTestRolePolicy;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton<MinutesTestResourceAccessPolicy>();
            services.AddSingleton<IResourceAccessPolicy>(provider =>
                provider.GetRequiredService<MinutesTestResourceAccessPolicy>());

            if (useTestContentSourceResolver)
            {
                services.RemoveAll<IMeetingContentSourceResolver>();
                services.AddSingleton<MinutesTestContentSourceResolver>();
                services.AddSingleton<IMeetingContentSourceResolver>(provider =>
                    provider.GetRequiredService<MinutesTestContentSourceResolver>());
            }

            if (useTestRolePolicy)
            {
                services.RemoveAll<IMinutesGenerationRolePolicy>();
                services.AddSingleton<MinutesTestGenerationRolePolicy>();
                services.AddSingleton<IMinutesGenerationRolePolicy>(provider =>
                    provider.GetRequiredService<MinutesTestGenerationRolePolicy>());
            }
        });
    }

    public MinutesTestResourceAccessPolicy AccessPolicy => Services.GetRequiredService<MinutesTestResourceAccessPolicy>();
    public MinutesTestContentSourceResolver ContentSourceResolver => Services.GetRequiredService<MinutesTestContentSourceResolver>();
    public MinutesTestGenerationRolePolicy RolePolicy => Services.GetRequiredService<MinutesTestGenerationRolePolicy>();

    public void SetGenerateMinutesPermission(bool granted) => AccessPolicy.GenerateMinutesPermissionGranted = granted;
}

internal sealed class MinutesTestResourceAccessPolicy : IResourceAccessPolicy
{
    private readonly List<ResourceAccessRequest> requests = [];

    public bool ConsultMeetingPermissionGranted { get; set; }
    public bool ManageMeetingRecordsPermissionGranted { get; set; }
    public bool GenerateMinutesPermissionGranted { get; set; } = true;
    public IReadOnlyList<ResourceAccessRequest> Requests => requests;

    public void ClearRequests()
    {
        lock (requests)
        {
            requests.Clear();
        }
    }

    public ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (requests)
        {
            requests.Add(request);
        }

        var isGenerateMinutesAction = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow;
        var isConsultMeetingAction = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ConsultMeeting
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.Meeting;
        var isManageMeetingRecordsAction = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.Meeting;
        var denied = isGenerateMinutesAction
            ? !GenerateMinutesPermissionGranted
            : isConsultMeetingAction
                ? !ConsultMeetingPermissionGranted
                : isManageMeetingRecordsAction && !ManageMeetingRecordsPermissionGranted;
        var allowed = !denied;
        return ValueTask.FromResult(allowed ? ResourceAccessDecision.Allowed : ResourceAccessDecision.Forbidden);
    }
}

internal sealed class MinutesTestContentSourceResolver : IMeetingContentSourceResolver
{
    public VerifiedMeetingContentSource? VerifiedSource { get; set; }

    public ValueTask<VerifiedMeetingContentSource?> ResolveAsync(
        Guid meetingId,
        string contentId,
        string privateReference,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(VerifiedSource);
    }
}

internal sealed class MinutesTestGenerationRolePolicy : IMinutesGenerationRolePolicy
{
    public bool IsApproved { get; set; }

    public ValueTask<bool> IsApprovedAsync(string actorRole, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(IsApproved && (actorRole is "administrator" or "lawyer" or "commercial"));
    }
}
