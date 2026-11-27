using System.Security.Cryptography;
using System.Text.Json;
using Justina.Api.Features.Notifications;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Justina.Api.Infrastructure.Messaging;

public sealed class NotificationDispatcher(
    JustinaDbContext db,
    TimeProvider clock,
    IOptions<NotificationDeliveryOptions> deliveryOptions)
{
    public async Task<int> EnqueueAsync(Guid eventId, Guid recipientUserId, Guid createdByUserId,
        string audience, string origin, string eventType, CancellationToken cancellationToken = default)
    {
        if (!NotificationRules.IsSupportedEvent(eventType)) throw new ArgumentException("Invalid event type.", nameof(eventType));
        var now = clock.GetUtcNow();
        var channels = await db.NotificationPreferences.AsNoTracking()
            .Where(x => x.UserId == recipientUserId && x.Audience == audience && x.Origin == origin
                && x.EventType == eventType && x.IsEnabled)
            .Select(x => x.Channel).Distinct().ToArrayAsync(cancellationToken);
        var count = 0;
        foreach (var channel in channels)
        {
            if (channel == NotificationChannels.Teams && audience != IdentityAudiences.Internal) continue;
            if (channel == NotificationChannels.Push)
            {
                var ids = await db.PushSubscriptions.AsNoTracking().Where(x => x.UserId == recipientUserId
                    && x.Audience == audience && x.Origin == origin && x.State == PushSubscriptionStates.Active
                    && (x.ExpirationTime == null || x.ExpirationTime > now)).Select(x => x.Id).ToArrayAsync(cancellationToken);
                foreach (var id in ids) count += await AddIfMissing(eventId, recipientUserId, id, createdByUserId, audience, origin, channel, now, cancellationToken);
            }
            else if (channel == NotificationChannels.Teams)
                count += await AddIfMissing(eventId, recipientUserId, null, createdByUserId, audience, origin, channel, now, cancellationToken);
        }
        return count;
    }

    public async Task<int> EnqueueRequiredPushAsync(Guid eventId, Guid recipientUserId, Guid createdByUserId,
        string audience, string origin, string eventType, CancellationToken cancellationToken = default)
    {
        if (!NotificationRules.IsRequiredPush(audience, eventType, NotificationChannels.Push))
            throw new ArgumentException("The event is not configured for required push delivery.", nameof(eventType));
        var now = clock.GetUtcNow();
        var ids = await db.PushSubscriptions.AsNoTracking().Where(x => x.UserId == recipientUserId
            && x.Audience == audience && x.Origin == origin && x.State == PushSubscriptionStates.Active
            && (x.ExpirationTime == null || x.ExpirationTime > now)).Select(x => x.Id).ToArrayAsync(cancellationToken);
        var count = 0;
        foreach (var id in ids)
            count += await AddIfMissing(eventId, recipientUserId, id, createdByUserId, audience, origin,
                NotificationChannels.Push, now, cancellationToken);
        return count;
    }

    private async Task<int> AddIfMissing(Guid eventId, Guid recipientId, Guid? subscriptionId, Guid creatorId,
        string audience, string origin, string channel, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Notifications.AnyAsync(x => x.EventId == eventId && x.RecipientUserId == recipientId
                && x.SubscriptionId == subscriptionId && x.Channel == channel, ct)) return 0;
        db.Notifications.Add(new Notification(Guid.NewGuid(), eventId, recipientId, subscriptionId, creatorId,
            audience, origin, channel, now, NotificationRules.ExpiresAt(
                now, TimeSpan.FromSeconds(deliveryOptions.Value.TimeToLiveSeconds))));
        try { await db.SaveChangesAsync(ct); return 1; }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        { db.ChangeTracker.Clear(); return 0; }
    }
}

public sealed class NotificationDeliveryWorker(IServiceScopeFactory scopes, ILogger<NotificationDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>()
                    .ProcessPendingAsync(stoppingToken, skipRetiredCrmEvents: true).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError("Notification worker iteration failed ({ExceptionType}).", exception.GetType().Name);
            }
        }
    }
}

