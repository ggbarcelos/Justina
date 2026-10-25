using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Features.Access;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.Infrastructure.Security;

public enum ResourceAccessDecision
{
    Allowed,
    Forbidden,
    NotFound
}

public enum ResourceAuthorizationOutcome
{
    Allowed,
    Unauthenticated,
    Forbidden,
    NotFound
}

public sealed record ResourceAuthorizationTarget
{
    public ResourceAuthorizationTarget(Guid attendanceId, string action, string resourceType, Guid resourceId)
    {
        AttendanceId = RequiredId(attendanceId, nameof(attendanceId));
        Action = RequiredCode(action, nameof(action));
        ResourceType = RequiredCode(resourceType, nameof(resourceType));
        ResourceId = RequiredId(resourceId, nameof(resourceId));
    }

    public Guid AttendanceId { get; }
    public string Action { get; }
    public string ResourceType { get; }
    public Guid ResourceId { get; }

    private static Guid RequiredId(Guid value, string parameterName)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("An opaque, non-empty resource reference is required.", parameterName);
        }

        return value;
    }

    private static string RequiredCode(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > PersistenceValue.CodeLength
            || !char.IsAsciiLetterOrDigit(value[0])
            || value.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not '.' and not '_' and not ':' and not '-'))
        {
            throw new ArgumentException("Use a bounded technical code for authorization actions and resource types.", parameterName);
        }

        return value;
    }
}

public sealed record ResourceAccessRequest(
    Guid ActorUserId,
    PublicAudience Audience,
    ResourceAuthorizationTarget Target);

/// <summary>
/// Supplies the host's authoritative attendance relationship and action/resource policy.
/// Return NotFound for absent or unlinked resources, and Forbidden for a known resource whose action is not granted.
/// </summary>
public interface IResourceAccessPolicy
{
    ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken);
}

