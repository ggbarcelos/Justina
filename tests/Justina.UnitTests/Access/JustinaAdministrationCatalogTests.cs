using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;

namespace Justina.UnitTests.Access;

public sealed class JustinaAdministrationCatalogTests
{
    [Fact]
    public void Catalog_keeps_required_action_keys_explicit_and_ai_actions_disabled_pending_policy()
    {
        var catalog = JustinaAdministrationCatalog.Default;
        var assignableGrants = new[]
        {
            Grant("leads", "lead", "create"),
            Grant("leads", "lead", "read"),
            Grant("documents", "document", "upload"),
            Grant("documents", "document", "read"),
            Grant("meetings", "meeting", "consult"),
            Grant("meetings", "meeting", "confirm"),
            Grant("meetings", "meeting", "reschedule"),
            Grant("proposals", "proposal", "response.record.external")
        };
        var disabledGrants = new[]
        {
            Grant("ai", "workflow", "minutes.generate"),
            Grant("ai", "workflow", "precontract.generate"),
            Grant("ai", "document", "extract")
        };

        foreach (var grant in assignableGrants)
        {
            Assert.True(catalog.CanGrantToPartner(grant));
            Assert.Contains(catalog.Actions, action => action.Grant == grant && action.IsEnabled && action.IsPartnerAssignable);
        }

        foreach (var grant in disabledGrants)
        {
            Assert.False(catalog.CanGrantToPartner(grant));
            Assert.Contains(catalog.Actions, action => action.Grant == grant && !action.IsEnabled && !action.IsPartnerAssignable);
        }
    }

    [Fact]
    public void Initial_access_levels_are_empty_and_menu_presence_does_not_create_a_grant()
    {
        var catalog = JustinaAdministrationCatalog.Default;

        Assert.NotEmpty(catalog.InitialAccessLevels);
        Assert.All(catalog.InitialAccessLevels, level =>
        {
            Assert.NotEqual(Guid.Empty, level.DefinitionId);
            Assert.NotEqual(Guid.Empty, level.VersionId);
            Assert.Empty(level.Grants);
            Assert.Empty(level.VisibleMenus);
        });

        Assert.True(catalog.ContainsMenu(JustinaAdministrationCatalog.MenuKeys.Meetings));
        Assert.False(catalog.CanGrantToPartner(Grant("meetings", "meeting", "view")));
    }

    private static PermissionGrant Grant(string module, string resource, string action) =>
        new(module, resource, action);
}
