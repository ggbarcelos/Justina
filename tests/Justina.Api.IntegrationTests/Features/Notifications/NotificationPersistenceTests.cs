using System.Security.Cryptography;
using System.Text;
using Justina.Api.Features.Access;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.IntegrationTests.Features.Notifications;

/// <summary>
/// Supply JUSTINA_TEST_POSTGRES only for the isolated, disposable PostgreSQL test database.
/// </summary>
public sealed class NotificationPersistenceTests
{
    [Fact]
    public async Task PostgreSql_persists_protected_subscription_material_and_enforces_active_endpoint_uniqueness()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var db = await OpenTestDatabaseAsync(cancellationToken);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var (user, session) = await CreateInternalAccountAsync(db, now, cancellationToken);
        var endpointHash = NewDigest();
        var endpoint = $"https://push.example.test/send/{Guid.NewGuid():N}";
        var auth = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var protector = new EphemeralDataProtectionProvider().CreateProtector("Justina.PushSubscription.Test.v1");
        var protectedEndpoint = protector.Protect(endpoint);
        var protectedAuth = protector.Protect(auth);
        var subscription = NewSubscription(user.Id, session.Id, endpointHash, now, expirationTime: null,
            protectedEndpoint: protectedEndpoint, protectedAuth: protectedAuth);
        db.PushSubscriptions.Add(subscription);
        db.NotificationPreferences.Add(new NotificationPreference(
            user.Id,
            IdentityAudiences.Internal,
            "https://dashboard.justina.test",
            "documents.checklist.sent",
            NotificationChannels.Push,
            isEnabled: true,
            now));
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        var persisted = await db.PushSubscriptions.SingleAsync(item => item.Id == subscription.Id, cancellationToken);
        Assert.Equal(protectedEndpoint, persisted.ProtectedEndpoint);
        Assert.Equal(protectedAuth, persisted.ProtectedAuth);
        Assert.NotEqual(endpoint, persisted.ProtectedEndpoint);
        Assert.NotEqual(auth, persisted.ProtectedAuth);
        Assert.Null(persisted.ExpirationTime);
        Assert.Equal(session.Id, persisted.AuthSessionId);
        Assert.Equal(IdentityAudiences.Internal, persisted.Audience);
        Assert.Equal("https://dashboard.justina.test", persisted.Origin);
        Assert.True(await db.NotificationPreferences.AnyAsync(
            item => item.UserId == user.Id && item.EventType == "documents.checklist.sent", cancellationToken));

        await using (var duplicate = NewContext())
        {
            duplicate.PushSubscriptions.Add(NewSubscription(user.Id, session.Id, endpointHash, now.AddMinutes(1)));
            await AssertUniqueViolationAsync(() => duplicate.SaveChangesAsync(cancellationToken));
        }

        await using (var revoke = NewContext())
        {
            var oldSubscription = await revoke.PushSubscriptions.SingleAsync(
                item => item.Id == subscription.Id, cancellationToken);
            oldSubscription.Revoke(now.AddMinutes(2));
            await revoke.SaveChangesAsync(cancellationToken);
        }

