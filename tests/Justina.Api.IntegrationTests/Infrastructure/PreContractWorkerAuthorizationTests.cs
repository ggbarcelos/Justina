using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.IntegrationTests.Infrastructure;

[Collection(AuthApiTestCollection.Name)]
public sealed class PreContractWorkerAuthorizationTests
{
    internal static readonly Assembly ApiAssembly = typeof(JustinaDbContext).Assembly;

    [Fact]
    public async Task Worker_does_not_send_AI_content_when_precontract_permission_is_revoked_after_enqueue()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractWorkerApiFactory(approveSyntheticCompatibilityPair: true);
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        using var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
        var attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);
        await CreateApprovedSyntheticTemplateAsync(factory, client, csrf, cancellationToken);
        await SaveSyntheticManualMinutesAsync(
            factory,
            client,
            csrf,
            attendanceId,
            meetingId,
            cancellationToken,
            includeSyntheticCompatibilityPair: true);

        using var confirmation = await SendConfirmAsync(
            client,
            attendanceId,
            csrf,
            advanceToProposal: true,
            $"t044-worker-revoked-{Guid.NewGuid():N}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, attendanceId, cancellationToken));

        // The one synthetic pair and approved template exercise the generic worker
        // path only; they do not approve any production service/type combination.
        factory.AccessPolicy.GeneratePreContractPermissionGranted = false;
        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Contains(factory.AccessPolicy.Decisions, decision =>
            decision.Request.Target.AttendanceId == attendanceId
            &&
            decision.Request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
            && decision.Request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow
            && !decision.Allowed);
        Assert.Empty(factory.AiTransport.Calls);
        Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, attendanceId, cancellationToken));
    }

    [Fact]
    public async Task Worker_does_not_generate_a_precontract_without_proposal_advancement()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        using var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
        var attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);
        await SaveSyntheticManualMinutesAsync(factory, client, csrf, attendanceId, meetingId, cancellationToken);

        using var confirmation = await SendConfirmAsync(
            client,
            attendanceId,
            csrf,
            advanceToProposal: false,
            $"t044-worker-no-advance-{Guid.NewGuid():N}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        Assert.Equal(0, await CountGenerationIntentsAsync(factory, attendanceId, cancellationToken));
        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls);
    }

    [Fact]
    public async Task Worker_keeps_an_advancing_confirmation_pending_when_the_synthetic_compatibility_policy_denies_the_pair()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractWorkerApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);

        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        using var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
        var attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);
        await SaveSyntheticManualMinutesAsync(
            factory,
            client,
            csrf,
            attendanceId,
            meetingId,
            cancellationToken,
            includeSyntheticCompatibilityPair: true);
        await CreateApprovedSyntheticTemplateAsync(factory, client, csrf, cancellationToken);

        // The access policy is a test-only grant for exercising the matrix gate;
        // no production AI permission or compatibility rule is approved here.
        using var confirmation = await SendConfirmAsync(
            client,
            attendanceId,
            csrf,
            advanceToProposal: true,
            $"t044-worker-matrix-unapproved-{Guid.NewGuid():N}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, attendanceId, cancellationToken));
        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Contains(factory.CompatibilityPolicy.Calls, call =>
            call.ServiceKey == factory.CompatibilityPolicy.ServiceKey
            && call.TypeKey == factory.CompatibilityPolicy.TypeKey
            && !call.Approved);
        Assert.Empty(factory.AiTransport.Calls);
    }

    private static async Task<HttpResponseMessage> SendConfirmAsync(
        HttpClient client,
        Guid attendanceId,
        string csrf,
        bool advanceToProposal,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/attendances/{attendanceId:D}/minutes/confirm")
        {
            Content = JsonContent.Create(new { version = 1, advanceToProposal })
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<int> CountPendingGenerationIntentsAsync(
        PreContractWorkerApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.CountAsync(
            operation => operation.AttendanceId == attendanceId
                && operation.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
                && operation.State == ExternalOperationState.Pending,
            cancellationToken);
    }

    private static async Task<int> CountGenerationIntentsAsync(
        PreContractWorkerApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.CountAsync(
            operation => operation.AttendanceId == attendanceId
                && operation.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract,
            cancellationToken);
    }

    private static async Task SaveSyntheticManualMinutesAsync(
        PreContractWorkerApiFactory factory,
        HttpClient client,
        string csrf,
        Guid attendanceId,
        Guid meetingId,
        CancellationToken cancellationToken,
        bool includeSyntheticCompatibilityPair = false)
    {
        // These keys and values only connect the synthetic minute and template fixtures;
        // they do not define or approve production service/type fields or compatibility.
        var fields = includeSyntheticCompatibilityPair
            ? new[]
            {
                new { name = "service", value = factory.CompatibilityPolicy.ServiceKey, origin = "manual" },
                new { name = "type", value = factory.CompatibilityPolicy.TypeKey, origin = "manual" },
                new { name = "field-under-test", value = "synthetic-confirmed-value", origin = "manual" }
            }
            : new[]
            {
                new { name = "field-under-test", value = "synthetic-confirmed-value", origin = "manual" }
            };

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Put,
            $"/api/v1/attendances/{attendanceId:D}/minutes",
            csrf,
            new
            {
                meetingId,
                expectedVersion = 0,
                fields
            },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> CreateConfirmedMeetingAsync(
        PreContractWorkerApiFactory factory,
        Guid attendanceId,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var id = Guid.NewGuid();
        var createdAt = DateTimeOffset.UtcNow;
        var start = createdAt.AddDays(1);
        var meeting = new MeetingEntity(
            id, attendanceId, actorUserId, "integration-tenant", "organizer@example.test",
            start, start.AddHours(1), "UTC", createdAt);
        meeting.MarkConfirmationPending(createdAt.AddSeconds(1));
        meeting.ConfirmVerified(
            start, start.AddHours(1), "UTC", $"graph-event-{id:N}", null,
            $"https://teams.microsoft.com/l/meetup-join/{id:N}", createdAt.AddSeconds(2));
        dbContext.Meetings.Add(meeting);
        await dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }

    private static async Task CreateApprovedSyntheticTemplateAsync(
        PreContractWorkerApiFactory factory,
        HttpClient client,
        string csrf,
        CancellationToken cancellationToken)
    {
        using var createResponse = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Post,
            "/api/v1/contract-templates",
            csrf,
            new { name = "T044 synthetic template", description = "Integration fixture only." },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        using var templateJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync(cancellationToken));
        var templateId = templateJson.RootElement.GetProperty("id").GetGuid();
        var templateRevision = templateJson.RootElement.GetProperty("revision").GetInt64();

        using var versionResponse = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/contract-templates/{templateId:D}/versions",
            csrf,
            new
            {
                content = "Synthetic integration-test content; not a legal template.",
                service = factory.CompatibilityPolicy.ServiceKey,
                type = factory.CompatibilityPolicy.TypeKey,
                expectedVersion = templateRevision
            },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, versionResponse.StatusCode);

        using var approvalResponse = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/contract-templates/{templateId:D}/versions/1/approval",
            csrf,
            new { },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, approvalResponse.StatusCode);
    }

    private static async Task ProcessPendingPreContractsAsync(
        PreContractWorkerApiFactory factory,
        CancellationToken cancellationToken)
    {
        var handlerType = ApiAssembly.GetType("Justina.Api.Features.PreContracts.GeneratePreContractHandler")
            ?? throw new InvalidOperationException(
                "T049 must register GeneratePreContractHandler in the API host so the worker can reauthorize queued work.");
        await using var scope = factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetService(handlerType)
            ?? throw new InvalidOperationException("GeneratePreContractHandler must be available to the worker scope.");
        var process = handlerType.GetMethod("ProcessPendingAsync", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException("GeneratePreContractHandler must expose ProcessPendingAsync for worker execution.");
        var result = process.Invoke(handler, [cancellationToken]);
        if (result is not Task task)
        {
            throw new InvalidOperationException("ProcessPendingAsync must return Task.");
        }

        await task;
    }
}

