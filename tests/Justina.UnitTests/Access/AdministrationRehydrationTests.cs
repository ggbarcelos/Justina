using Justina.AdminCore.Administration;
using PartnerEntity = Justina.AdminCore.Administration.Partner;

namespace Justina.UnitTests.Access;

public sealed class AdministrationRehydrationTests
{
    [Fact]
    public void Partner_restore_preserves_state_and_revision_and_rejects_invalid_persisted_values()
    {
        var partnerId = Guid.NewGuid();
        var scope = PartnerScope.Create([]);
        var address = new PartnerAddress("Rua Teste, 100", "São Paulo", "SP");
        var restored = PartnerEntity.Restore(
            partnerId,
            PartnerKind.Individual,
            "Ana Costa",
            "52998224725",
            null,
            address,
            scope,
            PartnerState.Inactive,
            long.MaxValue);

        Assert.Equal(partnerId, restored.Id);
        Assert.Equal(PartnerState.Inactive, restored.State);
        Assert.Equal(long.MaxValue, restored.AccessRevision);
        Assert.Throws<ArgumentOutOfRangeException>(() => PartnerEntity.Restore(
            partnerId,
            PartnerKind.Individual,
            "Ana Costa",
            "52998224725",
            null,
            address,
            scope,
            PartnerState.Active,
            0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PartnerEntity.Restore(
            partnerId,
            PartnerKind.Individual,
            "Ana Costa",
            "52998224725",
            null,
            address,
            scope,
            (PartnerState)99,
            1));
    }

    [Fact]
    public void Contact_restore_preserves_state_and_revision_and_rejects_inconsistent_persisted_access()
    {
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var grant = new PermissionGrant("leads", "lead", "create");
        var scope = PartnerScope.Create([grant]);
        var pending = PartnerContact.Create(contactId, partnerId, "Ana Costa", "ana@example.test");
        var level = AccessLevelDefinition.Create(Guid.NewGuid(), "Sem permissões").AddVersion([], []);
        var assignment = ContactAccessAssignment.Create(
            pending,
            level,
            scope,
            [new PermissionAdjustment(grant, isGranted: true)],
            []);
        var active = pending.AssignAccess(assignment, pending.AccessRevision);
        var restored = PartnerContact.Restore(
            active.Id,
            active.PartnerId,
            active.Name,
            active.Email,
            active.State,
            long.MaxValue,
            assignment);

        Assert.Equal(active.Id, restored.Id);
        Assert.Equal(active.PartnerId, restored.PartnerId);
        Assert.Equal(active.State, restored.State);
        Assert.Equal(long.MaxValue, restored.AccessRevision);
        Assert.True(restored.CanAuthenticate(assignment));
        Assert.Throws<ArgumentOutOfRangeException>(() => PartnerContact.Restore(
            contactId,
            partnerId,
            "Ana Costa",
            "ana@example.test",
            PartnerContactState.Pending,
            0,
            null));
        Assert.Throws<ArgumentOutOfRangeException>(() => PartnerContact.Restore(
            contactId,
            partnerId,
            "Ana Costa",
            "ana@example.test",
            (PartnerContactState)99,
            1,
            null));
        Assert.Throws<InvalidOperationException>(() => PartnerContact.Restore(
            contactId,
            partnerId,
            "Ana Costa",
            "ana@example.test",
            PartnerContactState.Active,
            1,
            null));
    }
}
