using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Claims;
using Justina.Api.Features.Access;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.IntegrationTests.Infrastructure;

[Collection(AuthApiTestCollection.Name)]
public sealed class WorkerAuthorizationTests
{
    internal static readonly Assembly ApiAssembly = typeof(JustinaDbContext).Assembly;
    private const string SyntheticPurpose = SyntheticMinutesGenerationPurposePolicy.PurposeKey;

    [Fact]
    public async Task Worker_persists_AI_output_as_proposed_without_confirming_fields()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        var meeting = await CreateSyntheticMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);
        factory.AiTransport.Response = new MinutesAiResponse([new MinutesAiFieldProposal("subject", "synthetic proposal")]);

        await EnqueueMinutesAsync(factory, user, attendanceId, meeting.MeetingId, version: 1, cancellationToken);
        await ProcessPendingMinutesAsync(factory, cancellationToken);

        Assert.Single(factory.AiTransport.Calls);
        Assert.Equal(0, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var operation = await db.ExternalOperations.AsNoTracking().SingleAsync(
            x => x.AttendanceId == attendanceId && x.OperationType == GenerateMinutesHandler.OperationType,
            cancellationToken);
        Assert.Equal(ExternalOperationState.Succeeded, operation.State);
        var minute = await db.Minutes.AsNoTracking().Include(x => x.Versions).ThenInclude(x => x.Fields)
            .SingleAsync(x => x.MeetingId == meeting.MeetingId, cancellationToken);
        var version = Assert.Single(minute.Versions);
        Assert.Equal(MinuteVersionStates.Draft, version.State);
        Assert.Null(version.ConfirmedAt);
        var field = Assert.Single(version.Fields);
        Assert.Equal(MinuteFieldStates.Proposed, field.State);
        Assert.Equal("synthetic proposal", field.Value);
        Assert.Equal("ai", field.SourceOrigin);
        Assert.Equal(meeting.SourceId, field.SourceContentId);
        Assert.Null(field.ConfirmedAt);
        Assert.Null(field.ConfirmedByUserId);
    }

    [Fact]
    public async Task Worker_does_not_send_minutes_to_AI_when_content_authorization_is_revoked_after_enqueue()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await factory.MigrateAsync(cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        var meeting = await CreateSyntheticMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);

        await EnqueueMinutesAsync(factory, user, attendanceId, meeting.MeetingId, version: 1, cancellationToken);
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));

        await RevokeSyntheticAuthorizationAsync(factory, meeting.AuthorizationId, user.AdminUserId, cancellationToken);
        string? failureCode = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);

            await ProcessPendingMinutesAsync(factory, cancellationToken);
            Assert.Empty(factory.AiTransport.Calls);
            failureCode = await GetLatestFailureCodeAsync(factory, attendanceId, cancellationToken);
            if (failureCode is not null)
                break;
        }

        Assert.Equal("minutes_generation.authorization_unavailable", failureCode);
        Assert.True(factory.AccessPolicy.Decisions.Count(decision =>
            decision.Request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
            && decision.Allowed) >= 2);
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));
    }

    [Fact]
    public async Task Worker_does_not_send_minutes_to_AI_when_generate_permission_is_revoked_after_enqueue()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await factory.MigrateAsync(cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        var meeting = await CreateSyntheticMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);

        await EnqueueMinutesAsync(factory, user, attendanceId, meeting.MeetingId, version: 1, cancellationToken);
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));

        factory.SetGenerateMinutesPermission(granted: false);
        await ProcessPendingMinutesAsync(factory, cancellationToken);

        Assert.Contains(factory.AccessPolicy.Decisions, decision =>
            decision.Request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
            && decision.Request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow
            && !decision.Allowed);
        Assert.Empty(factory.AiTransport.Calls);
        Assert.Equal(
            "minutes_generation.permission_denied",
            await GetLatestFailureCodeAsync(factory, attendanceId, cancellationToken));
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));
    }

    [Fact]
    public async Task Worker_does_not_send_minutes_to_AI_when_verified_role_eligibility_is_revoked_after_enqueue()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await factory.MigrateAsync(cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        var meeting = await CreateSyntheticMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);

        await EnqueueMinutesAsync(factory, user, attendanceId, meeting.MeetingId, version: 1, cancellationToken);
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));

        factory.SetVerifiedRoleEligibility(granted: false);
        await ProcessPendingMinutesAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls);
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));
    }

    [Theory]
    [InlineData("evidence")]
    [InlineData("authorized-at")]
    [InlineData("role-verification")]
    [InlineData("purpose")]
    [InlineData("source-origin")]
    [InlineData("source-type")]
    public async Task Enqueue_rejects_minutes_when_persisted_content_facts_fail_closed(string invalidFact)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await factory.MigrateAsync(cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        var meeting = await CreateSyntheticMeetingAsync(
            factory,
            attendanceId,
            user.AdminUserId,
            cancellationToken,
            invalidFact: invalidFact);

        await EnqueueMinutesAsync(
            factory,
            user,
            attendanceId,
            meeting.MeetingId,
            version: 1,
            cancellationToken,
            expectedStatusCode: StatusCodes.Status409Conflict);

        Assert.Equal(0, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));
        Assert.Empty(factory.AiTransport.Calls);
    }

    [Fact]
    public async Task Worker_does_not_send_minutes_when_generation_purpose_policy_is_revoked_after_enqueue()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await factory.MigrateAsync(cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        var meeting = await CreateSyntheticMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);

        await EnqueueMinutesAsync(factory, user, attendanceId, meeting.MeetingId, version: 1, cancellationToken);
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));

        factory.SetPurposeEligibility(granted: false);
        await ProcessPendingMinutesAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls);
        Assert.Equal(
            "minutes_generation.authorization_unavailable",
            await GetLatestFailureCodeAsync(factory, attendanceId, cancellationToken));
        Assert.Equal(1, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));
    }

    [Fact]
    public async Task Enqueue_rejects_minutes_when_persisted_authorizing_role_is_unverified()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new MinutesWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await factory.MigrateAsync(cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var attendanceId = await CreateAttendanceAsync(factory, partnerId, user.AdminUserId, cancellationToken);
        var meeting = await CreateSyntheticMeetingAsync(
            factory,
            attendanceId,
            user.AdminUserId,
            cancellationToken,
            actorRoleVerified: false);

        await EnqueueMinutesAsync(
            factory,
            user,
            attendanceId,
            meeting.MeetingId,
            version: 1,
            cancellationToken,
            expectedStatusCode: StatusCodes.Status409Conflict);

        Assert.Equal(0, await CountPendingMinutesOperationsAsync(factory, attendanceId, cancellationToken));
        Assert.Empty(factory.AiTransport.Calls);
    }

    [Fact]
    public void Default_minutes_AI_transport_and_purpose_policy_are_fail_closed()
    {
        using var factory = new JustinaWebApplicationFactory();

        Assert.IsType<UnavailableMinutesAiTransport>(factory.Services.GetRequiredService<IMinutesAiTransport>());
        Assert.IsType<FailClosedMinutesGenerationPurposePolicy>(
            factory.Services.GetRequiredService<IMinutesGenerationPurposePolicy>());
        Assert.IsType<FailClosedMinutesGenerationRolePolicy>(
            factory.Services.GetRequiredService<IMinutesGenerationRolePolicy>());
    }

    private static async Task<Guid> CreateAttendanceAsync(
        MinutesWorkerApiFactory factory, Guid partnerId, Guid actorId, CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var now = DateTimeOffset.UtcNow;
        var leadId = Guid.NewGuid();
        var attendanceId = Guid.NewGuid();
        db.Leads.Add(new LeadEntity(leadId, partnerId, actorId, "Synthetic", "contact", "synthetic@example.test", "reason", "internal", now));
        db.Attendances.Add(new AttendanceEntity(attendanceId, leadId, partnerId, actorId, null, now));
        await db.SaveChangesAsync(cancellationToken);
        return attendanceId;
    }

    private static async Task<SyntheticMeeting> CreateSyntheticMeetingAsync(
        MinutesWorkerApiFactory factory,
        Guid attendanceId,
        Guid actorAdminUserId,
        CancellationToken cancellationToken,
        bool actorRoleVerified = true,
        string? invalidFact = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var createdAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var meetingId = Guid.NewGuid();
        var meetingStart = createdAt.AddDays(-2);
        var meetingEnd = meetingStart.AddHours(1);
        var meeting = new MeetingEntity(
            meetingId,
            attendanceId,
            actorAdminUserId,
            "t047-synthetic-tenant",
            "t047-synthetic@example.test",
            meetingStart,
            meetingEnd,
            "UTC",
            createdAt);
        meeting.MarkConfirmationPending(createdAt.AddSeconds(1));
        meeting.ConfirmVerified(
            meetingStart,
            meetingEnd,
            "UTC",
            $"t047-event-{meetingId:N}",
            null,
            $"https://teams.microsoft.com/l/meetup-join/{meetingId:N}",
            createdAt.AddSeconds(2));

        var occurredAt = createdAt.AddSeconds(3);
        var sourceId = Guid.NewGuid();
        var sourceOrigin = invalidFact == "source-origin" ? "teams-link" : "transcript";
        var contentType = invalidFact == "source-type" ? "recording" : "transcript";
        var purpose = invalidFact == "purpose" ? "different-purpose" : SyntheticPurpose;
        var evidenceReference = invalidFact == "evidence" ? null : "t047:test-fixture";
        var authorizedAt = invalidFact == "authorized-at"
            ? DateTimeOffset.UtcNow.AddHours(1)
            : occurredAt.AddSeconds(3);
        var isRoleVerified = actorRoleVerified && invalidFact != "role-verification";
        var content = new MeetingContent(
            sourceId,
            meetingId,
            sourceOrigin,
            contentType,
            "synthetic://t047/test-only-content",
            actorAdminUserId,
            occurredAt.AddSeconds(2));
        var authorization = ContentUseAuthorization.Record(
            meetingId,
            sourceId,
            purpose,
            actorAdminUserId,
            "t047-synthetic-test",
            isRoleVerified,
            evidenceReference,
            authorizedAt);

        dbContext.Meetings.Add(meeting);
        dbContext.MeetingOccurrences.Add(new MeetingOccurrence(
            Guid.NewGuid(),
            meetingId,
            occurredAt,
            actorAdminUserId,
            occurredAt.AddSeconds(1),
            "synthetic"));
        dbContext.MeetingContents.Add(content);
        dbContext.ContentUseAuthorizations.Add(authorization);
        await dbContext.SaveChangesAsync(cancellationToken);
        return new SyntheticMeeting(meetingId, sourceId, authorization.Id);
    }

    private static async Task RevokeSyntheticAuthorizationAsync(
        MinutesWorkerApiFactory factory,
        Guid authorizationId,
        Guid actorAdminUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var authorization = await dbContext.ContentUseAuthorizations.SingleAsync(
            item => item.Id == authorizationId,
            cancellationToken);
        authorization.Revoke(
            actorAdminUserId,
            "t047-synthetic-test",
            actorRoleVerified: true,
            "synthetic test revocation",
            "t047:revocation-fixture",
            DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task EnqueueMinutesAsync(
        MinutesWorkerApiFactory factory,
        AppIdentityUser user,
        Guid attendanceId,
        Guid meetingId,
        long version,
        CancellationToken cancellationToken,
        int expectedStatusCode = StatusCodes.Status202Accepted)
    {
        var handlerType = ApiAssembly.GetType("Justina.Api.Features.Minutes.GenerateMinutesHandler")
            ?? throw new InvalidOperationException("T047 must register GenerateMinutesHandler in the API host.");
        await using var scope = factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetService(handlerType)
            ?? throw new InvalidOperationException("GenerateMinutesHandler must be available to enqueue generation work.");
        var enqueue = handlerType.GetMethod("EnqueueAsync", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException("GenerateMinutesHandler must expose EnqueueAsync for the request-side use case.");
        var invocation = enqueue.Invoke(
            handler,
            [CreateAuthorizedContext(user), attendanceId, meetingId, version, cancellationToken]);
        if (invocation is not Task task)
        {
            throw new InvalidOperationException("EnqueueAsync must return Task<IResult>.");
        }

        await task;
        var enqueueResult = task.GetType().GetProperty("Result")?.GetValue(task) as IResult;
        Assert.NotNull(enqueueResult);
        Assert.Equal(
            expectedStatusCode,
            (enqueueResult as IStatusCodeHttpResult)?.StatusCode);
    }

    private static DefaultHttpContext CreateAuthorizedContext(AppIdentityUser user)
    {
        var now = DateTimeOffset.UtcNow;
        var session = new AuthSession(Guid.NewGuid(), user.Id, IdentityAudiences.Internal, now.AddSeconds(-1), now.AddHours(1));
        var context = new DefaultHttpContext();
        context.Features.Set(new PublicRequestContext(PublicAudience.Internal, new Uri("https://dashboard.justina.test")));
        context.Items[SessionValidator.ValidatedSessionItemKey] = new ValidatedSession(session, user);
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.Audience, IdentityAudiences.Internal),
            new Claim(JustinaSessionClaims.SecurityStamp, user.SecurityStamp!)
        ], "T047 synthetic fixture"));
        return context;
    }

    private static async Task<int> CountPendingMinutesOperationsAsync(
        MinutesWorkerApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.CountAsync(operation =>
            operation.AttendanceId == attendanceId
            && operation.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
            && operation.State == ExternalOperationState.Pending,
            cancellationToken);
    }

    private static async Task<string?> GetLatestFailureCodeAsync(
        MinutesWorkerApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.AsNoTracking()
            .Where(operation => operation.AttendanceId == attendanceId
                && operation.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes)
            .Select(operation => operation.LastFailureCode)
            .SingleAsync(cancellationToken);
    }

    private sealed record SyntheticMeeting(Guid MeetingId, Guid SourceId, Guid AuthorizationId);

    private static async Task ProcessPendingMinutesAsync(
        MinutesWorkerApiFactory factory,
        CancellationToken cancellationToken)
    {
        var handlerType = ApiAssembly.GetType("Justina.Api.Features.Minutes.GenerateMinutesHandler")
            ?? throw new InvalidOperationException(
                "T047 must register GenerateMinutesHandler in the API host so the worker can reauthorize queued work.");
        await using var scope = factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetService(handlerType)
            ?? throw new InvalidOperationException("GenerateMinutesHandler must be available to the worker scope.");
        var process = handlerType.GetMethod("ProcessPendingAsync", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException("GenerateMinutesHandler must expose ProcessPendingAsync for worker execution.");
        var result = process.Invoke(handler, [cancellationToken]);
        if (result is not Task task)
        {
            throw new InvalidOperationException("ProcessPendingAsync must return Task.");
        }

        await task;
    }
}