public interface IPrivateTeamsNotificationSender
{
    Task<WebPushDeliveryResult> SendPrivateAsync(Guid recipientUserId, string genericMessage, CancellationToken cancellationToken);
}

/// <summary>Teams transport stays unavailable until tenant-scoped private messaging is configured.</summary>
public sealed class UnavailablePrivateTeamsNotificationSender : IPrivateTeamsNotificationSender
{
    public Task<WebPushDeliveryResult> SendPrivateAsync(Guid recipientUserId, string genericMessage, CancellationToken cancellationToken) =>
        Task.FromResult(new WebPushDeliveryResult(WebPushDeliveryOutcome.Failed, FailureCode: "teams.configuration.unavailable"));
}

public sealed class NotificationDeliveryProcessor(
    JustinaDbContext db,
    IDataProtectionProvider protection,
    HostIdentityAdapter identityAdapter,
    IResourceAccessPolicy resourceAccessPolicy,
    JustinaPartnerAccessAuthorizationPolicy partnerAccessPolicy,
    JustinaAdministrationCatalog administrationCatalog,
    IPrivateTeamsNotificationSender teamsSender,
    IConfiguration configuration,
    WebPushAdapter pushAdapter,
    TimeProvider clock)
{
    private readonly IDataProtector protector = protection.CreateProtector("Justina.PushSubscription.v1");
    private const int BatchSize = 25;

    public async Task ProcessPendingAsync(CancellationToken cancellationToken, bool skipRetiredCrmEvents = false)
    {
        var queue = db.Notifications.AsQueryable();
        if (skipRetiredCrmEvents)
        {
            string[] retiredActions = ["meeting.requested", "meeting.options.resubmitted", "meeting.forwarded",
                "meeting.participant.assigned", "meeting.options.requested", "meeting.scheduled"];
            queue = queue.Where(notification => !db.AttendanceEvents.Any(item =>
                item.Id == notification.EventId && item.ResourceType == "attendance" && retiredActions.Contains(item.Action)));
        }

        var now = clock.GetUtcNow();
        db.ChangeTracker.Clear();
        var leaseCutoff = now - NotificationRules.AttemptLease;
        var interrupted = await queue.Where(x => x.Status == NotificationStates.Processing && x.UpdatedAt <= leaseCutoff)
            .OrderBy(x => x.UpdatedAt).Take(BatchSize).ToArrayAsync(cancellationToken);
        foreach (var item in interrupted)
        {
            var started = await db.DeliveryAttempts.SingleOrDefaultAsync(x => x.NotificationId == item.Id
                && x.AttemptNumber == item.AttemptCount && x.Status == DeliveryAttemptStates.Started, cancellationToken);
            if (started is null) continue;
            var retryAt = NotificationRules.NextAttemptAt(now, item.AttemptCount, null, 0.2);
            if (item.AttemptCount >= NotificationRules.MaximumAttempts)
                item.CompleteAttempt(started, DeliveryAttemptStates.Failed, now, failureCode: "notification.retry.exhausted");
            else
                item.CompleteAttempt(started, DeliveryAttemptStates.Unknown, now,
                    item.ExpiresAt <= now ? now : retryAt < item.ExpiresAt ? retryAt : item.ExpiresAt, "notification.worker.interrupted");
        }
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
        var expired = await queue.Where(x => (x.Status == NotificationStates.Pending || x.Status == NotificationStates.Unknown)
            && x.ExpiresAt <= now).Take(BatchSize).ToArrayAsync(cancellationToken);
        foreach (var item in expired) item.MarkExpired(now);
        await db.SaveChangesAsync(cancellationToken);
        var due = await queue.AsNoTracking().Where(x => (x.Status == NotificationStates.Pending || x.Status == NotificationStates.Unknown)
                && x.ExpiresAt > now && x.NextAttemptAt <= now)
            .OrderBy(x => x.NextAttemptAt).Select(x => x.Id).Take(BatchSize).ToArrayAsync(cancellationToken);
        foreach (var id in due)
        {
            db.ChangeTracker.Clear();
            try { await ProcessOneAsync(id, cancellationToken).ConfigureAwait(false); }
            // Claim/renewal/completion are fenced by the persisted version. A competing
            // worker winning a claim must never cause this worker to send or overwrite it.
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
        }
    }

    private async Task ProcessOneAsync(Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var item = await db.Notifications.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (item is null || item.Status is not (NotificationStates.Pending or NotificationStates.Unknown)) return;
        var action = await db.AttendanceEvents.AsNoTracking().Where(x => x.Id == item.EventId)
            .Select(x => x.Action).SingleOrDefaultAsync(ct);
        var requiredPush = NotificationRules.IsRequiredPush(item.Audience, action, item.Channel);
        if (action is null || (!requiredPush && !await db.NotificationPreferences.AnyAsync(x => x.UserId == item.RecipientUserId
                && x.Audience == item.Audience && x.Origin == item.Origin && x.EventType == action
                && x.Channel == item.Channel && x.IsEnabled, ct)))
        { await CompleteWithoutSendAsync(item, now, "notification.preference.disabled", ct); return; }
        if (!await IsAuthorizedAsync(item, now, ct))
        { await CompleteWithoutSendAsync(item, now, "notification.authorization.revoked", ct); return; }
        if (item.AttemptCount >= NotificationRules.MaximumAttempts)
        { await CompleteWithoutSendAsync(item, now, "notification.retry.exhausted", ct); return; }
        var attempt = item.BeginAttempt(now);
        db.DeliveryAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        var authorizedImmediatelyBeforeSend = await IsAuthorizedAsync(item, clock.GetUtcNow(), ct).ConfigureAwait(false)
            && (requiredPush || await db.NotificationPreferences.AnyAsync(x => x.UserId == item.RecipientUserId
                && x.Audience == item.Audience && x.Origin == item.Origin && x.EventType == action
                && x.Channel == item.Channel && x.IsEnabled, ct));
        if (!await OwnsClaimAsync(item, attempt, clock.GetUtcNow(), ct)) return;
        if (!authorizedImmediatelyBeforeSend)
        {
            item.CompleteAttempt(attempt, DeliveryAttemptStates.Failed, clock.GetUtcNow(),
                failureCode: "notification.authorization.revoked");
            await db.SaveChangesAsync(ct);
            return;
        }
        var sendAt = clock.GetUtcNow();
        if (!await OwnsClaimAsync(item, attempt, sendAt, ct)) return;
        item.RenewAttempt(attempt, sendAt);
        await db.SaveChangesAsync(ct);
        if (!await OwnsClaimAsync(item, attempt, clock.GetUtcNow(), ct)
            || clock.GetUtcNow() + NotificationRules.TransportTimeout >= item.UpdatedAt + NotificationRules.AttemptLease) return;
        WebPushDeliveryResult result;
        using var transportCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Keep the entire transport (including endpoint resolution) below the lease.
        // A true timeout/crash still has an unknown remote outcome; retries remain at-least-once.
        transportCancellation.CancelAfter(NotificationRules.TransportTimeout);
        try
        {
            var send = item.Channel == NotificationChannels.Teams
                ? item.Audience == IdentityAudiences.Internal
                    ? teamsSender.SendPrivateAsync(item.RecipientUserId, "Há uma atualização disponível.", transportCancellation.Token)
                    : Task.FromResult(new WebPushDeliveryResult(WebPushDeliveryOutcome.Failed, FailureCode: "teams.audience.rejected"))
                : SendPushAsync(item, transportCancellation.Token);
            result = await send.WaitAsync(NotificationRules.TransportTimeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { result = new WebPushDeliveryResult(WebPushDeliveryOutcome.Unknown, FailureCode: "push.transport.error"); }

        var authorized = await IsAuthorizedAsync(item, clock.GetUtcNow(), ct).ConfigureAwait(false);
        var completedAt = clock.GetUtcNow();
        if (!await OwnsClaimAsync(item, attempt, completedAt, ct)) return;
        if (!authorized)
            item.CompleteAttempt(attempt, DeliveryAttemptStates.Failed, completedAt, failureCode: "notification.authorization.revoked");
        else if (result.Outcome == WebPushDeliveryOutcome.Accepted)
            item.CompleteAttempt(attempt, DeliveryAttemptStates.Accepted, completedAt);
        else if (result.Outcome == WebPushDeliveryOutcome.SubscriptionGone)
        {
            var sub = await db.PushSubscriptions.SingleOrDefaultAsync(x => x.Id == item.SubscriptionId, ct);
            sub?.Revoke(completedAt);
            item.CompleteAttempt(attempt, DeliveryAttemptStates.Failed, completedAt, failureCode: "push.subscription.gone");
        }
        else if (result.Outcome is WebPushDeliveryOutcome.Unknown or WebPushDeliveryOutcome.RateLimited)
        {
            var next = NotificationRules.NextAttemptAt(completedAt, item.AttemptCount, result.RetryAfter, RandomNumberGenerator.GetInt32(0, 31) / 100d);
            if (next >= item.ExpiresAt || item.AttemptCount >= NotificationRules.MaximumAttempts)
                item.CompleteAttempt(attempt, DeliveryAttemptStates.Failed, completedAt, failureCode: result.FailureCode ?? "push.retry.exhausted");
            else
                item.CompleteAttempt(attempt, DeliveryAttemptStates.Unknown, completedAt, next, result.FailureCode ?? "push.unknown");
        }
        else item.CompleteAttempt(attempt, DeliveryAttemptStates.Failed, completedAt, failureCode: result.FailureCode ?? "push.provider.rejected");
        await db.SaveChangesAsync(ct);
    }

    private Task<bool> OwnsClaimAsync(Notification item, DeliveryAttempt attempt, DateTimeOffset now, CancellationToken ct) =>
        item.OwnsActiveAttempt(attempt, now)
            ? db.Notifications.AsNoTracking().AnyAsync(x => x.Id == item.Id && x.Version == item.Version
                && x.Status == NotificationStates.Processing && x.AttemptCount == attempt.AttemptNumber, ct)
            : Task.FromResult(false);

    private async Task CompleteWithoutSendAsync(Notification item, DateTimeOffset now, string failureCode, CancellationToken ct)
    {
        var attempt = item.BeginAttempt(now);
        db.DeliveryAttempts.Add(attempt);
        item.CompleteAttempt(attempt, DeliveryAttemptStates.Failed, now, failureCode: failureCode);
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool> IsAuthorizedAsync(Notification item, DateTimeOffset now, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.RecipientUserId, ct);
        if (user is null || user.AdminUserId == Guid.Empty || user.LockoutEnd > now) return false;
        var businessEvent = await db.AttendanceEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.EventId, ct);
        if (businessEvent is null) return false;
        if (item.Audience == IdentityAudiences.Internal
            && !await identityAdapter.IsActiveInternalIdentityAsync(user, now, ct)) return false;
        var sessions = db.AuthSessions.AsNoTracking().Where(x => x.UserId == item.RecipientUserId
            && x.Audience == item.Audience && x.RevokedAt == null && x.ExpiresAt > now);
        var boundSessionId = item.SubscriptionId is null ? null : await db.PushSubscriptions.AsNoTracking()
            .Where(s => s.Id == item.SubscriptionId).Select(s => (Guid?)s.AuthSessionId).SingleOrDefaultAsync(ct);
        var session = boundSessionId is null
            ? await sessions.OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct)
            : await sessions.SingleOrDefaultAsync(x => x.Id == boundSessionId, ct);
        if (session is null) return false;
        if (item.Channel == NotificationChannels.Teams && item.Audience != IdentityAudiences.Internal) return false;

        // A still-existing event is not sufficient authority. Recheck the recipient's current
        // read grant against its attendance/resource immediately before the external effect.
        var target = new ResourceAuthorizationTarget(businessEvent.AttendanceId, "read",
            businessEvent.ResourceType, businessEvent.ResourceId);
        var audience = item.Audience == IdentityAudiences.Internal ? PublicAudience.Internal : PublicAudience.Partner;
        var access = await resourceAccessPolicy.EvaluateAsync(new ResourceAccessRequest(item.RecipientUserId, audience, target), ct);
        if (access != ResourceAccessDecision.Allowed) return false;
        if (audience == PublicAudience.Partner)
        {
            var action = administrationCatalog.Actions.SingleOrDefault(x => x.IsEnabled && x.IsPartnerAssignable
                && x.Grant.ResourceKey == businessEvent.ResourceType && x.Grant.ActionKey == "read");
            if (action is null || !await partnerAccessPolicy.IsAllowedAsync(user.AdminUserId, action.Grant, ct)) return false;
            return await identityAdapter.ReadActivePartnerIdentityAsync(user, session.PartnerId, ct) is not null;
        }
        if (item.Channel == NotificationChannels.Teams) return true;
        var subscription = await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.SubscriptionId
            && x.UserId == item.RecipientUserId && x.Audience == item.Audience && x.Origin == item.Origin
            && x.State == PushSubscriptionStates.Active && (x.ExpirationTime == null || x.ExpirationTime > now), ct);
        if (subscription is null) return false;
        return subscription.AuthSessionId == session.Id;
    }

    private async Task<WebPushDeliveryResult> SendPushAsync(Notification item, CancellationToken ct)
    {
        var subscription = await db.PushSubscriptions.SingleAsync(x => x.Id == item.SubscriptionId, ct);
        var audience = item.Audience == IdentityAudiences.Internal ? "Internal" : "Partner";
        var section = configuration.GetSection($"Notifications:Push:{audience}:Vapid");
        var request = new WebPushSendRequest(
            protector.Unprotect(subscription.ProtectedEndpoint), subscription.P256dh, protector.Unprotect(subscription.ProtectedAuth),
            JsonSerializer.Serialize(new { title = "Justina", body = "Há uma atualização disponível.", notificationId = item.Id.ToString("N") }),
            new WebPushVapidCredentials(section["PublicKey"] ?? "", section["PrivateKey"] ?? "", section["Subject"] ?? ""));
        return await pushAdapter.SendAsync(request, ct).ConfigureAwait(false);
    }
}

