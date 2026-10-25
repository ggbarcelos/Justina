using Justina.AdminCore.Administration;

namespace Justina.UnitTests.OfflineSummaries;

/// <summary>
/// T061 can exercise the real partner authorization domain seam. The offline-summary
/// response/policy type is not present yet, so eligible-field and exact-TTL assertions
/// need the production response/policy seam from T062; no test-only policy is introduced.
/// </summary>
public sealed class OfflineSummaryPolicyTests
{
    [Fact]
    public void Revocation_advances_the_access_revision_and_invalidates_existing_partner_access()
    {
        var contact = PartnerContact.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Marina Costa",
            "marina@example.test");
        var viewGrant = new PermissionGrant("attendance", "attendance", "view");
        var accessLevel = AccessLevelDefinition.Create(Guid.NewGuid(), "Consulta")
            .AddVersion([viewGrant], ["attendances"]);
        var partnerScope = PartnerScope.Create([viewGrant]);
        var assignment = ContactAccessAssignment.Create(
            contact,
            accessLevel,
            partnerScope,
            [],
            ["attendances"]);
        var activeContact = contact.AssignAccess(assignment, contact.AccessRevision);
        var activeRevision = activeContact.AccessRevision;

        Assert.True(activeContact.CanAuthenticate(assignment));

        var revoked = activeContact.Block(expectedRevision: activeRevision);

        Assert.Equal(activeRevision + 1, revoked.AccessRevision);
        Assert.Equal(PartnerContactState.Blocked, revoked.State);
        Assert.False(revoked.CanAuthenticate(assignment));
        Assert.Throws<AccessRevisionConflictException>(
            () => revoked.Unblock(expectedRevision: activeRevision));
    }
}
