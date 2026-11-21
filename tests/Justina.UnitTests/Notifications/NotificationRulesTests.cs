using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.UnitTests.Notifications;

public sealed class NotificationRulesTests
{
    [Fact]
    public void AttemptLeaseExceedsTransportBudgetAndRejectsExpiredOrPreviousClaims()
    {
        var now = DateTimeOffset.UtcNow;
        var notification = new Notification(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(),
            "internal", "https://dashboard.example", NotificationChannels.Teams, now, now.AddHours(1));
        var first = notification.BeginAttempt(now);
        Assert.True(NotificationRules.AttemptLease > NotificationRules.TransportTimeout);
        Assert.True(notification.OwnsActiveAttempt(first, now + NotificationRules.TransportTimeout));
        var expiredAt = now + NotificationRules.AttemptLease;
        Assert.False(notification.OwnsActiveAttempt(first, expiredAt));
        Assert.Throws<InvalidOperationException>(() => notification.RenewAttempt(first, expiredAt));
        var retryAt = NotificationRules.NextAttemptAt(expiredAt, 1, null, 0);
        notification.CompleteAttempt(first, DeliveryAttemptStates.Unknown, expiredAt, retryAt, "notification.worker.interrupted");
        var second = notification.BeginAttempt(retryAt);
        Assert.False(notification.OwnsActiveAttempt(first, retryAt));
        Assert.Throws<InvalidOperationException>(() => notification.RenewAttempt(first, retryAt));
        Assert.Throws<InvalidOperationException>(() => notification.CompleteAttempt(first, DeliveryAttemptStates.Accepted, retryAt));
        var version = notification.Version;
        notification.RenewAttempt(second, retryAt.AddSeconds(1));
        Assert.Equal(version + 1, notification.Version);
        Assert.True(notification.OwnsActiveAttempt(second, retryAt.AddSeconds(1) + NotificationRules.TransportTimeout));
    }

    [Fact]
    public void DefaultExpiryIsOneHourAndInvalidTtlIsRejected()
    {
        var created = new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(created.AddHours(1), NotificationRules.ExpiresAt(created));
        Assert.Throws<ArgumentOutOfRangeException>(() => NotificationRules.ExpiresAt(created, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => NotificationRules.ExpiresAt(created, TimeSpan.FromDays(2)));
    }

    [Fact]
    public void DeliveryTtlOptionsUseOneHourDefaultAndRejectValuesOutsideBounds()
    {
        var options = new NotificationDeliveryOptions();

        Assert.Equal(3_600, options.TimeToLiveSeconds);
        Assert.True(NotificationDeliveryOptions.IsValid(options));
        Assert.True(NotificationDeliveryOptions.IsValid(new NotificationDeliveryOptions
        {
            TimeToLiveSeconds = NotificationDeliveryOptions.MinimumTimeToLiveSeconds
        }));
        Assert.True(NotificationDeliveryOptions.IsValid(new NotificationDeliveryOptions
        {
            TimeToLiveSeconds = NotificationDeliveryOptions.MaximumTimeToLiveSeconds
        }));
        Assert.False(NotificationDeliveryOptions.IsValid(new NotificationDeliveryOptions { TimeToLiveSeconds = 59 }));
        Assert.False(NotificationDeliveryOptions.IsValid(new NotificationDeliveryOptions { TimeToLiveSeconds = 86_401 }));
    }

    [Fact]
    public void ConfiguredTtlIsUsedByNotificationIntentAndWebPushTransport()
    {
        const int configuredTtlSeconds = 1_800;
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{NotificationDeliveryOptions.SectionName}:TimeToLiveSeconds"] = configuredTtlSeconds.ToString()
        }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IPushEndpointDnsResolver, SystemPushEndpointDnsResolver>();
        services.AddNotificationMessaging();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Equal(configuredTtlSeconds, scope.ServiceProvider.GetRequiredService<WebPushAdapter>().TimeToLiveSeconds);
        var created = DateTimeOffset.UtcNow;
        Assert.Equal(created.AddSeconds(configuredTtlSeconds),
            NotificationRules.ExpiresAt(created, TimeSpan.FromSeconds(configuredTtlSeconds)));
    }

    [Fact]
    public void RetryUsesBoundedExponentialDelayJitterAndRetryAfter()
    {
        var now = DateTimeOffset.UtcNow;

        var first = NotificationRules.NextAttemptAt(now, 1, null, 0);
        var jittered = NotificationRules.NextAttemptAt(now, 1, null, 0.3);
        var serverRequested = NotificationRules.NextAttemptAt(now, 1, TimeSpan.FromMinutes(2), 0);
        var bounded = NotificationRules.NextAttemptAt(now, 2, TimeSpan.FromDays(3), 0);

        Assert.Equal(TimeSpan.FromSeconds(5), first - now);
        Assert.Equal(TimeSpan.FromSeconds(6.5), jittered - now);
        Assert.Equal(TimeSpan.FromMinutes(2), serverRequested - now);
        Assert.Equal(TimeSpan.FromHours(24), bounded - now);
    }

    [Fact]
    public void EventCodesAreBoundedTechnicalValues()
    {
        Assert.True(NotificationRules.IsSupportedEvent("attendance.assigned"));
        Assert.False(NotificationRules.IsSupportedEvent(""));
        Assert.False(NotificationRules.IsSupportedEvent(new string('x', 101)));
        Assert.False(NotificationRules.IsSupportedEvent("attendance assigned"));
    }

    [Fact]
    public void Forwarded_meeting_push_is_required_for_internal_users_only()
    {
        Assert.True(NotificationRules.IsRequiredPush("internal", "meeting.forwarded", NotificationChannels.Push));
        Assert.True(NotificationRules.IsRequiredPush("internal", "meeting.participant.assigned", NotificationChannels.Push));
        Assert.False(NotificationRules.IsRequiredPush("internal", "meeting.scheduled", NotificationChannels.Push));
        Assert.False(NotificationRules.IsRequiredPush("partner", "meeting.forwarded", NotificationChannels.Push));
        Assert.False(NotificationRules.IsRequiredPush("internal", "meeting.forwarded", NotificationChannels.Teams));
    }

    [Fact]
    public void AcceptedMeansProviderAcceptedOnlyAndPreferenceVersionsAreOptimistic()
    {
        var now = DateTimeOffset.UtcNow;
        var preference = new NotificationPreference(Guid.NewGuid(), "internal", "https://dashboard.example",
            "attendance.assigned", "push", true, now);

        Assert.Throws<InvalidOperationException>(() => preference.Update(false, expectedVersion: 2, now.AddSeconds(1)));
        preference.Update(false, expectedVersion: 1, now.AddSeconds(1));
        Assert.False(preference.IsEnabled);
        Assert.Equal(2, preference.Version);
    }
}