public static class NotificationMessagingRegistration
{
    public static IServiceCollection AddNotificationMessaging(this IServiceCollection services)
    {
        services.AddOptions<NotificationDeliveryOptions>()
            .BindConfiguration(NotificationDeliveryOptions.SectionName)
            .Validate(NotificationDeliveryOptions.IsValid,
                $"{NotificationDeliveryOptions.SectionName}:TimeToLiveSeconds must be between {NotificationDeliveryOptions.MinimumTimeToLiveSeconds} and {NotificationDeliveryOptions.MaximumTimeToLiveSeconds}.")
            .ValidateOnStart();
        services.AddSingleton<IPushEndpointDnsResolver, SystemPushEndpointDnsResolver>();
        services.AddSingleton<IWebPushTransportHandlerFactory, PinnedPushTransportHandlerFactory>();
        services.AddScoped<PushEndpointPolicy>();
        services.AddScoped<WebPushAdapter>(provider => new WebPushAdapter(
            provider.GetRequiredService<PushEndpointPolicy>(),
            provider.GetRequiredService<IWebPushTransportHandlerFactory>(),
            provider.GetRequiredService<TimeProvider>(),
            timeToLiveSeconds: provider.GetRequiredService<IOptions<NotificationDeliveryOptions>>().Value.TimeToLiveSeconds));
        services.AddSingleton<IPrivateTeamsNotificationSender, UnavailablePrivateTeamsNotificationSender>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<NotificationDeliveryProcessor>();
        return services;
    }
}
