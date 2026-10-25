using Justina.Api.Infrastructure.Identity;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Supply JUSTINA_TEST_POSTGRES only for an isolated, disposable test database.
/// </summary>
public sealed class IdentityPersistenceTests
{
    [Fact]
    public async Task PostgreSql_enforces_identity_uniqueness_and_one_open_invitation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var db = await OpenTestDatabaseAsync(cancellationToken);
        var normalizedEmail = $"STAFF-{Guid.NewGuid():N}@EXAMPLE.TEST";
        var adminUserId = Guid.NewGuid();
        var user = NewUser(normalizedEmail, adminUserId);
        db.AdminUsers.Add(NewAdminUser(adminUserId));
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);

        await using (var duplicateEmail = NewContext())
        {
            var duplicate = NewUser(normalizedEmail, Guid.NewGuid());
            duplicateEmail.AdminUsers.Add(NewAdminUser(duplicate.AdminUserId));
            duplicateEmail.Users.Add(duplicate);
            await AssertUniqueViolationAsync(() => duplicateEmail.SaveChangesAsync(cancellationToken));
        }

        await using (var duplicateAdminLink = NewContext())
        {
            duplicateAdminLink.Users.Add(NewUser($"OTHER-{Guid.NewGuid():N}@EXAMPLE.TEST", adminUserId));
            await AssertUniqueViolationAsync(() => duplicateAdminLink.SaveChangesAsync(cancellationToken));
        }

        db.AccountInvitations.Add(NewInvitation(user.Id, revision: 1, new string('a', 64)));
        await db.SaveChangesAsync(cancellationToken);

        await using var duplicateOpenInvitation = NewContext();
        duplicateOpenInvitation.AccountInvitations.Add(NewInvitation(user.Id, revision: 2, new string('b', 64)));
        await AssertUniqueViolationAsync(() => duplicateOpenInvitation.SaveChangesAsync(cancellationToken));
    }

    [Fact]
    public async Task PostgreSql_persists_revocation_and_clears_an_accepted_message_envelope()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var db = await OpenTestDatabaseAsync(cancellationToken);
        var createdAt = DateTimeOffset.UtcNow;
        var user = NewUser($"STAFF-{Guid.NewGuid():N}@EXAMPLE.TEST", Guid.NewGuid());
        var session = new AuthSession(
            Guid.NewGuid(), user.Id, IdentityAudiences.Internal, createdAt, createdAt.AddHours(8));
        var envelopeProtector = new EphemeralDataProtectionProvider()
            .CreateProtector(IdentityDataProtectionPurposes.MessageDeliveryEnvelope);
        var envelope = envelopeProtector.Protect("invitation-code-for-test");
        var delivery = new IdentityMessageDelivery(
            Guid.NewGuid(), user.Id, IdentityMessagePurposes.InternalAccountInvitation,
            user.Email!, envelope, createdAt, createdAt.AddHours(24));

        db.AdminUsers.Add(NewAdminUser(user.AdminUserId));
        db.Users.Add(user);
        db.AuthSessions.Add(session);
        db.IdentityMessageDeliveries.Add(delivery);
        await db.SaveChangesAsync(cancellationToken);

        session.Revoke(createdAt.AddMinutes(1));
        delivery.RecordAttempt(createdAt.AddMinutes(1));
        delivery.MarkAccepted(createdAt.AddMinutes(2));
        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();

        var persistedSession = await db.AuthSessions.SingleAsync(item => item.Id == session.Id, cancellationToken);
        var persistedDelivery = await db.IdentityMessageDeliveries.SingleAsync(item => item.Id == delivery.Id, cancellationToken);

        Assert.NotNull(persistedSession.RevokedAt);
        Assert.InRange(
            persistedSession.RevokedAt.Value,
            createdAt.AddMinutes(1).AddTicks(-10),
            createdAt.AddMinutes(1).AddTicks(10));
        Assert.Equal(2, persistedSession.Version);
        Assert.NotNull(persistedDelivery.AcceptedAt);
        Assert.InRange(
            persistedDelivery.AcceptedAt.Value,
            createdAt.AddMinutes(2).AddTicks(-10),
            createdAt.AddMinutes(2).AddTicks(10));
        Assert.Null(persistedDelivery.ProtectedEnvelope);
        Assert.Equal(1, persistedDelivery.AttemptCount);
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

    private static AppIdentityUser NewUser(string normalizedEmail, Guid adminUserId)
    {
        var id = Guid.NewGuid();
        var normalizedName = $"STAFF-{id:N}".ToUpperInvariant();
        return new AppIdentityUser
        {
            Id = id,
            AdminUserId = adminUserId,
            UserName = normalizedName.ToLowerInvariant(),
            NormalizedUserName = normalizedName,
            Email = $"staff-{id:N}@example.test",
            NormalizedEmail = normalizedEmail
        };
    }

    private static AdminUserEntity NewAdminUser(Guid id)
    {
        var now = DateTimeOffset.UtcNow;
        return new AdminUserEntity(id, AdministrativeAudiences.Internal, "active", null, 1, now, now);
    }

    private static InternalAccountInvitation NewInvitation(Guid userId, long revision, string digest) => new(
        Guid.NewGuid(), userId, revision, digest, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(24));

    private static async Task AssertUniqueViolationAsync(Func<Task> saveChanges)
    {
        var exception = await Assert.ThrowsAsync<DbUpdateException>(saveChanges);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }
}