internal sealed class MinutesWorkerApiFactory : JustinaWebApplicationFactory
{
    private readonly MinutesWorkerAccessPolicy accessPolicy = new();
    private readonly RecordingMinutesAiTransport aiTransport = new();
    private readonly SyntheticMinutesGenerationPurposePolicy purposePolicy = new();
    private readonly SyntheticMinutesGenerationRolePolicy rolePolicy = new();

    public MinutesWorkerAccessPolicy AccessPolicy => accessPolicy;
    public RecordingMinutesAiTransport AiTransport => aiTransport;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton(accessPolicy);
            services.AddSingleton<IResourceAccessPolicy>(accessPolicy);

            services.RemoveAll<IMinutesGenerationPurposePolicy>();
            services.AddSingleton<IMinutesGenerationPurposePolicy>(purposePolicy);

            services.RemoveAll<IMinutesGenerationRolePolicy>();
            services.AddSingleton<IMinutesGenerationRolePolicy>(rolePolicy);

            var transportType = WorkerAuthorizationTests.ApiAssembly.GetType("Justina.Api.Features.Minutes.IMinutesAiTransport")
                ?? throw new InvalidOperationException(
                    "T047 must define IMinutesAiTransport so the test can prove no AI request was sent.");
            if (!transportType.IsInterface)
            {
                throw new InvalidOperationException("IMinutesAiTransport must be an interface for a recording test double.");
            }

