using System.Security.Cryptography;
using System.Text;
using Justina.Api.Features.Access;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Messaging;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace Justina.Api.IntegrationTests.Infrastructure;

public sealed class WorkerRecoveryTests
{
    [Fact]
    public async Task SecondProcessorDoesNotRecoverOrResendWhileFirstTransportIsLive()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new NotificationLeaseFactory();
        Assert.SkipWhen(!factory.HasDatabase, "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database; live-send concurrency is unverified without it.");
        await factory.MigrateAsync(ct);
        var id = await SeedTeamsIntentAsync(factory, ct);
        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var secondScope = factory.Services.CreateAsyncScope();
        var first = firstScope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>().ProcessPendingAsync(ct);
        try
        {
            await factory.Sender.Started.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            // Beyond the old immediate recovery + retry delay, but within the enforced transport budget.
            factory.Clock.Advance(TimeSpan.FromSeconds(90));
            var secondProcessor = secondScope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>();
            await secondProcessor.ProcessPendingAsync(ct);
            // An immediately recovered attempt would now be due for retry. Keep the
            // original transport blocked and prove a later worker pass still cannot send.
            factory.Clock.Advance(TimeSpan.FromSeconds(10));
            await secondProcessor.ProcessPendingAsync(ct);
            var db = secondScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var live = await db.Notifications.AsNoTracking().SingleAsync(x => x.Id == id, ct);
            Assert.Equal(NotificationStates.Processing, live.Status);
            Assert.Equal(1, live.AttemptCount);
            Assert.Equal(1, factory.Sender.Calls);
        }
        finally { factory.Sender.Release.TrySetResult(true); }
        await first.WaitAsync(TimeSpan.FromSeconds(15), ct);
        await using var checkScope = factory.Services.CreateAsyncScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        Assert.Equal(NotificationStates.Accepted, (await checkDb.Notifications.AsNoTracking().SingleAsync(x => x.Id == id, ct)).Status);
        Assert.Single(await checkDb.DeliveryAttempts.Where(x => x.NotificationId == id).ToArrayAsync(ct));
        Assert.Equal(1, factory.Sender.Calls);
    }

    [Fact]
    public async Task InterruptedLiveClaimIsRecoveredOnlyAfterLeaseExpiry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new NotificationLeaseFactory();
        Assert.SkipWhen(!factory.HasDatabase, "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database; lease recovery is unverified without it.");
        await factory.MigrateAsync(ct);
        var id = await SeedTeamsIntentAsync(factory, ct);
        using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using (var firstScope = factory.Services.CreateAsyncScope())
        {
            var processing = firstScope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>().ProcessPendingAsync(interrupted.Token);
            await factory.Sender.Started.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            interrupted.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing);
        }
        await using var recoveryScope = factory.Services.CreateAsyncScope();
        var processor = recoveryScope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>();
        var db = recoveryScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        factory.Clock.Advance(NotificationRules.AttemptLease - TimeSpan.FromSeconds(1));
        await processor.ProcessPendingAsync(ct);
        Assert.Equal(NotificationStates.Processing, (await db.Notifications.AsNoTracking().SingleAsync(x => x.Id == id, ct)).Status);
        factory.Clock.Advance(TimeSpan.FromSeconds(1));
        await processor.ProcessPendingAsync(ct);
        var recovered = await db.Notifications.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        Assert.Equal(NotificationStates.Unknown, recovered.Status);
        Assert.True(recovered.NextAttemptAt > factory.Clock.GetUtcNow());
        Assert.Equal(1, factory.Sender.Calls);
        Assert.Equal("notification.worker.interrupted", (await db.DeliveryAttempts.AsNoTracking().SingleAsync(x => x.NotificationId == id, ct)).FailureCode);
        factory.Sender.Release.TrySetResult(true);
        factory.Clock.Advance(TimeSpan.FromSeconds(7));
        await processor.ProcessPendingAsync(ct);
        Assert.Equal(NotificationStates.Accepted, (await db.Notifications.AsNoTracking().SingleAsync(x => x.Id == id, ct)).Status);
        Assert.Equal(2, factory.Sender.Calls);
        Assert.Equal(2, await db.DeliveryAttempts.CountAsync(x => x.NotificationId == id, ct));
    }

    private static async Task<Guid> SeedTeamsIntentAsync(NotificationLeaseFactory factory, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var now = factory.Clock.GetUtcNow();
        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var email = $"lease-{userId:N}@example.test";
        db.AdminUsers.Add(new AdminUserEntity(adminId, IdentityAudiences.Internal, "active", null, 1, now, now));
        db.Users.Add(new AppIdentityUser
        {
            Id = userId,
            AdminUserId = adminId,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            EmailConfirmed = true
        });
        db.AuthSessions.Add(new AuthSession(Guid.NewGuid(), userId, IdentityAudiences.Internal, now, now.AddHours(1)));
        var businessEvent = new AttendanceEvent(Guid.NewGuid(), userId, "documents.checklist.sent", "checklist", Guid.NewGuid(), 1, now);
        db.AttendanceEvents.Add(businessEvent);
        db.NotificationPreferences.Add(new NotificationPreference(userId, IdentityAudiences.Internal,
            "https://dashboard.justina.test", businessEvent.Action, NotificationChannels.Teams, true, now));
        var notification = new Notification(Guid.NewGuid(), businessEvent.Id, userId, null, userId,
            IdentityAudiences.Internal, "https://dashboard.justina.test", NotificationChannels.Teams, now, now.AddHours(1));
        db.Notifications.Add(notification);
        await db.SaveChangesAsync(ct);
        return notification.Id;
    }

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
        var session = new AuthSession(Guid.NewGuid(), userId, IdentityAudiences.Internal, now.AddMinutes(-4), now.AddHours(1));
        var endpointHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N"))));
        var protector = new EphemeralDataProtectionProvider().CreateProtector("Justina.PushSubscription.v1");
        var subscription = new PushSubscription(Guid.NewGuid(), userId, IdentityAudiences.Internal,
            "https://dashboard.justina.test", endpointHash,
            protector.Protect("https://fcm.googleapis.com/fcm/send/test"), "BExTtestP256dhPublicKey",
            protector.Protect("test-auth"), "internal-v1", session.Id, null, now.AddMinutes(-4));
        var businessEvent = new AttendanceEvent(Guid.NewGuid(), userId, "documents.checklist.sent",
            "checklist", Guid.NewGuid(), 1, now.AddMinutes(-4));
        var notification = new Notification(Guid.NewGuid(), businessEvent.Id, userId, subscription.Id, userId,
            IdentityAudiences.Internal, "https://dashboard.justina.test", NotificationChannels.Push,
            now.AddMinutes(-4), now.AddHours(1));
        var started = notification.BeginAttempt(now.AddMinutes(-4));

        db.AdminUsers.Add(new AdminUserEntity(adminId, IdentityAudiences.Internal, "active", null, 1, now.AddMinutes(-4), now.AddMinutes(-4)));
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