internal sealed class PreContractWorkerApiFactory(bool approveSyntheticCompatibilityPair = false) : JustinaWebApplicationFactory
{
    private readonly PreContractWorkerAccessPolicy accessPolicy = new();
    private readonly RecordingPreContractAiTransport aiTransport = new();
    private readonly SyntheticPreContractCompatibilityPolicy compatibilityPolicy = new(approveSyntheticCompatibilityPair);

    public PreContractWorkerAccessPolicy AccessPolicy => accessPolicy;
    public RecordingPreContractAiTransport AiTransport => aiTransport;
    public SyntheticPreContractCompatibilityPolicy CompatibilityPolicy => compatibilityPolicy;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton(accessPolicy);
            services.AddSingleton<IResourceAccessPolicy>(accessPolicy);

            var transportType = PreContractWorkerAuthorizationTests.ApiAssembly
                .GetType("Justina.Api.Infrastructure.Ai.IPreContractAiTransport")
                ?? throw new InvalidOperationException(
                    "T049 must define IPreContractAiTransport so this test can prove that revoked work sends no AI request.");
            if (!transportType.IsInterface)
            {
                throw new InvalidOperationException("IPreContractAiTransport must be an interface for a recording test double.");
            }

            var transportProxy = RecordingPreContractDispatchProxy.Create(transportType, aiTransport);
            services.RemoveAll(transportType);
            services.Add(ServiceDescriptor.Singleton(transportType, transportProxy));

            var compatibilityPolicyType = PreContractWorkerAuthorizationTests.ApiAssembly
                .GetType("Justina.Api.Features.PreContracts.IPreContractCompatibilityPolicy")
                ?? throw new InvalidOperationException(
                    "T049 must define IPreContractCompatibilityPolicy in the PreContracts slice so tests can exercise approved and denied synthetic pairs.");
            if (!compatibilityPolicyType.IsInterface)
            {
                throw new InvalidOperationException(
                    "IPreContractCompatibilityPolicy must be an interface for a synthetic integration-test policy.");
            }

