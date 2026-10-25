using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using PartnerEntity = Justina.AdminCore.Administration.Partner;

namespace Justina.UnitTests.Access;

public sealed class AdministrationActorTests
{
    [Fact]
    public void Access_and_contact_state_revision_entities_reject_empty_actor_ids()
    {
        var accessRevisionRejection = Assert.Throws<ArgumentException>(() => new ContactAccessRevisionEntity(
            Guid.NewGuid(),
            revision: 1,
            Guid.NewGuid(),
            Guid.Empty,
            DateTimeOffset.UtcNow));
        var stateRevisionRejection = Assert.Throws<ArgumentException>(() => new PartnerContactStateRevisionEntity(
            Guid.NewGuid(),
            Guid.NewGuid(),
            revision: 2,
            "active",
            "blocked",
            Guid.Empty,
            DateTimeOffset.UtcNow));

        Assert.Equal("changedByUserId", accessRevisionRejection.ParamName);
        Assert.Equal("changedByUserId", stateRevisionRejection.ParamName);
    }

    [Fact]
    public async Task Add_contact_with_initial_access_requires_a_non_empty_admin_actor()
    {
        var service = new AdministrationService(new UnusedAdministrationStore());
        var setup = new ContactAccessSetup(Guid.NewGuid(), 1, [], []);

        var missingActor = await Assert.ThrowsAsync<ArgumentException>(() => service.AddContactAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Marina Costa",
            "marina@example.test",
            initialAccess: setup,
            cancellationToken: TestContext.Current.CancellationToken));
        var emptyActor = await Assert.ThrowsAsync<ArgumentException>(() => service.AddContactAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Marina Costa",
            "marina@example.test",
            initialAccess: setup,
            changedByAdminUserId: Guid.Empty,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("changedByAdminUserId", missingActor.ParamName);
        Assert.Equal("changedByAdminUserId", emptyActor.ParamName);
    }

    [Fact]
    public async Task Configure_contact_access_rejects_an_empty_admin_actor()
    {
        var service = new AdministrationService(new UnusedAdministrationStore());
        var setup = new ContactAccessSetup(Guid.NewGuid(), 1, [], []);

        var rejection = await Assert.ThrowsAsync<ArgumentException>(() => service.ConfigureContactAccessAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            expectedContactRevision: 1,
            expectedAssignmentRevision: null,
            setup: setup,
            changedByAdminUserId: Guid.Empty,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("changedByAdminUserId", rejection.ParamName);
    }

    [Fact]
    public async Task Block_and_unblock_contact_reject_an_empty_admin_actor()
    {
        var service = new AdministrationService(new UnusedAdministrationStore());
        var cancellationToken = TestContext.Current.CancellationToken;

        var blockRejection = await Assert.ThrowsAsync<ArgumentException>(() => service.BlockContactAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            expectedContactRevision: 1,
            changedByAdminUserId: Guid.Empty,
            cancellationToken));
        var unblockRejection = await Assert.ThrowsAsync<ArgumentException>(() => service.UnblockContactAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            expectedContactRevision: 1,
            changedByAdminUserId: Guid.Empty,
            cancellationToken));

        Assert.Equal("changedByAdminUserId", blockRejection.ParamName);
        Assert.Equal("changedByAdminUserId", unblockRejection.ParamName);
    }

    private sealed class UnusedAdministrationStore : IAdministrationStore
    {
        public Task<PartnerEntity?> FindPartnerAsync(Guid partnerId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PartnerContact?> FindContactAsync(Guid partnerId, Guid contactId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AccessLevelVersion?> FindAccessLevelVersionAsync(
            Guid definitionId,
            int version,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ContactAccessAssignment?> FindContactAccessAsync(
            Guid partnerId,
            Guid contactId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task AddPartnerAsync(PartnerEntity partner, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdatePartnerAsync(PartnerEntity partner, long expectedRevision, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task AddContactAsync(PartnerContact contact, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateContactAsync(
            PartnerContact contact,
            long expectedRevision,
            Guid changedByAdminUserId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SaveContactAccessAsync(
            PartnerContact contact,
            ContactAccessAssignment assignment,
            long? expectedContactRevision,
            long? expectedAssignmentRevision,
            Guid changedByAdminUserId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
