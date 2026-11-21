using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Messaging;
using Justina.Api.Infrastructure.Security;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.Features.Notifications;

public sealed record NotificationPreferenceResponse(string EventType, string Channel, bool IsEnabled, long? Version,
    bool IsRequired = false);
public sealed record UpdateNotificationPreferenceRequest(bool IsEnabled, long? ExpectedVersion);

public sealed class NotificationPreferenceHandler(
    JustinaDbContext db,
    TimeProvider clock)
{
    public async Task<IResult> ListAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor, out var failure)) return failure!;
        var storedPreferences = await db.NotificationPreferences.AsNoTracking()
            .Where(x => x.UserId == actor!.UserId && x.Audience == actor.Audience && x.Origin == actor.Origin)
            .OrderBy(x => x.EventType).ThenBy(x => x.Channel)
            .Select(x => new { x.EventType, x.Channel, x.IsEnabled, x.Version })
            .ToListAsync(cancellationToken);
        var preferences = storedPreferences.Select(item =>
        {
            var required = NotificationRules.IsRequiredPush(actor!.Audience, item.EventType, item.Channel);
            return new NotificationPreferenceResponse(item.EventType, item.Channel,
                required || item.IsEnabled, item.Version, required);
        }).ToList();
        if (actor!.Audience == IdentityAudiences.Internal)
        {
            foreach (var eventType in new[] { "lead.registered", "meeting.requested", "meeting.forwarded", "meeting.participant.assigned", "meeting.scheduled" })
            {
                if (preferences.All(item => item.EventType != eventType || item.Channel != NotificationChannels.Push))
                {
                    var required = NotificationRules.IsRequiredPush(actor.Audience, eventType, NotificationChannels.Push);
                    preferences.Add(new NotificationPreferenceResponse(eventType, NotificationChannels.Push, required, null, required));
                }
            }
        }
        preferences = preferences.OrderBy(item => item.EventType).ThenBy(item => item.Channel).ToList();
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(preferences);
    }

    public async Task<IResult> UpdateAsync(
        string eventType, string channel, HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor, out var failure)) return failure!;
        UpdateNotificationPreferenceRequest? request;
        try { request = await context.Request.ReadFromJsonAsync<UpdateNotificationPreferenceRequest>(cancellationToken); }
        catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
        if (request is null || !NotificationRules.IsSupportedEvent(eventType)
            || channel is not (NotificationChannels.Push or NotificationChannels.Teams)
            || (channel == NotificationChannels.Teams && actor!.Audience != IdentityAudiences.Internal))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["preference"] = ["The preference is invalid."] });

        if (NotificationRules.IsRequiredPush(actor!.Audience, eventType, channel))
            return Results.Conflict(new { code = "notification_preference_required" });

        var preference = await db.NotificationPreferences.SingleOrDefaultAsync(x => x.UserId == actor!.UserId
            && x.Audience == actor.Audience && x.Origin == actor.Origin && x.EventType == eventType && x.Channel == channel, cancellationToken);
        var now = clock.GetUtcNow();
        if (preference is null)
        {
            if (request.ExpectedVersion is not null) return Results.Conflict();
            preference = new NotificationPreference(actor!.UserId, actor.Audience, actor.Origin, eventType, channel, request.IsEnabled, now);
            db.NotificationPreferences.Add(preference);
        }
        else
        {
            if (request.ExpectedVersion is null || request.ExpectedVersion != preference.Version) return Results.Conflict();
            try { preference.Update(request.IsEnabled, request.ExpectedVersion.Value, now); }
            catch (InvalidOperationException) { return Results.Conflict(); }
        }
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent first PUT inserted the same composite preference key.
            return Results.Conflict();
        }
        return Results.Ok(new NotificationPreferenceResponse(preference.EventType, preference.Channel, preference.IsEnabled, preference.Version));
    }

    private static bool TryGetActor(HttpContext context, out PreferenceActor? actor, out IResult? failure)
    {
        actor = null; failure = null;
        if (context.Features.Get<PublicRequestContext>() is not { } request
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session)
        { failure = Results.Unauthorized(); return false; }
        var audience = request.Audience == PublicAudience.Internal ? IdentityAudiences.Internal
            : request.Audience == PublicAudience.Partner ? IdentityAudiences.Partner : null;
        if (audience is null || session.User.Id != session.Session.UserId || session.Session.Audience != audience
            || (request.Audience == PublicAudience.Partner && session.PartnerIdentity is null))
        { failure = Results.Forbid(); return false; }
        actor = new PreferenceActor(session.User.Id, audience, request.Origin.GetLeftPart(UriPartial.Authority));
        return true;
    }

    private sealed record PreferenceActor(Guid UserId, string Audience, string Origin);
}

