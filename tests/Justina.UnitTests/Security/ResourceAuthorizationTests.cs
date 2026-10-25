using System.Security.Claims;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Http;

namespace Justina.UnitTests.Security;

public sealed class ResourceAuthorizationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AuthorizeAsync_requires_a_live_internal_session_and_passes_its_actor_to_policy()
    {
        var context = CreateContext(PublicAudience.Internal);
        var validated = Assert.IsType<ValidatedSession>(context.Items[SessionValidator.ValidatedSessionItemKey]);
        var policy = new FakeResourceAccessPolicy { Decision = ResourceAccessDecision.Allowed };
        var actorStatus = new FakeInternalActorStatusReader();
        actorStatus.SetActive(validated.User.Id);
        var authorization = new ResourceAuthorization(policy, actorStatus, new FixedTimeProvider(Now));
        var target = NewTarget();

        var outcome = await authorization.AuthorizeAsync(context, target, CancellationToken.None);

        Assert.Equal(ResourceAuthorizationOutcome.Allowed, outcome);
        Assert.Equal(1, policy.Calls);
        Assert.NotNull(policy.LastRequest);
        Assert.Equal(validated.User.Id, policy.LastRequest.ActorUserId);
        Assert.Equal(PublicAudience.Internal, policy.LastRequest.Audience);
        Assert.Same(target, policy.LastRequest.Target);
    }

    [Fact]
    public async Task AuthorizeAsync_rejects_missing_and_partner_sessions_before_resource_policy()
    {
        var missingSessionContext = new DefaultHttpContext();
        missingSessionContext.Features.Set(new PublicRequestContext(
            PublicAudience.Internal,
            new Uri("https://dashboard.example.test")));
        var policy = new FakeResourceAccessPolicy { Decision = ResourceAccessDecision.Allowed };
        var actorStatus = new FakeInternalActorStatusReader();
        var authorization = new ResourceAuthorization(policy, actorStatus, new FixedTimeProvider(Now));

        var missingSessionOutcome = await authorization.AuthorizeAsync(
            missingSessionContext, NewTarget(), CancellationToken.None);
        var partnerContext = CreateContext(PublicAudience.Partner);
        var partnerOutcome = await authorization.AuthorizeAsync(partnerContext, NewTarget(), CancellationToken.None);

        Assert.Equal(ResourceAuthorizationOutcome.Unauthenticated, missingSessionOutcome);
        Assert.Equal(ResourceAuthorizationOutcome.Unauthenticated, partnerOutcome);
        Assert.Equal(0, policy.Calls);
        Assert.Equal(0, actorStatus.Calls);
    }

    [Fact]
    public async Task Partner_unknown_attendance_action_fails_closed_before_host_resource_policy()
    {
        var user = NewUser();
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var session = new AuthSession(
            Guid.NewGuid(), user.Id, IdentityAudiences.Partner, Now.AddMinutes(-1), Now.AddHours(8), partnerId);
        var partnerIdentity = new PartnerSessionIdentity(
            partnerId,
            contactId,
            "Current contact",
            "INTERNAL@EXAMPLE.TEST",
            AdminUserRevision: 1,
            PartnerAccessRevision: 1,
            ContactAccessRevision: 1,
            AssignmentRevision: 1);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.Audience, IdentityAudiences.Partner),
            new Claim(JustinaSessionClaims.SecurityStamp, user.SecurityStamp!),
            new Claim(JustinaSessionClaims.PermissionsVersion, partnerIdentity.PermissionsVersion)
        ],
        authenticationType: JustinaAuthenticationSchemes.PartnerCookie));
        var context = new DefaultHttpContext { User = principal };
        context.Features.Set(new PublicRequestContext(
            PublicAudience.Partner,
            new Uri("https://partner.example.test")));
        context.Items[SessionValidator.ValidatedSessionItemKey] = new ValidatedSession(session, user, partnerIdentity);
        var policy = new FakeResourceAccessPolicy { Decision = ResourceAccessDecision.Allowed };
        var authorization = new ResourceAuthorization(
            policy,
            new FakeInternalActorStatusReader(),
            new FixedTimeProvider(Now));

        var outcome = await authorization.AuthorizeAsync(context, NewTarget(), CancellationToken.None);

        Assert.Equal(ResourceAuthorizationOutcome.NotFound, outcome);
        Assert.Equal(0, policy.Calls);
    }

    [Fact]
    public async Task AuthorizeAsync_rejects_a_session_after_its_security_stamp_changes()
    {
        var context = CreateContext(PublicAudience.Internal);
        var validated = Assert.IsType<ValidatedSession>(context.Items[SessionValidator.ValidatedSessionItemKey]);
        validated.User.SecurityStamp = "rotated-security-stamp";
        var policy = new FakeResourceAccessPolicy { Decision = ResourceAccessDecision.Allowed };
        var actorStatus = new FakeInternalActorStatusReader();
        actorStatus.SetActive(validated.User.Id);
        var authorization = new ResourceAuthorization(policy, actorStatus, new FixedTimeProvider(Now));

        var outcome = await authorization.AuthorizeAsync(context, NewTarget(), CancellationToken.None);

        Assert.Equal(ResourceAuthorizationOutcome.Unauthenticated, outcome);
        Assert.Equal(0, policy.Calls);
    }

    [Theory]
    [InlineData(ResourceAccessDecision.Allowed, ResourceAuthorizationOutcome.Allowed)]
    [InlineData(ResourceAccessDecision.Forbidden, ResourceAuthorizationOutcome.Forbidden)]
    [InlineData(ResourceAccessDecision.NotFound, ResourceAuthorizationOutcome.NotFound)]
    public async Task AuthorizeAsync_preserves_resource_policy_decisions(
        ResourceAccessDecision policyDecision,
        ResourceAuthorizationOutcome expected)
    {
        var context = CreateContext(PublicAudience.Internal);
        var validated = Assert.IsType<ValidatedSession>(context.Items[SessionValidator.ValidatedSessionItemKey]);
        var policy = new FakeResourceAccessPolicy { Decision = policyDecision };
        var actorStatus = new FakeInternalActorStatusReader();
        actorStatus.SetActive(validated.User.Id);
        var authorization = new ResourceAuthorization(policy, actorStatus, new FixedTimeProvider(Now));

        var outcome = await authorization.AuthorizeAsync(context, NewTarget(), CancellationToken.None);

        Assert.Equal(expected, outcome);
        Assert.Equal(1, policy.Calls);
    }

    [Fact]
    public async Task External_operation_reauthorization_requires_a_live_claim_and_active_internal_actor()
    {
        var actorId = Guid.NewGuid();
        var operation = NewExternalOperation(actorId);
        var policy = new FakeResourceAccessPolicy { Decision = ResourceAccessDecision.Allowed };
        var actorStatus = new FakeInternalActorStatusReader();
        actorStatus.SetActive(actorId, isActive: false);
        var authorization = new ResourceAuthorization(policy, actorStatus, new FixedTimeProvider(Now.AddSeconds(2)));

        var unclaimedOutcome = await authorization.ReauthorizeExternalOperationAsync(operation, CancellationToken.None);
        operation.BeginAttempt(Guid.NewGuid(), Now.AddSeconds(1), TimeSpan.FromMinutes(1));
        var inactiveActorOutcome = await authorization.ReauthorizeExternalOperationAsync(operation, CancellationToken.None);

        Assert.Equal(ResourceAuthorizationOutcome.Forbidden, unclaimedOutcome);
        Assert.Equal(ResourceAuthorizationOutcome.Forbidden, inactiveActorOutcome);
        Assert.Equal(1, actorStatus.Calls);
        Assert.Equal(0, policy.Calls);
    }

    [Fact]
    public async Task External_operation_reauthorization_checks_the_current_resource_policy_before_effect()
    {
        var actorId = Guid.NewGuid();
        var operation = NewExternalOperation(actorId);
        operation.BeginAttempt(Guid.NewGuid(), Now.AddSeconds(1), TimeSpan.FromMinutes(1));
        var policy = new FakeResourceAccessPolicy { Decision = ResourceAccessDecision.Forbidden };
        var actorStatus = new FakeInternalActorStatusReader();
        actorStatus.SetActive(actorId);
        var authorization = new ResourceAuthorization(policy, actorStatus, new FixedTimeProvider(Now.AddSeconds(2)));

        var outcome = await authorization.ReauthorizeExternalOperationAsync(operation, CancellationToken.None);

        Assert.Equal(ResourceAuthorizationOutcome.Forbidden, outcome);
        Assert.Equal(1, policy.Calls);
        Assert.NotNull(policy.LastRequest);
        Assert.Equal(actorId, policy.LastRequest.ActorUserId);
        Assert.Equal(operation.AttendanceId, policy.LastRequest.Target.AttendanceId);
        Assert.Equal(operation.Action, policy.LastRequest.Target.Action);
        Assert.Equal(operation.ResourceType, policy.LastRequest.Target.ResourceType);
        Assert.Equal(operation.ResourceId, policy.LastRequest.Target.ResourceId);
    }

    [Fact]
    public async Task Unconfigured_resource_policy_denies_access_by_default()
    {
        var policy = new FailClosedResourceAccessPolicy();
        var request = new ResourceAccessRequest(
            Guid.NewGuid(),
            PublicAudience.Internal,
            NewTarget());

        var decision = await policy.EvaluateAsync(request, CancellationToken.None);

        Assert.Equal(ResourceAccessDecision.NotFound, decision);
    }

    private static DefaultHttpContext CreateContext(PublicAudience audience)
    {
        var user = NewUser();
        var sessionId = Guid.NewGuid();
        var audienceName = audience == PublicAudience.Internal
            ? IdentityAudiences.Internal
            : IdentityAudiences.Partner;
        var session = new AuthSession(
            sessionId,
            user.Id,
            audienceName,
            Now.AddMinutes(-1),
            Now.AddHours(8),
            audience == PublicAudience.Partner ? Guid.NewGuid() : null);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(JustinaSessionClaims.SessionId, session.Id.ToString("D")),
            new Claim(JustinaSessionClaims.Audience, audienceName),
            new Claim(JustinaSessionClaims.SecurityStamp, user.SecurityStamp!)
        ],
        authenticationType: JustinaAuthenticationSchemes.ForAudience(audience)));
        var context = new DefaultHttpContext
        {
            User = principal
        };
        context.Features.Set(new PublicRequestContext(
            audience,
            new Uri(audience == PublicAudience.Internal
                ? "https://dashboard.example.test"
                : "https://partner.example.test")));
        context.Items[SessionValidator.ValidatedSessionItemKey] = new ValidatedSession(session, user);
        return context;
    }

    private static AppIdentityUser NewUser() => new()
    {
        Id = Guid.NewGuid(),
        AdminUserId = Guid.NewGuid(),
        Email = "internal@example.test",
        EmailConfirmed = true,
        SecurityStamp = "current-security-stamp"
    };

    private static ResourceAuthorizationTarget NewTarget() => new(
        Guid.NewGuid(),
        "attendance.read",
        "attendance",
        Guid.NewGuid());

    private static ExternalOperation NewExternalOperation(Guid actorUserId) => new(
        attendanceId: Guid.NewGuid(),
        operationType: "document.upload",
        requestedByUserId: actorUserId,
        action: "document.create",
        resourceType: "document",
        resourceId: Guid.NewGuid(),
        resourceVersion: 1,
        idempotencyKey: Guid.NewGuid().ToString("N"),
        requestFingerprint: new string('a', 64),
        requestedAt: Now);

    private sealed class FakeResourceAccessPolicy : IResourceAccessPolicy
    {
        public ResourceAccessDecision Decision { get; init; }
        public int Calls { get; private set; }
        public ResourceAccessRequest? LastRequest { get; private set; }

        public ValueTask<ResourceAccessDecision> EvaluateAsync(
            ResourceAccessRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            return ValueTask.FromResult(Decision);
        }
    }

    private sealed class FakeInternalActorStatusReader : IInternalActorStatusReader
    {
        private readonly HashSet<Guid> activeActors = [];

        public int Calls { get; private set; }

        public void SetActive(Guid actorUserId, bool isActive = true)
        {
            if (isActive)
            {
                activeActors.Add(actorUserId);
            }
            else
            {
                activeActors.Remove(actorUserId);
            }
        }

        public ValueTask<bool> IsActiveInternalActorAsync(
            Guid actorUserId,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(activeActors.Contains(actorUserId));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