        await using var replacement = NewContext();
        replacement.PushSubscriptions.Add(NewSubscription(user.Id, session.Id, endpointHash, now.AddMinutes(3)));
        await replacement.SaveChangesAsync(cancellationToken);
    }

    [Fact]
    public async Task PostgreSql_rejects_subscription_and_notification_binding_mismatches()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var db = await OpenTestDatabaseAsync(cancellationToken);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var (user, session) = await CreateInternalAccountAsync(db, now, cancellationToken);
        var (otherUser, _) = await CreateInternalAccountAsync(db, now.AddSeconds(1), cancellationToken);

        await using (var ownerMismatch = NewContext())
        {
            ownerMismatch.PushSubscriptions.Add(NewSubscription(
                otherUser.Id, session.Id, NewDigest(), now.AddSeconds(2)));
            await AssertForeignKeyViolationAsync(() => ownerMismatch.SaveChangesAsync(cancellationToken));
        }

        await using (var audienceMismatch = NewContext())
        {
            audienceMismatch.PushSubscriptions.Add(NewSubscription(
                user.Id,
                session.Id,
                NewDigest(),
                now.AddSeconds(3),
                audience: IdentityAudiences.Partner,
                origin: "https://partner.justina.test",
                vapidKeyId: "partner-v1"));
            await AssertForeignKeyViolationAsync(() => audienceMismatch.SaveChangesAsync(cancellationToken));
        }

        var subscription = NewSubscription(user.Id, session.Id, NewDigest(), now.AddSeconds(4));
        db.PushSubscriptions.Add(subscription);
        var originEvent = EventFor(user.Id, now.AddSeconds(5));
        var audienceEvent = EventFor(user.Id, now.AddSeconds(6));
        db.AttendanceEvents.AddRange(originEvent, audienceEvent);
        await db.SaveChangesAsync(cancellationToken);

        await using (var originMismatch = NewContext())
        {
            originMismatch.Notifications.Add(NewNotification(
                originEvent.Id,
                user.Id,
                subscription.Id,
                now.AddSeconds(7),
                origin: "https://partner.justina.test"));
            await AssertForeignKeyViolationAsync(() => originMismatch.SaveChangesAsync(cancellationToken));
        }

        await using (var audienceMismatch = NewContext())
        {
            audienceMismatch.Notifications.Add(NewNotification(
                audienceEvent.Id,
                user.Id,
                subscription.Id,
                now.AddSeconds(8),
                audience: IdentityAudiences.Partner));
            await AssertForeignKeyViolationAsync(() => audienceMismatch.SaveChangesAsync(cancellationToken));
        }
    }

    [Fact]
    public async Task PostgreSql_deduplicates_intents_and_allows_only_persisted_delivery_states_without_delivered()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var db = await OpenTestDatabaseAsync(cancellationToken);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var (user, session) = await CreateInternalAccountAsync(db, now, cancellationToken);
        var subscription = NewSubscription(user.Id, session.Id, NewDigest(), now);
        db.PushSubscriptions.Add(subscription);

        var events = Enumerable.Range(0, 6).Select(_ => EventFor(user.Id, now)).ToArray();
        db.AttendanceEvents.AddRange(events);
        var pending = NewNotification(events[0].Id, user.Id, subscription.Id, now);
        var processing = NewNotification(events[1].Id, user.Id, subscription.Id, now.AddSeconds(1));
        var processingAttempt = processing.BeginAttempt(now.AddSeconds(2));
        var accepted = NewNotification(events[2].Id, user.Id, subscription.Id, now.AddSeconds(3));
        var acceptedAttempt = accepted.BeginAttempt(now.AddSeconds(4));
        accepted.CompleteAttempt(acceptedAttempt, DeliveryAttemptStates.Accepted, now.AddSeconds(5));
        var unknown = NewNotification(events[3].Id, user.Id, subscription.Id, now.AddSeconds(6));
        var unknownAttempt = unknown.BeginAttempt(now.AddSeconds(7));
        var retryAt = now.AddSeconds(20);
        unknown.CompleteAttempt(
            unknownAttempt,
            DeliveryAttemptStates.Unknown,
            now.AddSeconds(8),
            retryAt,
            "provider-timeout");
        var failed = NewNotification(events[4].Id, user.Id, subscription.Id, now.AddSeconds(9));
        var failedAttempt = failed.BeginAttempt(now.AddSeconds(10));
        failed.CompleteAttempt(failedAttempt, DeliveryAttemptStates.Failed, now.AddSeconds(11), failureCode: "invalid-subscription");
        var expired = NewNotification(events[5].Id, user.Id, subscription.Id, now.AddSeconds(12));
        expired.MarkExpired(expired.ExpiresAt);

        db.Notifications.AddRange(pending, processing, accepted, unknown, failed, expired);
        db.DeliveryAttempts.AddRange(processingAttempt, acceptedAttempt, unknownAttempt, failedAttempt);
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        var expectedNotificationIds = new[]
        {
            pending.Id, processing.Id, accepted.Id, unknown.Id, failed.Id, expired.Id
        };
        var persistedStatuses = await db.Notifications.AsNoTracking()
            .Where(item => expectedNotificationIds.Contains(item.Id))
            .OrderBy(item => item.CreatedAt)
            .Select(item => item.Status)
            .ToArrayAsync(cancellationToken);
        Assert.Equal(
            new[] { NotificationStates.Pending, NotificationStates.Processing, NotificationStates.Accepted,
                NotificationStates.Unknown, NotificationStates.Failed, NotificationStates.Expired },
            persistedStatuses);
        Assert.Equal(4, await db.DeliveryAttempts.CountAsync(
            item => expectedNotificationIds.Contains(item.NotificationId), cancellationToken));
        Assert.Equal(retryAt, await db.Notifications.AsNoTracking()
            .Where(item => item.Id == unknown.Id)
            .Select(item => item.NextAttemptAt)
            .SingleAsync(cancellationToken));

        await using (var duplicatePushIntent = NewContext())
        {
            duplicatePushIntent.Notifications.Add(NewNotification(
                accepted.EventId, user.Id, subscription.Id, now.AddMinutes(1)));
            await AssertUniqueViolationAsync(() => duplicatePushIntent.SaveChangesAsync(cancellationToken));
        }

        var teamsEvent = EventFor(user.Id, now.AddMinutes(2));
        db.AttendanceEvents.Add(teamsEvent);
        await db.SaveChangesAsync(cancellationToken);
        var teamsIntent = NewTeamsNotification(teamsEvent.Id, user.Id, now.AddMinutes(2));
        db.Notifications.Add(teamsIntent);
        await db.SaveChangesAsync(cancellationToken);

        await using (var duplicateTeamsIntent = NewContext())
        {
            duplicateTeamsIntent.Notifications.Add(NewTeamsNotification(teamsEvent.Id, user.Id, now.AddMinutes(3)));
            await AssertUniqueViolationAsync(() => duplicateTeamsIntent.SaveChangesAsync(cancellationToken));
        }

        var delivered = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"UPDATE justina.notifications SET status = 'delivered' WHERE id = {accepted.Id}",
            cancellationToken));
        Assert.Equal(PostgresErrorCodes.CheckViolation, delivered.SqlState);
    }

    private static async Task<JustinaDbContext> OpenTestDatabaseAsync(CancellationToken cancellationToken)
    {
        var context = NewContext();
        await context.Database.MigrateAsync(cancellationToken);
        return context;
    }

    private static JustinaDbContext NewContext()
    {
        var connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString),
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database; no relational result is verified without it.");
        return new JustinaDbContext(new DbContextOptionsBuilder<JustinaDbContext>().UseNpgsql(connectionString).Options);
    }

    private static async Task<(AppIdentityUser User, AuthSession Session)> CreateInternalAccountAsync(
        JustinaDbContext db,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var adminUserId = Guid.NewGuid();
        var normalizedName = $"STAFF-{id:N}".ToUpperInvariant();
        var user = new AppIdentityUser
        {
            Id = id,
            AdminUserId = adminUserId,
            UserName = normalizedName.ToLowerInvariant(),
            NormalizedUserName = normalizedName,
            Email = $"staff-{id:N}@example.test",
            NormalizedEmail = $"STAFF-{id:N}@EXAMPLE.TEST"
        };
        var session = new AuthSession(Guid.NewGuid(), user.Id, IdentityAudiences.Internal, now, now.AddHours(8));
        db.AdminUsers.Add(new AdminUserEntity(adminUserId, IdentityAudiences.Internal, "active", null, 1, now, now));
        db.Users.Add(user);
        db.AuthSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        return (user, session);
    }

    private static PushSubscription NewSubscription(
        Guid userId,
        Guid sessionId,
        string endpointHash,
        DateTimeOffset createdAt,
        DateTimeOffset? expirationTime = null,
        string? protectedEndpoint = null,
        string? protectedAuth = null,
        string audience = IdentityAudiences.Internal,
        string origin = "https://dashboard.justina.test",
        string vapidKeyId = "internal-v1") => new(
            Guid.NewGuid(), userId, audience, origin, endpointHash,
            protectedEndpoint ?? Protect($"https://push.example.test/send/{endpointHash}"),
            "BExTtestP256dhPublicKey", protectedAuth ?? Protect("test-auth-secret"),
            vapidKeyId, sessionId, expirationTime, createdAt);

    private static Notification NewNotification(
        Guid eventId,
        Guid userId,
        Guid subscriptionId,
        DateTimeOffset createdAt,
        string audience = IdentityAudiences.Internal,
        string origin = "https://dashboard.justina.test") =>
        new(Guid.NewGuid(), eventId, userId, subscriptionId, userId, audience,
            origin, NotificationChannels.Push, createdAt, createdAt.AddHours(1));

    private static Notification NewTeamsNotification(Guid eventId, Guid userId, DateTimeOffset createdAt) =>
        new(Guid.NewGuid(), eventId, userId, null, userId, IdentityAudiences.Internal,
            "https://dashboard.justina.test", NotificationChannels.Teams, createdAt, createdAt.AddHours(1));

    private static AttendanceEvent EventFor(Guid actorUserId, DateTimeOffset occurredAt) =>
        new(Guid.NewGuid(), actorUserId, "documents.checklist.sent", "checklist", Guid.NewGuid(), 1, occurredAt);

    private static string Protect(string value) => new EphemeralDataProtectionProvider()
        .CreateProtector("Justina.PushSubscription.Test.v1")
        .Protect(value);

    private static string NewDigest() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N"))));

    private static async Task AssertUniqueViolationAsync(Func<Task> saveChanges)
    {
        var exception = await Assert.ThrowsAsync<DbUpdateException>(saveChanges);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }

    private static async Task AssertForeignKeyViolationAsync(Func<Task> saveChanges)
    {
        var exception = await Assert.ThrowsAsync<DbUpdateException>(saveChanges);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }
}
