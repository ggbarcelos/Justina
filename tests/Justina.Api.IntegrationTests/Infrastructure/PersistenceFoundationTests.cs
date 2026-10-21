using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Supply JUSTINA_TEST_POSTGRES only for the isolated, disposable test database.
/// The full Docker runner will supply this connection after T005/T012.
/// </summary>
public sealed class PersistenceFoundationTests
{
    [Fact]
    public async Task PostgreSql_rejects_updates_and_deletes_of_history()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var db = await OpenTestDatabaseAsync(cancellationToken);
        var history = new AttendanceEvent(
            Guid.NewGuid(), Guid.NewGuid(), "minutes.confirmed", "minute", Guid.NewGuid(), 1, DateTimeOffset.UtcNow);
        db.AttendanceEvents.Add(history);
        await db.SaveChangesAsync(cancellationToken);

        var update = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"UPDATE justina.attendance_events SET action = 'minutes.changed' WHERE id = {history.Id}", cancellationToken));
        Assert.Equal(PostgresErrorCodes.CheckViolation, update.SqlState);

        var delete = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"DELETE FROM justina.attendance_events WHERE id = {history.Id}", cancellationToken));
        Assert.Equal(PostgresErrorCodes.CheckViolation, delete.SqlState);
        Assert.True(await db.AttendanceEvents.AsNoTracking().AnyAsync(
            item => item.Id == history.Id, cancellationToken));
    }

    [Fact]
    public async Task PostgreSql_deduplicates_the_business_intention_and_detects_reused_request_keys()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var db = await OpenTestDatabaseAsync(cancellationToken);
        var first = NewOperation();
        db.ExternalOperations.Add(first);
        await db.SaveChangesAsync(cancellationToken);

        var duplicateBusinessIntention = new ExternalOperation(
            first.AttendanceId, first.OperationType, Guid.NewGuid(), first.Action, first.ResourceType,
            first.ResourceId, first.ResourceVersion, Guid.NewGuid().ToString(), new string('a', 64), DateTimeOffset.UtcNow);
        db.ExternalOperations.Add(duplicateBusinessIntention);
        var businessError = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(cancellationToken));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(businessError.InnerException).SqlState);
        db.ChangeTracker.Clear();

        var replayKey = Guid.NewGuid().ToString();
        var actor = Guid.NewGuid();
        db.ExternalOperations.Add(NewOperation(actor, replayKey));
        await db.SaveChangesAsync(cancellationToken);
        db.ExternalOperations.Add(NewOperation(actor, replayKey));
        var replayError = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(cancellationToken));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(replayError.InnerException).SqlState);
    }

    [Fact]
    public async Task Only_one_concurrent_worker_can_claim_the_same_version()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var seed = await OpenTestDatabaseAsync(cancellationToken);
        var operation = NewOperation();
        seed.ExternalOperations.Add(operation);
        await seed.SaveChangesAsync(cancellationToken);

        await using var first = NewContext();
        await using var second = NewContext();
        var firstCopy = await first.ExternalOperations.SingleAsync(
            item => item.Id == operation.Id, cancellationToken);
        var secondCopy = await second.ExternalOperations.SingleAsync(
            item => item.Id == operation.Id, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        firstCopy.BeginAttempt(Guid.NewGuid(), now, TimeSpan.FromMinutes(1));
        secondCopy.BeginAttempt(Guid.NewGuid(), now, TimeSpan.FromMinutes(1));

        await first.SaveChangesAsync(cancellationToken);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(cancellationToken));
    }

    private static async Task<JustinaDbContext> OpenTestDatabaseAsync(CancellationToken cancellationToken)
    {
        var context = NewContext();
        await context.Database.MigrateAsync(cancellationToken);
        return context;
    }

    private static JustinaDbContext NewContext()
    {
        var connection = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connection),
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL test database; no relational result is verified without it.");
        return new JustinaDbContext(new DbContextOptionsBuilder<JustinaDbContext>().UseNpgsql(connection).Options);
    }

    private static ExternalOperation NewOperation(Guid? actor = null, string? replayKey = null) => new(
        Guid.NewGuid(), "pre-contract.generate", actor ?? Guid.NewGuid(), "minutes.generate-pre-contract",
        "minute", Guid.NewGuid(), 1, replayKey ?? Guid.NewGuid().ToString(), new string('a', 64), DateTimeOffset.UtcNow);
}
