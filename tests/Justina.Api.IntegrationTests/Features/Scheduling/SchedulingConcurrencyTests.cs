using System.Collections;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace Justina.Api.IntegrationTests.Features.Scheduling;

[Collection(AuthApiTestCollection.Name)]
public sealed class SchedulingConcurrencyTests
{
    private static DateTimeOffset CreateUniqueStart() =>
        new DateTimeOffset(2040, 5, 12, 14, 0, 0, TimeSpan.Zero).AddMinutes(Random.Shared.Next(0, 250_000));

    [Fact]
    public async Task Overlapping_commands_from_two_api_instances_admit_one_reservation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var firstFactory = new SchedulingT110ApiFactory();
        using var secondFactory = new SchedulingT110ApiFactory();
        await using var scenario = await SchedulingT110Scenario.CreateAsync(
            firstFactory,
            secondFactory,
            attendanceCount: 2,
            cancellationToken);

        Assert.NotEqual(scenario.PartnerIds[0], scenario.PartnerIds[1]);
        var attendanceIds = scenario.AttendanceIds;
        var firstVersion = await SchedulingT110TestSupport.ReadAttendanceRevisionAsync(
            firstFactory,
            attendanceIds[0],
            cancellationToken);
        var secondVersion = await SchedulingT110TestSupport.ReadAttendanceRevisionAsync(
            firstFactory,
            attendanceIds[1],
            cancellationToken);
        var operationCountBefore = await SchedulingT110TestSupport.CountSchedulingOperationsAsync(
            firstFactory,
            attendanceIds,
            cancellationToken);
        var reservationCountBefore = await SchedulingT110TestSupport.CountSchedulingReservationsAsync(
            firstFactory,
            cancellationToken);
        var start = CreateUniqueStart();

        var responses = await SchedulingT110TestSupport.SendSimultaneouslyAsync(
            () => SchedulingT110TestSupport.SendMeetingAsync(
                scenario.FirstClient,
                scenario.FirstCsrf,
                attendanceIds[0],
                Guid.NewGuid().ToString("N"),
                firstVersion,
                start,
                start.AddHours(1),
                cancellationToken),
            () => SchedulingT110TestSupport.SendMeetingAsync(
                scenario.SecondClient,
                scenario.SecondCsrf,
                attendanceIds[1],
                Guid.NewGuid().ToString("N"),
                secondVersion,
                start.AddMinutes(30),
                start.AddMinutes(90),
                cancellationToken),
            cancellationToken);

        try
        {
            Assert.Equal(
                new[] { HttpStatusCode.Accepted, HttpStatusCode.Conflict },
                responses.Select(response => response.StatusCode).OrderBy(status => (int)status));

            var accepted = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Accepted);
            var operation = await SchedulingT110TestSupport.ReadOperationAsync(accepted, cancellationToken);
            Assert.Equal("pending", operation.State);
            Assert.NotEqual(Guid.Empty, operation.OperationId);

            var operationCountAfter = await SchedulingT110TestSupport.CountSchedulingOperationsAsync(
                firstFactory,
                attendanceIds,
                cancellationToken);
            var reservationCountAfter = await SchedulingT110TestSupport.CountSchedulingReservationsAsync(
                firstFactory,
                cancellationToken);
            Assert.Equal(1, operationCountAfter - operationCountBefore);
            Assert.Equal(1, reservationCountAfter - reservationCountBefore);
            Assert.InRange(firstFactory.GraphPostCount + secondFactory.GraphPostCount, 0, 1);

            // API admission persists the outbox intent. The standalone worker is not
            // hosted in this API fixture, so this catches any accidental Graph POST
            // made by admission but cannot simulate a worker crash after transmission.
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Same_key_race_across_two_api_instances_returns_one_durable_operation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var firstFactory = new SchedulingT110ApiFactory();
        using var secondFactory = new SchedulingT110ApiFactory();
        await using var scenario = await SchedulingT110Scenario.CreateAsync(
            firstFactory,
            secondFactory,
            attendanceCount: 1,
            cancellationToken);

        var attendanceId = scenario.AttendanceIds[0];
        var expectedVersion = await SchedulingT110TestSupport.ReadAttendanceRevisionAsync(
            firstFactory,
            attendanceId,
            cancellationToken);
        var operationCountBefore = await SchedulingT110TestSupport.CountSchedulingOperationsAsync(
            firstFactory,
            [attendanceId],
            cancellationToken);
        var reservationCountBefore = await SchedulingT110TestSupport.CountSchedulingReservationsAsync(
            firstFactory,
            cancellationToken);
        var key = Guid.NewGuid().ToString("N");
        var start = CreateUniqueStart();

