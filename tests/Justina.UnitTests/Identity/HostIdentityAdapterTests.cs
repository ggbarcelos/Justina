using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;

namespace Justina.UnitTests.Identity;

public sealed class HostIdentityAdapterTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Internal_identity_requires_an_active_internal_admin_mapping()
    {
        var adminUserId = Guid.NewGuid();
        var user = NewUser(adminUserId);
        var activeInternalMapping = NewAdminUser(adminUserId, AdministrativeAudiences.Internal, "active", null);

        Assert.True(HostIdentityAdapter.IsActiveInternalIdentityMapping(user, activeInternalMapping, Now));
        Assert.False(HostIdentityAdapter.IsActiveInternalIdentityMapping(
            user,
            NewAdminUser(adminUserId, AdministrativeAudiences.Internal, "blocked", null),
            Now));
        Assert.False(HostIdentityAdapter.IsActiveInternalIdentityMapping(
            user,
            NewAdminUser(adminUserId, AdministrativeAudiences.Partner, "active", Guid.NewGuid()),
            Now));
        Assert.False(HostIdentityAdapter.IsActiveInternalIdentityMapping(
            user,
            NewAdminUser(Guid.NewGuid(), AdministrativeAudiences.Internal, "active", null),
            Now));
        Assert.False(HostIdentityAdapter.IsActiveInternalIdentityMapping(user, null, Now));
    }

    [Fact]
    public void Internal_identity_mapping_rejects_unconfirmed_or_locked_identity_users()
    {
        var adminUserId = Guid.NewGuid();
        var adminUser = NewAdminUser(adminUserId, AdministrativeAudiences.Internal, "active", null);
        var unconfirmed = NewUser(adminUserId);
        unconfirmed.EmailConfirmed = false;
        var locked = NewUser(adminUserId);
        locked.LockoutEnd = Now.AddMinutes(1);

        Assert.False(HostIdentityAdapter.IsActiveInternalIdentityMapping(unconfirmed, adminUser, Now));
        Assert.False(HostIdentityAdapter.IsActiveInternalIdentityMapping(locked, adminUser, Now));
    }

    private static AppIdentityUser NewUser(Guid adminUserId) => new()
    {
        Id = Guid.NewGuid(),
        AdminUserId = adminUserId,
        EmailConfirmed = true
    };

    private static AdminUserEntity NewAdminUser(
        Guid id,
        string audience,
        string state,
        Guid? partnerContactId) => new(
            id,
            audience,
            state,
            partnerContactId,
            revision: 1,
            createdAt: Now.AddDays(-1),
            updatedAt: Now);
}