internal sealed class NotificationLeaseFactory : JustinaWebApplicationFactory
{
    public NotificationLeaseClock Clock { get; } = new();
    public BlockingNotificationSender Sender { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IPrivateTeamsNotificationSender>();
            services.AddSingleton<IPrivateTeamsNotificationSender>(Sender);
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton<IResourceAccessPolicy, AllowNotificationLeaseAccess>();
        });
    }
}

internal sealed class NotificationLeaseClock : TimeProvider
{
    private long utcTicks = DateTimeOffset.UtcNow.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref utcTicks), TimeSpan.Zero);
    public void Advance(TimeSpan duration) => Interlocked.Add(ref utcTicks, duration.Ticks);
}

internal sealed class BlockingNotificationSender : IPrivateTeamsNotificationSender
{
    private int calls;
    public int Calls => Volatile.Read(ref calls);
    public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<WebPushDeliveryResult> SendPrivateAsync(Guid recipientUserId, string genericMessage, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref calls);
        Started.TrySetResult(true);
        await Release.Task.WaitAsync(cancellationToken);
        return new WebPushDeliveryResult(WebPushDeliveryOutcome.Accepted);
    }
}

internal sealed class AllowNotificationLeaseAccess : IResourceAccessPolicy
{
    public ValueTask<ResourceAccessDecision> EvaluateAsync(ResourceAccessRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ResourceAccessDecision.Allowed);
}