            var transportProxy = RecordingDispatchProxy.Create(transportType, aiTransport);
            services.RemoveAll(transportType);
            services.Add(ServiceDescriptor.Singleton(transportType, transportProxy));
        });
    }

    public void SetGenerateMinutesPermission(bool granted) => accessPolicy.GenerateMinutesPermissionGranted = granted;

    public void SetPurposeEligibility(bool granted) => purposePolicy.IsApproved = granted;

    public void SetVerifiedRoleEligibility(bool granted) => rolePolicy.IsApproved = granted;
}

internal sealed class SyntheticMinutesGenerationPurposePolicy : IMinutesGenerationPurposePolicy
{
    public const string PurposeKey = "t047-synthetic-purpose";
    public bool IsApproved { get; set; } = true;

    public ValueTask<bool> IsApprovedAsync(string purpose, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(IsApproved && string.Equals(purpose, PurposeKey, StringComparison.Ordinal));
    }
}

internal sealed class SyntheticMinutesGenerationRolePolicy : IMinutesGenerationRolePolicy
{
    public bool IsApproved { get; set; } = true;

    public ValueTask<bool> IsApprovedAsync(string actorRole, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(IsApproved && string.Equals(actorRole, "t047-synthetic-test", StringComparison.Ordinal));
    }
}