        var responses = await SchedulingT110TestSupport.SendSimultaneouslyAsync(
            () => SchedulingT110TestSupport.SendMeetingAsync(
                scenario.FirstClient,
                scenario.FirstCsrf,
                attendanceId,
                key,
                expectedVersion,
                start,
                start.AddHours(1),
                cancellationToken),
            () => SchedulingT110TestSupport.SendMeetingAsync(
                scenario.SecondClient,
                scenario.SecondCsrf,
                attendanceId,
                key,
                expectedVersion,
                start,
                start.AddHours(1),
                cancellationToken),
            cancellationToken);

        try
        {
            Assert.All(responses, response => Assert.Contains(
                response.StatusCode,
                new[] { HttpStatusCode.Accepted, HttpStatusCode.OK }));
            var operations = await Task.WhenAll(responses.Select(response =>
                SchedulingT110TestSupport.ReadOperationAsync(response, cancellationToken)));
            Assert.Equal(operations[0].OperationId, operations[1].OperationId);
            Assert.Equal(1, (await SchedulingT110TestSupport.CountSchedulingOperationsAsync(
                firstFactory,
                [attendanceId],
                cancellationToken)) - operationCountBefore);
            Assert.Equal(1, (await SchedulingT110TestSupport.CountSchedulingReservationsAsync(
                firstFactory,
                cancellationToken)) - reservationCountBefore);
            Assert.InRange(firstFactory.GraphPostCount + secondFactory.GraphPostCount, 0, 1);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Adjacent_intervals_from_distinct_partners_can_both_be_admitted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var firstFactory = new SchedulingT110ApiFactory();
        using var secondFactory = new SchedulingT110ApiFactory();
        await using var scenario = await SchedulingT110Scenario.CreateAsync(
            firstFactory,
            secondFactory,
            attendanceCount: 2,
            cancellationToken);

        Assert.NotEqual(scenario.PartnerIds[0], scenario.PartnerIds[1]);
        var operationCountBefore = await SchedulingT110TestSupport.CountSchedulingOperationsAsync(
            firstFactory,
            scenario.AttendanceIds,
            cancellationToken);
        var reservationCountBefore = await SchedulingT110TestSupport.CountSchedulingReservationsAsync(
            firstFactory,
            cancellationToken);
        var firstVersion = await SchedulingT110TestSupport.ReadAttendanceRevisionAsync(
            firstFactory,
            scenario.AttendanceIds[0],
            cancellationToken);
        var secondVersion = await SchedulingT110TestSupport.ReadAttendanceRevisionAsync(
            firstFactory,
            scenario.AttendanceIds[1],
            cancellationToken);
        var start = CreateUniqueStart();

        using var first = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.FirstClient,
            scenario.FirstCsrf,
            scenario.AttendanceIds[0],
            Guid.NewGuid().ToString("N"),
            firstVersion,
            start,
            start.AddHours(1),
            cancellationToken);
        using var adjacent = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.SecondClient,
            scenario.SecondCsrf,
            scenario.AttendanceIds[1],
            Guid.NewGuid().ToString("N"),
            secondVersion,
            start.AddHours(1),
            start.AddHours(2),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, adjacent.StatusCode);
        Assert.Equal(2, (await SchedulingT110TestSupport.CountSchedulingOperationsAsync(
            firstFactory,
            scenario.AttendanceIds,
            cancellationToken)) - operationCountBefore);
        Assert.Equal(2, (await SchedulingT110TestSupport.CountSchedulingReservationsAsync(
            firstFactory,
            cancellationToken)) - reservationCountBefore);
    }
}

internal sealed class SchedulingT110Scenario : IAsyncDisposable
{
    private SchedulingT110Scenario(
        SchedulingT110ApiFactory firstFactory,
        SchedulingT110ApiFactory secondFactory,
        AppIdentityUser user,
        IReadOnlyList<Guid> partnerIds,
        IReadOnlyList<Guid> attendanceIds,
        HttpClient firstClient,
        HttpClient secondClient,
        string firstCsrf,
        string secondCsrf,
        CancellationToken cancellationToken)
    {
        FirstFactory = firstFactory;
        SecondFactory = secondFactory;
        User = user;
        PartnerIds = partnerIds;
        AttendanceIds = attendanceIds;
        FirstClient = firstClient;
        SecondClient = secondClient;
        FirstCsrf = firstCsrf;
        SecondCsrf = secondCsrf;
        CancellationToken = cancellationToken;
    }