public static class NotificationEndpoints
{
    public static IServiceCollection AddNotificationEndpoints(this IServiceCollection services)
    {
        services.AddScoped<NotificationPreferenceHandler>();
        services.AddScoped<NotificationResolver>();
        services.AddNotificationMessaging();
        return services;
    }

    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup($"{ApiDefaults.ApiV1Prefix}/notifications/preferences")
            .WithTags("Notifications").RequireAuthorization();
        group.MapGet("", (HttpContext context, [FromServices] NotificationPreferenceHandler handler, CancellationToken ct) => handler.ListAsync(context, ct));
        group.MapPut("/{eventType}/{channel}", (string eventType, string channel, HttpContext context, [FromServices] NotificationPreferenceHandler handler, CancellationToken ct) => handler.UpdateAsync(eventType, channel, context, ct))
            .AddEndpointFilter<CsrfEndpointFilter>();
        endpoints.MapGet($"{ApiDefaults.ApiV1Prefix}/notifications/{{notificationId:guid}}/resolve",
            (Guid notificationId, HttpContext context, [FromServices] NotificationResolver resolver, CancellationToken ct) => resolver.ResolveAsync(notificationId, context, ct))
            .WithTags("Notifications").RequireAuthorization();
        return endpoints;
    }
}

public sealed record NotificationResolveResponse(string Path);

/// <summary>Resolves an opaque push reference only after rechecking the current actor and resource grant.</summary>
public sealed class NotificationResolver(
    JustinaDbContext db,
    IResourceAccessPolicy resourceAccessPolicy,
    JustinaPartnerAccessAuthorizationPolicy partnerAccessPolicy,
    JustinaAdministrationCatalog catalog,
    TimeProvider clock)
{
    public async Task<IResult> ResolveAsync(Guid notificationId, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Features.Get<PublicRequestContext>() is not { } request
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session
            || notificationId == Guid.Empty)
            return Denied();

        var audience = request.Audience == PublicAudience.Internal ? IdentityAudiences.Internal
            : request.Audience == PublicAudience.Partner ? IdentityAudiences.Partner : null;
        if (audience is null || session.Session.Audience != audience || session.User.Id != session.Session.UserId
            || (audience == IdentityAudiences.Partner && session.PartnerIdentity is null)) return Denied();

        var origin = request.Origin.GetLeftPart(UriPartial.Authority);
        var now = clock.GetUtcNow();
        var notification = await db.Notifications.AsNoTracking().SingleOrDefaultAsync(item => item.Id == notificationId
            && item.RecipientUserId == session.User.Id && item.Audience == audience && item.Origin == origin
            && item.Channel == NotificationChannels.Push && item.Status == NotificationStates.Accepted
            && item.ExpiresAt > now, ct).ConfigureAwait(false);
        if (notification?.SubscriptionId is not Guid subscriptionId) return Denied();

        var subscription = await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == subscriptionId
            && item.UserId == session.User.Id && item.Audience == audience && item.Origin == origin
            && item.State == PushSubscriptionStates.Active && item.AuthSessionId == session.Session.Id
            && (item.ExpirationTime == null || item.ExpirationTime > now), ct).ConfigureAwait(false);
        if (subscription is null) return Denied();

        var businessEvent = await db.AttendanceEvents.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == notification.EventId, ct).ConfigureAwait(false);
        if (businessEvent is null) return Denied();
        var target = new ResourceAuthorizationTarget(businessEvent.AttendanceId, "read",
            businessEvent.ResourceType, businessEvent.ResourceId);
        var access = await resourceAccessPolicy.EvaluateAsync(
            new ResourceAccessRequest(session.User.Id, request.Audience, target), ct).ConfigureAwait(false);
        if (access != ResourceAccessDecision.Allowed) return Denied();

        if (request.Audience == PublicAudience.Partner)
        {
            var action = catalog.Actions.SingleOrDefault(item => item.IsEnabled && item.IsPartnerAssignable
                && item.Grant.ResourceKey == businessEvent.ResourceType && item.Grant.ActionKey == "read");
            if (action is null || !await partnerAccessPolicy.IsAllowedAsync(session.User.AdminUserId, action.Grant, ct)
                    .ConfigureAwait(false)) return Denied();
        }

        return Results.Ok(new NotificationResolveResponse($"/attendances/{businessEvent.AttendanceId:D}"));
    }

    private static IResult Denied() => Results.NotFound(new { message = "Este aviso não está disponível." });
}
