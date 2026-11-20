using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.AdminCore.Administration;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Identity;

namespace Justina.Api.Features.Leads;

public sealed class LeadCrmHub(
    UserManager<AppIdentityUser> userManager,
    IAssignmentAuthorizationPolicy assignmentAuthorizationPolicy,
    JustinaAdministrationCatalog catalog,
    JustinaPartnerAccessAuthorizationPolicy partnerAccessPolicy,
    ILogger<LeadCrmHub> logger) : Hub
{
    public const string InternalGroup = "lead-crm:internal";
    private static readonly PermissionGrant PartnerLeadReadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        "read");

    public static string PartnerGroup(Guid partnerId) => $"lead-crm:partner:{partnerId:N}";

    public override async Task OnConnectedAsync()
    {
        var httpContext = Context.GetHttpContext();
        if (httpContext?.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session
            || session.User.AdminUserId == Guid.Empty)
        {
            logger.LogDebug("CRM hub connection rejected because a validated session is unavailable.");
            Context.Abort();
            return;
        }

        // SessionValidator has already matched the session audience to the trusted public origin.
        // SignalR's connection HttpContext retains Items but not custom request features.
        if (session.Session.Audience == IdentityAudiences.Internal
            && session.PartnerIdentity is null)
        {
            var canViewCrm = await InternalLeadDocumentAccess.HasAccessAsync(userManager, session.User).ConfigureAwait(false)
                || await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(session.User.AdminUserId, Context.ConnectionAborted)
                    .ConfigureAwait(false);
            if (canViewCrm)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, InternalGroup, Context.ConnectionAborted).ConfigureAwait(false);
                await base.OnConnectedAsync().ConfigureAwait(false);
                return;
            }
        }

        if (session.Session.Audience == IdentityAudiences.Partner
            && session.PartnerIdentity is { } partner
            && session.Session.PartnerId == partner.PartnerId
            && catalog.CanGrantToPartner(PartnerLeadReadGrant)
            && await partnerAccessPolicy.IsAllowedAsync(session.User.AdminUserId, PartnerLeadReadGrant, Context.ConnectionAborted)
                .ConfigureAwait(false))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, PartnerGroup(partner.PartnerId), Context.ConnectionAborted)
                .ConfigureAwait(false);
            await base.OnConnectedAsync().ConfigureAwait(false);
            return;
        }

        logger.LogDebug("CRM hub connection rejected because the session audience or lead access is invalid.");
        Context.Abort();
    }
}

/// <summary>Broadcasts only a refresh hint; clients must reload records through the authorized API.</summary>
public sealed class LeadCrmRealtimePublisher(
    IHubContext<LeadCrmHub> hub,
    ILogger<LeadCrmRealtimePublisher> logger)
{
    public Task PublishChangedAsync(CancellationToken cancellationToken) =>
        PublishChangedAsync(hub.Clients.Group(LeadCrmHub.InternalGroup), cancellationToken);

    public Task PublishPartnerChangedAsync(Guid partnerId, CancellationToken cancellationToken)
    {
        if (partnerId == Guid.Empty) throw new ArgumentException("A partner ID is required.", nameof(partnerId));
        return PublishChangedAsync(hub.Clients.Group(LeadCrmHub.PartnerGroup(partnerId)), cancellationToken);
    }

    private async Task PublishChangedAsync(IClientProxy recipients, CancellationToken cancellationToken)
    {
        try
        {
            await recipients.SendAsync("crmChanged", cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("CRM realtime update could not be delivered ({ExceptionType}).", exception.GetType().Name);
        }
    }
}