internal sealed class MinutesWorkerAccessPolicy : IResourceAccessPolicy
{
    private readonly ConcurrentQueue<MinutesAccessDecision> decisions = new();

    public bool GenerateMinutesPermissionGranted { get; set; } = true;
    public IReadOnlyCollection<MinutesAccessDecision> Decisions => decisions.ToArray();

    public ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var isGenerateMinutesAction = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow;
        var allowed = !isGenerateMinutesAction || GenerateMinutesPermissionGranted;
        decisions.Enqueue(new MinutesAccessDecision(request, allowed));
        return ValueTask.FromResult(allowed ? ResourceAccessDecision.Allowed : ResourceAccessDecision.Forbidden);
    }
}

internal sealed record MinutesAccessDecision(ResourceAccessRequest Request, bool Allowed);

internal sealed record RecordedAiCall(MethodInfo? Method, object?[] Arguments);

internal sealed class RecordingMinutesAiTransport
{
    private readonly ConcurrentQueue<RecordedAiCall> calls = new();

    public IReadOnlyCollection<RecordedAiCall> Calls => calls.ToArray();
    public MinutesAiResponse? Response { get; set; }

    public object? Record(MethodInfo? method, object?[]? arguments)
    {
        calls.Enqueue(new RecordedAiCall(method, arguments ?? []));
        if (Response is not null && method?.ReturnType == typeof(Task<MinutesAiResponse>))
        {
            return Task.FromResult(Response);
        }
        return RecordingDispatchProxy.DefaultReturn(method?.ReturnType);
    }
}

public class RecordingDispatchProxy : DispatchProxy
{
    private RecordingMinutesAiTransport? recorder;

    internal static object Create(Type interfaceType, RecordingMinutesAiTransport recorder)
    {
        var proxy = (RecordingDispatchProxy)DispatchProxy.Create(interfaceType, typeof(RecordingDispatchProxy));
        proxy.recorder = recorder;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        recorder?.Record(targetMethod, args)
        ?? throw new InvalidOperationException("The recording AI transport proxy was not initialized.");

    internal static object? DefaultReturn(Type? returnType)
    {
        if (returnType is null || returnType == typeof(void))
        {
            return null;
        }

        if (returnType == typeof(Task))
        {
            return Task.CompletedTask;
        }

        if (returnType == typeof(ValueTask))
        {
            return ValueTask.CompletedTask;
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var resultType = returnType.GenericTypeArguments[0];
            var result = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(resultType)
                .Invoke(null, [result]);
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            var resultType = returnType.GenericTypeArguments[0];
            var result = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
            return Activator.CreateInstance(returnType, result);
        }

        return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
    }
}
