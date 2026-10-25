using System.Collections;
using System.Net;
using System.Reflection;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Scheduling;

// These black-box cases verify durable API replay across hosts. Worker crash,
// lease fencing, Graph reconciliation, and reschedule recovery need a worker
// test harness with controllable Graph and lease seams that this project lacks.
[Collection(AuthApiTestCollection.Name)]
public sealed class SchedulingRecoveryTests
{
    private static DateTimeOffset CreateUniqueStart() =>
        new DateTimeOffset(2040, 5, 12, 14, 0, 0, TimeSpan.Zero).AddMinutes(Random.Shared.Next(0, 250_000));

    [Fact]
    public async Task Pending_operation_replays_from_another_api_instance_after_the_first_host_stops()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var secondFactory = new SchedulingT110ApiFactory();
        using var firstFactory = new SchedulingT110ApiFactory();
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

        using var firstResponse = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.FirstClient,
            scenario.FirstCsrf,
            attendanceId,
            key,
            expectedVersion,
            start,
            start.AddHours(1),
            cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);
        var accepted = await SchedulingT110TestSupport.ReadOperationAsync(firstResponse, cancellationToken);
        Assert.Equal("pending", accepted.State);

        scenario.StopFirstHost();

        using var replay = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.SecondClient,
            scenario.SecondCsrf,
            attendanceId,
            key,
            expectedVersion,
            start,
            start.AddHours(1),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var replayed = await SchedulingT110TestSupport.ReadOperationAsync(replay, cancellationToken);
        Assert.Equal(accepted.OperationId, replayed.OperationId);
        Assert.Equal("pending", replayed.State);
        Assert.Equal(1, (await SchedulingT110TestSupport.CountSchedulingOperationsAsync(
            secondFactory,
            [attendanceId],
            cancellationToken)) - operationCountBefore);
        Assert.Equal(1, (await SchedulingT110TestSupport.CountSchedulingReservationsAsync(
            secondFactory,
            cancellationToken)) - reservationCountBefore);
    }

    [Theory]
    [InlineData("conflict")]
    [InlineData("failed")]
    public async Task Terminal_replay_from_another_api_instance_returns_200_without_confirmation(string terminalState)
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
        var key = Guid.NewGuid().ToString("N");
        var start = CreateUniqueStart();
        using var firstResponse = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.FirstClient,
            scenario.FirstCsrf,
            attendanceId,
            key,
            expectedVersion,
            start,
            start.AddHours(1),
            cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);
        var accepted = await SchedulingT110TestSupport.ReadOperationAsync(firstResponse, cancellationToken);

        await SetOperationStateAsync(firstFactory, accepted.OperationId, terminalState, cancellationToken);
        await AdvanceAttendanceRevisionAsync(firstFactory, attendanceId, scenario.User.AdminUserId, cancellationToken);

        using var replay = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.SecondClient,
            scenario.SecondCsrf,
            attendanceId,
            key,
            expectedVersion,
            start,
            start.AddHours(1),
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = await SchedulingT110TestSupport.ReadOperationAsync(replay, cancellationToken);
        Assert.Equal(accepted.OperationId, replayed.OperationId);
        Assert.Equal(terminalState, replayed.State);
        Assert.False(
            replayed.Root.TryGetProperty("confirmedMeeting", out var confirmedMeeting)
            && confirmedMeeting.ValueKind is not System.Text.Json.JsonValueKind.Null
                and not System.Text.Json.JsonValueKind.Undefined,
            "A replay of conflict or failed must not claim a confirmed meeting.");
    }

    [Fact]
    public async Task Reusing_a_key_with_a_changed_interval_on_the_second_api_instance_returns_conflict()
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
        var key = Guid.NewGuid().ToString("N");
        var start = CreateUniqueStart();
        using var firstResponse = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.FirstClient,
            scenario.FirstCsrf,
            attendanceId,
            key,
            expectedVersion,
            start,
            start.AddHours(1),
            cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);

        using var changedPayload = await SchedulingT110TestSupport.SendMeetingAsync(
            scenario.SecondClient,
            scenario.SecondCsrf,
            attendanceId,
            key,
            expectedVersion,
            start.AddDays(1),
            start.AddDays(1).AddHours(1),
            cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, changedPayload.StatusCode);
    }

    private static async Task AdvanceAttendanceRevisionAsync(
        SchedulingT110ApiFactory factory,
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
        SchedulingT110ApiFactory factory,
        Guid operationId,
        string state,
        CancellationToken cancellationToken)
    {
        var entityType = typeof(JustinaDbContext).Assembly
            .GetType("Justina.Api.Features.Scheduling.SchedulingOperationEntity");
        Assert.NotNull(entityType);

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        Assert.Contains(dbContext.Model.GetEntityTypes(), item => item.ClrType == entityType);
        var setMethod = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(method => method.Name == "Set"
                && method.IsGenericMethodDefinition
                && method.GetParameters().Length == 0)
            .MakeGenericMethod(entityType!);
        var set = (IEnumerable)setMethod.Invoke(dbContext, null)!;
        var operation = set.Cast<object>().SingleOrDefault(item => ReadGuid(item, "Id") == operationId);
        Assert.NotNull(operation);
        var stateProperty = operation!.GetType().GetProperty("State");
        Assert.NotNull(stateProperty);
        var stateValue = stateProperty!.PropertyType.IsEnum
            ? Enum.Parse(stateProperty.PropertyType, state, ignoreCase: true)
            : state;
        stateProperty.SetValue(operation, stateValue);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static Guid ReadGuid(object instance, string propertyName)
    {
        var value = instance.GetType().GetProperty(propertyName)?.GetValue(instance);
        Assert.IsType<Guid>(value);
        return (Guid)value!;
    }
}
