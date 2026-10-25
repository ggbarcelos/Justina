using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Justina.UnitTests.Persistence;

public sealed class PersistenceFoundationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_event_requires_opaque_references_and_technical_codes()
    {
        Assert.Throws<ArgumentException>(() => new AttendanceEvent(
            Guid.Empty, Guid.NewGuid(), "minutes.confirmed", "minute", Guid.NewGuid(), 1, Now));
        Assert.Throws<ArgumentException>(() => new AttendanceEvent(
            Guid.NewGuid(), Guid.NewGuid(), "conteúdo jurídico livre", "minute", Guid.NewGuid(), 1, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AttendanceEvent(
            Guid.NewGuid(), Guid.NewGuid(), "minutes.confirmed", "minute", Guid.NewGuid(), 0, Now));
    }

    [Fact]
    public async Task Tracked_history_cannot_be_updated_or_deleted()
    {
        var options = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .Options;
        await using var db = new JustinaDbContext(options);
        var history = new AttendanceEvent(
            Guid.NewGuid(), Guid.NewGuid(), "minutes.confirmed", "minute", Guid.NewGuid(), 1, Now);
        db.AttendanceEvents.Attach(history);
        db.Entry(history).Property(item => item.Action).CurrentValue = "minutes.changed";

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));

        db.Entry(history).State = EntityState.Unchanged;
        db.AttendanceEvents.Remove(history);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void An_intention_keeps_authorization_references_and_hashes_the_replay_key()
    {
        var actor = Guid.NewGuid();
        var resource = Guid.NewGuid();
        var operation = NewOperation(actor, resource, "opaque-replay-key");
        var sameRequest = NewOperation(actor, resource, "opaque-replay-key");

        Assert.Equal(actor, operation.RequestedByUserId);
        Assert.Equal("minutes.generate-pre-contract", operation.Action);
        Assert.Equal("minute", operation.ResourceType);
        Assert.Equal(resource, operation.ResourceId);
        Assert.Equal(1, operation.ResourceVersion);
        Assert.Equal(64, operation.IdempotencyKeyHash.Length);
        Assert.NotEqual("opaque-replay-key", operation.IdempotencyKeyHash);
        Assert.Equal(operation.IdempotencyKeyHash, sameRequest.IdempotencyKeyHash);
        Assert.True(operation.MatchesRequestFingerprint(new string('a', 64)));
        Assert.False(operation.MatchesRequestFingerprint(new string('b', 64)));
    }

    [Fact]
    public void Expired_work_can_be_reclaimed_and_the_previous_owner_cannot_complete_it()
    {
        var operation = NewOperation();
        var oldLease = operation.BeginAttempt(Guid.NewGuid(), Now, TimeSpan.FromMinutes(1));
        Assert.Equal(2, operation.Version);
        Assert.Equal(1, operation.AttemptCount);

        Assert.Throws<InvalidOperationException>(() => operation.BeginAttempt(
            Guid.NewGuid(), Now.AddSeconds(30), TimeSpan.FromMinutes(1)));

        var newLease = operation.BeginAttempt(oldLease.Id, Now.AddMinutes(1), TimeSpan.FromMinutes(1));

        Assert.Equal(2, operation.LeaseGeneration);
        Assert.Equal(2, operation.AttemptCount);
        Assert.Equal(3, operation.Version);
        Assert.Throws<InvalidOperationException>(() => operation.Complete(oldLease, Now.AddMinutes(1)));

        operation.Complete(newLease, Now.AddMinutes(1));
        Assert.Equal(ExternalOperationState.Succeeded, operation.State);
        Assert.Null(operation.LeaseId);
        Assert.Equal(4, operation.Version);
        Assert.Throws<InvalidOperationException>(() => operation.BeginAttempt(
            Guid.NewGuid(), Now.AddMinutes(2), TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void An_uncertain_outcome_is_persisted_and_cannot_retry_before_its_due_time()
    {
        var operation = NewOperation();
        var lease = operation.BeginAttempt(Guid.NewGuid(), Now, TimeSpan.FromMinutes(1));
        operation.ScheduleRetry(lease, Now.AddSeconds(10), Now.AddMinutes(2), "upstream.timeout", outcomeUnknown: true);

        Assert.Equal(ExternalOperationState.Unknown, operation.State);
        Assert.Equal("upstream.timeout", operation.LastFailureCode);
        Assert.Equal(Now.AddMinutes(2), operation.NextAttemptAt);
        Assert.Null(operation.LeaseId);
        Assert.Throws<InvalidOperationException>(() => operation.BeginAttempt(
            Guid.NewGuid(), Now.AddMinutes(1), TimeSpan.FromMinutes(1)));
        Assert.Throws<ArgumentException>(() => NewOperation(fingerprint: "legal text"));
    }

    [Fact]
    public void Resume_only_advances_a_nonterminal_pending_operation_without_a_lease()
    {
        var operation = NewOperation();
        var lease = operation.BeginAttempt(Guid.NewGuid(), Now, TimeSpan.FromMinutes(1));
        operation.ScheduleRetry(lease, Now.AddSeconds(1), Now.AddMinutes(2), "upstream.timeout");
        var before = operation.Version;

        Assert.True(operation.RequestRetry(Now.AddSeconds(30)));
        Assert.Equal(ExternalOperationState.Pending, operation.State);
        Assert.Equal(Now.AddSeconds(30), operation.NextAttemptAt);
        Assert.Null(operation.LeaseId);
        Assert.Equal(before + 1, operation.Version);

        Assert.False(operation.RequestRetry(Now.AddSeconds(31)));
        Assert.Equal(before + 1, operation.Version);
    }

    [Fact]
    public void Resume_cannot_reclaim_processing_unknown_or_terminal_operations()
    {
        var processing = NewOperation();
        processing.BeginAttempt(Guid.NewGuid(), Now, TimeSpan.FromMinutes(1));
        Assert.Throws<InvalidOperationException>(() => processing.RequestRetry(Now.AddSeconds(1)));

        var unknown = NewOperation();
        var unknownLease = unknown.BeginAttempt(Guid.NewGuid(), Now, TimeSpan.FromMinutes(1));
        unknown.ScheduleRetry(unknownLease, Now.AddSeconds(1), Now.AddMinutes(2), "upstream.timeout", outcomeUnknown: true);
        Assert.Throws<InvalidOperationException>(() => unknown.RequestRetry(Now.AddSeconds(30)));

        var succeeded = NewOperation();
        var successLease = succeeded.BeginAttempt(Guid.NewGuid(), Now, TimeSpan.FromMinutes(1));
        succeeded.Complete(successLease, Now.AddSeconds(1));
        Assert.Throws<InvalidOperationException>(() => succeeded.RequestRetry(Now.AddSeconds(2)));

        var failed = NewOperation();
        var failedLease = failed.BeginAttempt(Guid.NewGuid(), Now, TimeSpan.FromMinutes(1));
        failed.Fail(failedLease, Now.AddSeconds(1), "request.invalid");
        Assert.Throws<InvalidOperationException>(() => failed.RequestRetry(Now.AddSeconds(2)));
    }

    private static ExternalOperation NewOperation(
        Guid? actor = null,
        Guid? resource = null,
        string replayKey = "test-replay-key",
        string? fingerprint = null) => new(
            Guid.NewGuid(), "pre-contract.generate", actor ?? Guid.NewGuid(), "minutes.generate-pre-contract",
            "minute", resource ?? Guid.NewGuid(), 1, replayKey, fingerprint ?? new string('a', 64), Now);
}