/// <summary>Reads current internal-account state when an external operation is about to run.</summary>
public interface IInternalActorStatusReader
{
    ValueTask<bool> IsActiveInternalActorAsync(
        Guid actorUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

/// <summary>
/// Denies all resource access until an authoritative host policy is registered.
/// This keeps routes fail-closed before the attendance aggregate and grant snapshots exist.
/// </summary>
public sealed class FailClosedResourceAccessPolicy : IResourceAccessPolicy
{
    public ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(ResourceAccessDecision.NotFound);
}

public sealed class IdentityInternalActorStatusReader(
    UserManager<AppIdentityUser> userManager,
    HostIdentityAdapter hostIdentityAdapter) : IInternalActorStatusReader
{
    public async ValueTask<bool> IsActiveInternalActorAsync(
        Guid actorUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await userManager.FindByIdAsync(actorUserId.ToString("D"));
        return user is not null
            && await hostIdentityAdapter.IsActiveInternalIdentityAsync(user, now, cancellationToken)
                .ConfigureAwait(false);
    }
}

/// <summary>Denies actor checks when the host has no configured internal Identity store.</summary>
public sealed class FailClosedInternalActorStatusReader : IInternalActorStatusReader
{
    public ValueTask<bool> IsActiveInternalActorAsync(
        Guid actorUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(false);
    }
}

/// <summary>
/// The request handler must call this immediately before it reads or mutates an attendance resource.
/// A worker must call ReauthorizeExternalOperationAsync after claiming an operation and before its external effect.
/// </summary>
public sealed class ResourceAuthorization(
    IResourceAccessPolicy resourceAccessPolicy,
    IInternalActorStatusReader actorStatusReader,
    TimeProvider timeProvider,
    JustinaPartnerAccessAuthorizationPolicy? partnerAccessPolicy = null,
    JustinaAdministrationCatalog? catalog = null)
{
    public async Task<ResourceAuthorizationOutcome> AuthorizeAsync(
        HttpContext context,
        ResourceAuthorizationTarget target,
        CancellationToken cancellationToken)
    {
        var publicRequest = context.Features.Get<PublicRequestContext>();
        if (publicRequest is null
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated
            || !SessionValidator.IsValid(
                validated.Session,
                validated.User,
                context.User,
                publicRequest,
                timeProvider.GetUtcNow()))
        {
            return ResourceAuthorizationOutcome.Unauthenticated;
        }

        if (publicRequest.Audience == PublicAudience.Partner)
        {
            return await AuthorizePartnerAsync(validated, target, cancellationToken).ConfigureAwait(false);
        }

        if (publicRequest.Audience != PublicAudience.Internal)
        {
            return ResourceAuthorizationOutcome.Unauthenticated;
        }

        if (!await actorStatusReader.IsActiveInternalActorAsync(
                validated.User.Id,
                timeProvider.GetUtcNow(),
                cancellationToken))
        {
            return ResourceAuthorizationOutcome.Unauthenticated;
        }

        return await EvaluatePolicyAsync(
            new ResourceAccessRequest(validated.User.Id, PublicAudience.Internal, target),
            cancellationToken);
    }

    private async Task<ResourceAuthorizationOutcome> AuthorizePartnerAsync(
        ValidatedSession validated,
        ResourceAuthorizationTarget target,
        CancellationToken cancellationToken)
    {
        if (validated.PartnerIdentity is null || partnerAccessPolicy is null)
        {
            return ResourceAuthorizationOutcome.NotFound;
        }

        var activeCatalog = catalog ?? JustinaAdministrationCatalog.Default;
        var matches = activeCatalog.Actions
            .Where(action => action.IsEnabled
                && action.IsPartnerAssignable
                && string.Equals(action.Grant.ResourceKey, target.ResourceType, StringComparison.Ordinal)
                && string.Equals(action.Grant.ActionKey, target.Action, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length != 1)
        {
            return ResourceAuthorizationOutcome.NotFound;
        }

        if (!await partnerAccessPolicy.IsAllowedAsync(
                validated.User.AdminUserId,
                matches[0].Grant,
                cancellationToken).ConfigureAwait(false))
        {
            return ResourceAuthorizationOutcome.Forbidden;
        }

        return await EvaluatePolicyAsync(
            new ResourceAccessRequest(validated.User.Id, PublicAudience.Partner, target),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Rechecks actor and resource policy after the operation lease is claimed.
    /// A stored request is not authority to repeat an action after the user or attendance is no longer eligible.
    /// </summary>
    public async Task<ResourceAuthorizationOutcome> ReauthorizeExternalOperationAsync(
        ExternalOperation operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var now = timeProvider.GetUtcNow();
        if (operation.State != ExternalOperationState.Processing
            || operation.LeaseId is null
            || operation.LeaseExpiresAt <= now
            || !await actorStatusReader.IsActiveInternalActorAsync(
                operation.RequestedByUserId,
                now,
                cancellationToken))
        {
            return ResourceAuthorizationOutcome.Forbidden;
        }

        var target = new ResourceAuthorizationTarget(
            operation.AttendanceId,
            operation.Action,
            operation.ResourceType,
            operation.ResourceId);
        return await EvaluatePolicyAsync(
            new ResourceAccessRequest(operation.RequestedByUserId, PublicAudience.Internal, target),
            cancellationToken);
    }

    public static IResult? ToHttpResult(ResourceAuthorizationOutcome outcome) => outcome switch
    {
        ResourceAuthorizationOutcome.Allowed => null,
        ResourceAuthorizationOutcome.Unauthenticated => Results.Unauthorized(),
        ResourceAuthorizationOutcome.Forbidden => Results.Forbid(),
        ResourceAuthorizationOutcome.NotFound => Results.NotFound(),
        _ => Results.Forbid()
    };

    private async Task<ResourceAuthorizationOutcome> EvaluatePolicyAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken)
    {
        var decision = await resourceAccessPolicy.EvaluateAsync(request, cancellationToken);
        return decision switch
        {
            ResourceAccessDecision.Allowed => ResourceAuthorizationOutcome.Allowed,
            ResourceAccessDecision.NotFound => ResourceAuthorizationOutcome.NotFound,
            ResourceAccessDecision.Forbidden => ResourceAuthorizationOutcome.Forbidden,
            _ => ResourceAuthorizationOutcome.Forbidden
        };
    }
}

public static class ResourceAuthorizationServiceCollectionExtensions
{
    public static IServiceCollection AddResourceAuthorization(this IServiceCollection services)
    {
        services.TryAddScoped<IResourceAccessPolicy, FailClosedResourceAccessPolicy>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(UserManager<AppIdentityUser>))
            && services.Any(descriptor => descriptor.ServiceType == typeof(HostIdentityAdapter)))
        {
            services.TryAddScoped<IInternalActorStatusReader, IdentityInternalActorStatusReader>();
        }
        else
        {
            services.TryAddScoped<IInternalActorStatusReader, FailClosedInternalActorStatusReader>();
        }

        services.TryAddScoped<ResourceAuthorization>();
        return services;
    }
}