            var policyProxy = SyntheticPreContractCompatibilityDispatchProxy.Create(
                compatibilityPolicyType,
                compatibilityPolicy);
            services.RemoveAll(compatibilityPolicyType);
            services.Add(ServiceDescriptor.Singleton(compatibilityPolicyType, policyProxy));
        });
    }
}

internal sealed class PreContractWorkerAccessPolicy : IResourceAccessPolicy
{
    private readonly ConcurrentQueue<PreContractAccessDecision> decisions = new();

    public bool GeneratePreContractPermissionGranted { get; set; } = true;
    public IReadOnlyCollection<PreContractAccessDecision> Decisions => decisions.ToArray();

    public ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var isPreContractGeneration = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow;
        var allowed = !isPreContractGeneration || GeneratePreContractPermissionGranted;
        decisions.Enqueue(new PreContractAccessDecision(request, allowed));
        return ValueTask.FromResult(allowed ? ResourceAccessDecision.Allowed : ResourceAccessDecision.Forbidden);
    }
}

internal sealed record PreContractAccessDecision(ResourceAccessRequest Request, bool Allowed);

internal sealed record PreContractCompatibilityDecision(string? ServiceKey, string? TypeKey, bool Approved);

internal sealed class SyntheticPreContractCompatibilityPolicy
{
    public string ServiceKey { get; } = $"t044-{Guid.NewGuid():N}-service";
    public string TypeKey { get; } = $"t044-{Guid.NewGuid():N}-type";

    private readonly bool approveSyntheticPair;
    private readonly ConcurrentQueue<PreContractCompatibilityDecision> calls = new();

    public SyntheticPreContractCompatibilityPolicy(bool approveSyntheticPair) =>
        this.approveSyntheticPair = approveSyntheticPair;

    public IReadOnlyCollection<PreContractCompatibilityDecision> Calls => calls.ToArray();

    public object Record(MethodInfo? method, object?[]? arguments)
    {
        var parameters = method?.GetParameters();
        if (method is null
            || method.Name != "IsApprovedAsync"
            || method.ReturnType != typeof(ValueTask<bool>)
            || parameters is null
            || parameters.Length != 3
            || parameters[0].ParameterType != typeof(string)
            || parameters[1].ParameterType != typeof(string)
            || parameters[2].ParameterType != typeof(CancellationToken))
        {
            throw new InvalidOperationException(
                "IPreContractCompatibilityPolicy must expose IsApprovedAsync(string serviceKey, string typeKey, CancellationToken) -> ValueTask<bool>.");
        }

        var serviceKey = arguments?[0] as string;
        var typeKey = arguments?[1] as string;
        if (arguments?[2] is CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        var approved = approveSyntheticPair && serviceKey == ServiceKey && typeKey == TypeKey;
        calls.Enqueue(new PreContractCompatibilityDecision(serviceKey, typeKey, approved));
        return ValueTask.FromResult(approved);
    }
}

internal class SyntheticPreContractCompatibilityDispatchProxy : DispatchProxy
{
    private SyntheticPreContractCompatibilityPolicy? policy;

    internal static object Create(Type interfaceType, SyntheticPreContractCompatibilityPolicy policy)
    {
        var proxy = (SyntheticPreContractCompatibilityDispatchProxy)DispatchProxy.Create(
            interfaceType,
            typeof(SyntheticPreContractCompatibilityDispatchProxy));
        proxy.policy = policy;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        policy?.Record(targetMethod, args)
        ?? throw new InvalidOperationException("The synthetic compatibility policy proxy was not initialized.");
}

internal sealed record RecordedPreContractAiCall(MethodInfo? Method, object?[] Arguments);

internal sealed class RecordingPreContractAiTransport
{
    private readonly ConcurrentQueue<RecordedPreContractAiCall> calls = new();

    public IReadOnlyCollection<RecordedPreContractAiCall> Calls => calls.ToArray();

    public object? Record(MethodInfo? method, object?[]? arguments)
    {
        calls.Enqueue(new RecordedPreContractAiCall(method, arguments ?? []));
        return RecordingPreContractDispatchProxy.DefaultReturn(method?.ReturnType);
    }
}

internal class RecordingPreContractDispatchProxy : DispatchProxy
{
    private RecordingPreContractAiTransport? recorder;

    internal static object Create(Type interfaceType, RecordingPreContractAiTransport recorder)
    {
        var proxy = (RecordingPreContractDispatchProxy)DispatchProxy.Create(interfaceType, typeof(RecordingPreContractDispatchProxy));
        proxy.recorder = recorder;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        recorder?.Record(targetMethod, args)
        ?? throw new InvalidOperationException("The recording pre-contract AI transport proxy was not initialized.");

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
