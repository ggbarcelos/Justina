using System.Security.Cryptography;
using System.Text;
using Justina.Api.Features.Access;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Messaging;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Infrastructure;

public sealed class WorkerRecoveryTests
{
    [Fact]
    public async Task RestartedNotificationProcessorRecoversStartedAttemptToPersistedRetry()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new JustinaWebApplicationFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database; worker recovery against PostgreSQL is unverified without it.");
        await factory.MigrateAsync(cancellationToken);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var user = new AppIdentityUser
        {
            Id = userId, AdminUserId = adminId, UserName = $"recovery-{userId:N}@example.test",
            NormalizedUserName = $"RECOVERY-{userId:N}@EXAMPLE.TEST", Email = $"recovery-{userId:N}@example.test",
            NormalizedEmail = $"RECOVERY-{userId:N}@EXAMPLE.TEST", EmailConfirmed = true
        };
        var session = new AuthSession(Guid.NewGuid(), userId, IdentityAudiences.Internal, now.AddMinutes(-1), now.AddHours(1));
        var endpointHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N"))));
        var protector = new EphemeralDataProtectionProvider().CreateProtector("Justina.PushSubscription.v1");
        var subscription = new PushSubscription(Guid.NewGuid(), userId, IdentityAudiences.Internal,
            "https://dashboard.justina.test", endpointHash,
            protector.Protect("https://fcm.googleapis.com/fcm/send/test"), "BExTtestP256dhPublicKey",
            protector.Protect("test-auth"), "internal-v1", session.Id, null, now.AddMinutes(-1));
        var businessEvent = new AttendanceEvent(Guid.NewGuid(), userId, "documents.checklist.sent",
            "checklist", Guid.NewGuid(), 1, now.AddMinutes(-1));
        var notification = new Notification(Guid.NewGuid(), businessEvent.Id, userId, subscription.Id, userId,
            IdentityAudiences.Internal, "https://dashboard.justina.test", NotificationChannels.Push,
            now.AddMinutes(-1), now.AddHours(1));
        var started = notification.BeginAttempt(now);

        db.AdminUsers.Add(new AdminUserEntity(adminId, IdentityAudiences.Internal, "active", null, 1, now.AddMinutes(-1), now.AddMinutes(-1)));
        db.Users.Add(user);
        db.AuthSessions.Add(session);
        db.PushSubscriptions.Add(subscription);
        db.AttendanceEvents.Add(businessEvent);
        db.NotificationPreferences.Add(new NotificationPreference(userId, IdentityAudiences.Internal,
            "https://dashboard.justina.test", businessEvent.Action, NotificationChannels.Push, true, now));
        db.Notifications.Add(notification);
        db.DeliveryAttempts.Add(started);
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>().ProcessPendingAsync(cancellationToken);

        var recovered = await db.Notifications.AsNoTracking().SingleAsync(x => x.Id == notification.Id, cancellationToken);
        var attempt = await db.DeliveryAttempts.AsNoTracking().SingleAsync(x => x.NotificationId == notification.Id, cancellationToken);
        Assert.Equal(NotificationStates.Unknown, recovered.Status);
        Assert.True(recovered.NextAttemptAt > now);
        Assert.Equal(DeliveryAttemptStates.Unknown, attempt.Status);
        Assert.Equal("notification.worker.interrupted", attempt.FailureCode);
    }
}
