using System.Reflection;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Justina.UnitTests.Scheduling;

/// <summary>
/// Tests-first scheduling contract for T035. Reflection keeps this project
/// compilable until the T037/T106 scheduling domain and persistence types land.
/// A missing reflected API is the expected implementation gap; an assembly or
/// EF model loading error remains an ordinary test failure.
/// </summary>
public sealed class SchedulingRulesTests
{
    private static readonly Assembly ApiAssembly = typeof(JustinaDbContext).Assembly;

    [Fact]
    public void Utc_half_open_intervals_allow_adjacency_and_reject_overlap()
    {
        var start = Utc(2040, 5, 12, 14, 0);
        var end = Utc(2040, 5, 12, 15, 0);
        var adjacentEnd = Utc(2040, 5, 12, 16, 0);
        var overlappingStart = Utc(2040, 5, 12, 14, 30);

        Assert.True(IsValidInterval(start, end));
        Assert.False(Overlaps(start, end, end, adjacentEnd));
        Assert.True(Overlaps(start, end, overlappingStart, adjacentEnd));
    }

    [Fact]
    public void Utc_interval_requires_start_strictly_before_end()
    {
        var start = Utc(2040, 5, 12, 14, 0);

        Assert.False(IsValidInterval(start, start));
        Assert.False(IsValidInterval(Utc(2040, 5, 12, 15, 0), start));
    }

    [Fact]
    public void Expected_revision_must_match_the_current_positive_revision()
    {
        Assert.True(MatchesExpectedRevision(expected: 7, current: 7));
        Assert.False(MatchesExpectedRevision(expected: 6, current: 7));
        Assert.False(MatchesExpectedRevision(expected: 0, current: 7));
        Assert.False(MatchesExpectedRevision(expected: 7, current: 0));
    }

    [Fact]
    public void Meeting_revision_is_persisted_as_an_optimistic_concurrency_token()
    {
        var meeting = RequireEntity("MeetingEntity");
        var revision = meeting.FindProperty("Revision") ?? meeting.FindProperty("Version");

        Assert.True(
            revision is not null,
            "T035/T037 test-first expectation: MeetingEntity must persist a revision for expectedVersion checks.");
        Assert.True(
            revision!.IsConcurrencyToken,
            "A stale scheduling command must lose optimistic concurrency instead of silently overwriting a newer revision.");
    }

    [Fact]
    public void Operation_state_rules_preserve_pending_processing_and_terminal_semantics()
    {
        Assert.True(CanTransition("pending", "processing"));
        Assert.True(CanTransition("processing", "succeeded"));
        Assert.True(CanTransition("processing", "conflict"));
        Assert.True(CanTransition("processing", "failed"));
        Assert.True(CanTransition("processing", "reconciling"));
        Assert.True(CanTransition("reconciling", "succeeded"));
        Assert.True(CanTransition("reconciling", "conflict"));
        Assert.True(CanTransition("reconciling", "failed"));

        Assert.False(CanTransition("pending", "succeeded"));
        Assert.False(CanTransition("succeeded", "processing"));
        Assert.False(CanTransition("conflict", "processing"));
        Assert.False(CanTransition("failed", "processing"));
    }

    [Fact]
    public void Idempotency_replay_requires_the_same_payload_hash_and_a_unique_scoped_key()
    {
        Assert.True(MatchesPayloadHash("sha256:payload-a", "sha256:payload-a"));
        Assert.False(MatchesPayloadHash("sha256:payload-a", "sha256:payload-b"));

        var operation = RequireEntity("SchedulingOperationEntity");
        Assert.True(
            operation.FindProperty("IdempotencyKey") is not null,
            "T035/T106 test-first expectation: SchedulingOperationEntity must persist its idempotency key.");
        Assert.True(
            operation.FindProperty("PayloadHash") is not null,
            "The key must be bound to a canonical request payload hash.");

        Assert.Contains(operation.GetIndexes(), index =>
            index.IsUnique
            && index.Properties.Select(property => property.Name).ToHashSet().SetEquals(
                ["AttendanceId", "Action", "IdempotencyKey"]));
    }

    private static bool IsValidInterval(DateTimeOffset start, DateTimeOffset end) =>
        InvokeBooleanRule(
            "IsValidInterval",
            [typeof(DateTimeOffset), typeof(DateTimeOffset)],
            start,
            end);

    private static bool Overlaps(
        DateTimeOffset firstStart,
        DateTimeOffset firstEnd,
        DateTimeOffset secondStart,
        DateTimeOffset secondEnd) =>
        InvokeBooleanRule(
            "Overlaps",
            [typeof(DateTimeOffset), typeof(DateTimeOffset), typeof(DateTimeOffset), typeof(DateTimeOffset)],
            firstStart,
            firstEnd,
            secondStart,
            secondEnd);

    private static bool MatchesExpectedRevision(long expected, long current) =>
        InvokeBooleanRule(
            "MatchesExpectedRevision",
            [typeof(long), typeof(long)],
            expected,
            current);

    private static bool CanTransition(string current, string next) =>
        InvokeBooleanRule(
            "CanTransition",
            [typeof(string), typeof(string)],
            current,
            next);

    private static bool MatchesPayloadHash(string storedHash, string requestedHash) =>
        InvokeBooleanRule(
            "MatchesPayloadHash",
            [typeof(string), typeof(string)],
            storedHash,
            requestedHash);

    private static bool InvokeBooleanRule(string methodName, Type[] parameterTypes, params object?[] arguments)
    {
        var rulesType = ApiAssembly.GetType("Justina.Api.Features.Scheduling.SchedulingRules");
        Assert.True(
            rulesType is not null,
            "Expected T035 public SchedulingRules; its absence is the known tests-first baseline until scheduling rules are implemented.");

        var method = rulesType!.GetMethod(
            methodName,
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: parameterTypes,
            modifiers: null);
        Assert.True(
            method is not null,
            $"Expected SchedulingRules.{methodName}({string.Join(", ", parameterTypes.Select(type => type.Name))}) as the tested scheduling rule contract.");

        try
        {
            var result = method!.Invoke(null, arguments);
            Assert.IsType<bool>(result);
            return (bool)result!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static IEntityType RequireEntity(string simpleName)
    {
        using var context = CreateContext();
        var entity = context.Model.GetEntityTypes().SingleOrDefault(type => type.ClrType.Name == simpleName);
        Assert.True(
            entity is not null,
            $"Expected T037/T106 persistence type {simpleName}; its absence is the known tests-first baseline.");
        return entity!;
    }

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static JustinaDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql("Host=localhost;Database=justina_model_only;Username=justina;Password=unused")
            .Options;
        return new JustinaDbContext(options);
    }
}
