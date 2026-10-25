using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Microsoft.AspNetCore.Mvc;

namespace Justina.Api.Features.Notifications;

public static class PushSubscriptionEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup($"{ApiDefaults.ApiV1Prefix}/notifications/push")
            .WithTags("Notifications")
            .RequireAuthorization();

        group.MapGet("/configuration", (HttpContext context, [FromServices] PushSubscriptionHandler handler) =>
            handler.GetConfiguration(context));
        group.MapPut("/subscriptions", (HttpContext context, [FromServices] PushSubscriptionHandler handler, CancellationToken cancellationToken) =>
            handler.RegisterAsync(context, cancellationToken))
            .AddEndpointFilter<CsrfEndpointFilter>();
        group.MapGet("/subscriptions", (HttpContext context, [FromServices] PushSubscriptionHandler handler, CancellationToken cancellationToken) =>
            handler.ListAsync(context, cancellationToken));
        group.MapDelete("/subscriptions/{subscriptionId:guid}", (
                Guid subscriptionId,
                HttpContext context,
                [FromServices] PushSubscriptionHandler handler,
                CancellationToken cancellationToken) =>
            handler.RevokeAsync(subscriptionId, context, cancellationToken))
            .AddEndpointFilter<CsrfEndpointFilter>();

        return endpoints;
    }
}
