using System.Net;
using System.Text.Json;
using Justina.Api.IntegrationTests.Features.Leads;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class InternalUserListingTests
{
    [Fact]
    public async Task Only_internal_administrators_can_list_internal_users_and_profiles()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        var administrator = await factory.CreateUserAsync(true, ct);
        var target = await factory.CreateUserAsync(true, ct, administrator: false);
        var outsider = await factory.CreateUserAsync(true, ct, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, target.Id, "lawyer", ct);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        try
        {
            using var anonymous = factory.CreateInternalClient();
            using var anonymousResponse = await anonymous.GetAsync("/api/v1/users", ct);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
            using var outsiderClient = factory.CreateInternalClient();
            await AccessEndpointTestSupport.LoginInternalAsync(outsiderClient, outsider, ct);
            using var denied = await outsiderClient.GetAsync("/api/v1/users", ct);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var partnerResponse = await partner.Client.GetAsync("/api/v1/users", ct);
            Assert.Equal(HttpStatusCode.Forbidden, partnerResponse.StatusCode);
            using var client = factory.CreateInternalClient();
            await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, ct);
            using var response = await client.GetAsync("/api/v1/users?page=1&pageSize=100", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var users = body.RootElement.GetProperty("items").EnumerateArray().ToArray();
            var targetRow = Assert.Single(users, item => item.GetProperty("id").GetGuid() == target.AdminUserId);
            Assert.Contains(targetRow.GetProperty("profiles").EnumerateArray(), profile => profile.GetString() == "lawyer");
            Assert.True(targetRow.GetProperty("revision").GetInt64() > 0);
            Assert.DoesNotContain(users, item => item.GetProperty("id").GetGuid() == partner.PartnerAdminUserId);
            Assert.DoesNotContain("password", body.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
            using var invalid = await client.GetAsync("/api/v1/users?page=0", ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(target.Id, ct);
            await factory.DeleteUserAsync(outsider.Id, ct);
            await factory.DeleteUserAsync(administrator.Id, ct);
        }
    }
}