    public SchedulingT110ApiFactory FirstFactory { get; }
    public SchedulingT110ApiFactory SecondFactory { get; }
    public AppIdentityUser User { get; }
    public IReadOnlyList<Guid> PartnerIds { get; }
    public IReadOnlyList<Guid> AttendanceIds { get; }
    public HttpClient FirstClient { get; }
    public HttpClient SecondClient { get; }
    public string FirstCsrf { get; }
    public string SecondCsrf { get; }
    private CancellationToken CancellationToken { get; }

    public void StopFirstHost()
    {
        FirstClient.Dispose();
        FirstFactory.Dispose();
    }

    public static async Task<SchedulingT110Scenario> CreateAsync(
        SchedulingT110ApiFactory firstFactory,
        SchedulingT110ApiFactory secondFactory,
        int attendanceCount,
        CancellationToken cancellationToken)
    {
        Assert.InRange(attendanceCount, 1, 2);
        await LeadFlowTestSupport.RequireDatabaseAsync(firstFactory, cancellationToken);

        var firstClient = firstFactory.CreateInternalClient();
        var secondClient = secondFactory.CreateInternalClient();
        var user = await firstFactory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerIds = new List<Guid>(attendanceCount);
        var attendanceIds = new List<Guid>(attendanceCount);

        try
        {
            var firstCsrf = await AccessEndpointTestSupport.LoginInternalAsync(firstClient, user, cancellationToken);
            var secondCsrf = await AccessEndpointTestSupport.LoginInternalAsync(secondClient, user, cancellationToken);
            for (var index = 0; index < attendanceCount; index++)
            {
                var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(firstFactory, cancellationToken);
                partnerIds.Add(partnerId);
                attendanceIds.Add(await LeadFlowTestSupport.RegisterLeadAsync(
                    firstClient,
                    firstCsrf,
                    partnerId,
                    cancellationToken));
            }

            return new SchedulingT110Scenario(
                firstFactory,
                secondFactory,
                user,
                partnerIds,
                attendanceIds,
                firstClient,
                secondClient,
                firstCsrf,
                secondCsrf,
                cancellationToken);
        }
        catch
        {
            firstClient.Dispose();
            secondClient.Dispose();
            foreach (var attendanceId in attendanceIds)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(firstFactory, attendanceId, cancellationToken);
            }

            foreach (var partnerId in partnerIds)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(firstFactory, partnerId, cancellationToken);
            }

            await firstFactory.DeleteUserAsync(user.Id, cancellationToken);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        FirstClient.Dispose();
        SecondClient.Dispose();
        foreach (var attendanceId in AttendanceIds)
        {
            await LeadFlowTestSupport.DeleteLeadRecordsAsync(SecondFactory, attendanceId, CancellationToken);
        }

        foreach (var partnerId in PartnerIds)
        {
            await LeadFlowTestSupport.DeletePartnerAsync(SecondFactory, partnerId, CancellationToken);
        }

        await SecondFactory.DeleteUserAsync(User.Id, CancellationToken);
    }
}

internal static class SchedulingT110TestSupport
{
    public static async Task<HttpResponseMessage[]> SendSimultaneouslyAsync(
        Func<Task<HttpResponseMessage>> first,
        Func<Task<HttpResponseMessage>> second,
        CancellationToken cancellationToken)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;

