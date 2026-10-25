using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Justina.Api.IntegrationTests.Features.Scheduling;

[Collection(AuthApiTestCollection.Name)]
public sealed class SchedulingPersistenceTests
{
    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("\u00A0")]
    [InlineData("\u2003")]
    public async Task Organizer_schedule_identity_is_canonical_and_unique_in_postgres(string whitespace)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new SchedulingApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run organizer schedule persistence tests.");
        await factory.MigrateAsync(cancellationToken);

        var tenantId = $"tenant-{Guid.NewGuid():N}";
        var mailbox = $"organizer-{Guid.NewGuid():N}@example.test";
        var scheduleId = Guid.NewGuid();
        var paddedIdentityId = Guid.NewGuid();
        var paddedMailboxId = Guid.NewGuid();
        var duplicateIdentityId = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        try
        {
            var schedule = new OrganizerSchedule(
                scheduleId,
                $"{whitespace}{tenantId}{whitespace}",
                $"{whitespace}{mailbox.ToUpperInvariant()}{whitespace}",
                DateTimeOffset.UtcNow);
            dbContext.OrganizerSchedules.Add(schedule);
            await dbContext.SaveChangesAsync(cancellationToken);

            var persisted = await dbContext.OrganizerSchedules.AsNoTracking()
                .SingleAsync(item => item.Id == scheduleId, cancellationToken);
            Assert.Equal(tenantId, persisted.TenantId);
            Assert.Equal(mailbox, persisted.OrganizerMailbox);

            var paddedIdentityError = await Assert.ThrowsAsync<PostgresException>(() =>
                InsertScheduleAsync(
                    dbContext,
                    paddedIdentityId,
                    $"{whitespace}{tenantId}{whitespace}",
                    mailbox,
                    cancellationToken));
            Assert.Equal(PostgresErrorCodes.CheckViolation, paddedIdentityError.SqlState);
            Assert.Equal("ck_organizer_schedules_identity", paddedIdentityError.ConstraintName);

            var paddedMailboxError = await Assert.ThrowsAsync<PostgresException>(() =>
                InsertScheduleAsync(
                    dbContext,
                    paddedMailboxId,
                    $"{tenantId}-mailbox",
                    $"{mailbox}{whitespace}",
                    cancellationToken));
            Assert.Equal(PostgresErrorCodes.CheckViolation, paddedMailboxError.SqlState);
            Assert.Equal("ck_organizer_schedules_identity", paddedMailboxError.ConstraintName);

            var duplicateIdentityError = await Assert.ThrowsAsync<PostgresException>(() =>
                InsertScheduleAsync(
                    dbContext,
                    duplicateIdentityId,
                    tenantId,
                    mailbox,
                    cancellationToken));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateIdentityError.SqlState);
            Assert.Equal("ux_organizer_schedules_tenant_mailbox", duplicateIdentityError.ConstraintName);
        }
        finally
        {
            await dbContext.Database.ExecuteSqlAsync(
                $"DELETE FROM justina.organizer_schedules WHERE id IN ({scheduleId}, {paddedIdentityId}, {paddedMailboxId}, {duplicateIdentityId})",
                cancellationToken);
        }
    }

    private static Task<int> InsertScheduleAsync(
        JustinaDbContext dbContext,
        Guid id,
        string tenantId,
        string mailbox,
        CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.organizer_schedules (id, tenant_id, organizer_mailbox, created_at)
            VALUES ({id}, {tenantId}, {mailbox}, {DateTimeOffset.UtcNow})
            """,
            cancellationToken);
}