        async Task<HttpResponseMessage> ReleaseAsync(Func<Task<HttpResponseMessage>> send)
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                ready.TrySetResult();
            }

            await ready.Task.WaitAsync(cancellationToken);
            return await send();
        }

        var responses = await Task.WhenAll(
            ReleaseAsync(first),
            ReleaseAsync(second));
        return responses;
    }

    public static async Task<HttpResponseMessage> SendMeetingAsync(
        HttpClient client,
        string csrf,
        Guid attendanceId,
        string idempotencyKey,
        long expectedVersion,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/attendances/{attendanceId:D}/meeting")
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

    public static async Task<OperationDocument> ReadOperationAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement.Clone();
        Assert.True(root.TryGetProperty("state", out var stateElement));
        var operationId = root.TryGetProperty("operationId", out var idElement)
            ? idElement.GetGuid()
            : ReadOperationIdFromLocation(response);
        return new OperationDocument(operationId, stateElement.GetString()!, root);
    }

    public static async Task<long> ReadAttendanceRevisionAsync(
        JustinaWebApplicationFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        var attendance = await LeadFlowTestSupport.ReadAttendanceAsync(factory, attendanceId, cancellationToken);
        var revision = attendance.GetType().GetProperty("Revision")?.GetValue(attendance);
        Assert.IsType<long>(revision);
        return (long)revision!;
    }

    public static async Task<int> CountSchedulingOperationsAsync(
        JustinaWebApplicationFactory factory,
        IReadOnlyCollection<Guid> attendanceIds,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var entityType = RequireSchedulingEntity(dbContext, "SchedulingOperationEntity");
        var set = CreateSet(dbContext, entityType);
        var attendanceProperty = entityType.ClrType.GetProperty("AttendanceId");
        Assert.NotNull(attendanceProperty);
        cancellationToken.ThrowIfCancellationRequested();
        return set.Cast<object>().Count(item =>
            attendanceProperty!.GetValue(item) is Guid value && attendanceIds.Contains(value));
    }

    public static async Task<int> CountSchedulingReservationsAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var entityType = RequireSchedulingEntity(dbContext, "MeetingReservationEntity");
        var set = CreateSet(dbContext, entityType);
        cancellationToken.ThrowIfCancellationRequested();
        return set.Cast<object>().Count();
    }

    private static IEntityType RequireSchedulingEntity(JustinaDbContext dbContext, string typeName)
    {
        var entityType = dbContext.Model.GetEntityTypes().SingleOrDefault(item => item.ClrType.Name == typeName);
        Assert.True(entityType is not null,
            $"T110 requires persisted {typeName}; its absence means the scheduling persistence dependency is not implemented.");
        return entityType!;
    }

    private static IEnumerable CreateSet(DbContext dbContext, IEntityType entityType)
    {
        var setMethod = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(method => method.Name == "Set"
                && method.IsGenericMethodDefinition
                && method.GetParameters().Length == 0)
            .MakeGenericMethod(entityType.ClrType);
        return (IEnumerable)setMethod.Invoke(dbContext, null)!;
    }

    private static Guid ReadOperationIdFromLocation(HttpResponseMessage response)
    {
        Assert.NotNull(response.Headers.Location);
        var locationPath = response.Headers.Location!.IsAbsoluteUri
            ? response.Headers.Location.AbsolutePath
            : response.Headers.Location.OriginalString.Split('?', '#')[0];
        var lastSegment = locationPath.Split('/', StringSplitOptions.RemoveEmptyEntries)[^1];
        Assert.True(Guid.TryParse(lastSegment, out var operationId), "Operation Location must end with its opaque ID.");
        return operationId;
    }

    internal sealed record OperationDocument(Guid OperationId, string State, JsonElement Root);
}

internal sealed class SchedulingT110ApiFactory : JustinaWebApplicationFactory
{
    private readonly ConcurrentQueue<Uri?> graphPosts = new();

    public int GraphPostCount => graphPosts.Count;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton<SchedulingT110ResourceAccessPolicy>();
            services.AddSingleton<IResourceAccessPolicy>(provider =>
                provider.GetRequiredService<SchedulingT110ResourceAccessPolicy>());
            services.AddSingleton<IHttpMessageHandlerBuilderFilter>(
                new SchedulingT110GraphPostCaptureFilter(graphPosts));
        });
    }
}

internal sealed class SchedulingT110ResourceAccessPolicy : IResourceAccessPolicy
{
    public ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(ResourceAccessDecision.Allowed);
}

internal sealed class SchedulingT110GraphPostCaptureFilter(ConcurrentQueue<Uri?> graphPosts)
    : IHttpMessageHandlerBuilderFilter
{
    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
    {
        next(builder);
        builder.AdditionalHandlers.Insert(0, new SchedulingT110GraphPostCaptureHandler(graphPosts));
    };
}

internal sealed class SchedulingT110GraphPostCaptureHandler(ConcurrentQueue<Uri?> graphPosts) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (string.Equals(request.RequestUri?.Host, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase))
        {
            if (request.Method == HttpMethod.Post)
            {
                graphPosts.Enqueue(request.RequestUri);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }

        return base.SendAsync(request, cancellationToken);
    }
}
