using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class AccessEndpointsTests
{
    private static readonly object LeadsCreateGrant = new
    {
        moduleKey = "leads",
        resourceKey = "lead",
        actionKey = "create"
    };

    [Theory]
    [InlineData(true, HttpStatusCode.NoContent)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task OpenRouter_access_requires_an_administrator(bool administrator, HttpStatusCode expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database.");
        await factory.MigrateAsync(ct);
        var user = await factory.CreateUserAsync(emailConfirmed: true, ct, administrator: administrator);
        try
        {
            using var client = factory.CreateInternalClient();
            await AccessEndpointTestSupport.LoginInternalAsync(client, user, ct);
            using var response = await client.GetAsync("/api/v1/openrouter/access", ct);
            Assert.Equal(expected, response.StatusCode);
        }
        finally { await factory.DeleteUserAsync(user.Id, ct); }
    }

    [Theory]
    [InlineData("GET", "/api/v1/partners")]
    [InlineData("GET", "/api/v1/access/catalog")]
    [InlineData("GET", "/api/v1/partners/00000000-0000-0000-0000-000000000001/contacts")]
    [InlineData("POST", "/api/v1/partners")]
    [InlineData("PATCH", "/api/v1/partners/00000000-0000-0000-0000-000000000001")]
    [InlineData("POST", "/api/v1/partners/00000000-0000-0000-0000-000000000001/contacts")]
    [InlineData("PATCH", "/api/v1/partners/00000000-0000-0000-0000-000000000001/contacts/00000000-0000-0000-0000-000000000002")]
    [InlineData("POST", "/api/v1/partners/00000000-0000-0000-0000-000000000001/contacts/preview")]
    [InlineData("POST", "/api/v1/users")]
    [InlineData("POST", "/api/v1/users/00000000-0000-0000-0000-000000000001/activation")]
    [InlineData("PATCH", "/api/v1/users/00000000-0000-0000-0000-000000000001")]
    [InlineData("PUT", "/api/v1/users/00000000-0000-0000-0000-000000000001/profiles")]
    public async Task Administrative_routes_require_an_internal_session(string method, string path)
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET")
        {
            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>(
                "/api/v1/auth/csrf",
                TestContext.Current.CancellationToken);
            Assert.NotNull(csrf?.Token);
            request.Headers.Add("X-CSRF-Token", csrf!.Token);
            request.Content = JsonContent.Create(CreateUnauthenticatedRouteBody(method, path));
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_internal_session_without_the_persisted_administrator_role_is_forbidden()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run role authorization tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(
            emailConfirmed: true,
            cancellationToken: cancellationToken,
            administrator: false);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            using var response = await client.GetAsync("/api/v1/access/catalog", cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

            const string requestedName = "Forbidden Staff Provisioning";
            var requestedEmail = $"forbidden-staff-{Guid.NewGuid():N}@example.test";
            using var provisioningResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/users",
                csrf,
                new { name = requestedName, email = requestedEmail },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, provisioningResponse.StatusCode);

            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            Assert.False(await dbContext.Users.AnyAsync(
                item => item.Email == requestedEmail,
                cancellationToken));
            Assert.False(await dbContext.AdminUsers.AnyAsync(
                item => item.DisplayName == requestedName,
                cancellationToken));
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Administrators_assign_and_revoke_explicit_internal_profiles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run internal profile tests.");
        await factory.MigrateAsync(cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var target = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        var nonAdministrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);

        try
        {
            using var administratorClient = factory.CreateInternalClient();
            using var targetClient = factory.CreateInternalClient();
            using var nonAdministratorClient = factory.CreateInternalClient();
            var administratorCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                administratorClient,
                administrator,
                cancellationToken);
            _ = await AccessEndpointTestSupport.LoginInternalAsync(targetClient, target, cancellationToken);
            var nonAdministratorCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                nonAdministratorClient,
                nonAdministrator,
                cancellationToken);

            using var denied = await AccessEndpointTestSupport.SendJsonAsync(
                nonAdministratorClient,
                HttpMethod.Put,
                $"/api/v1/users/{target.AdminUserId:D}/profiles",
                nonAdministratorCsrf,
                new { expectedRevision = 1, profiles = new[] { "lawyer" } },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

            using var grant = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Put,
                $"/api/v1/users/{target.AdminUserId:D}/profiles",
                administratorCsrf,
                new { expectedRevision = 1, profiles = new[] { "lawyer", "commercial" } },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
            using var grantBody = JsonDocument.Parse(await grant.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(2, grantBody.RootElement.GetProperty("revision").GetInt64());
            Assert.Equal(
                new[] { "commercial", "lawyer" },
                grantBody.RootElement.GetProperty("profiles").EnumerateArray().Select(item => item.GetString()).ToArray());
            using (var revokedSession = await targetClient.GetAsync("/api/v1/access/catalog", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, revokedSession.StatusCode);
            }

            _ = await AccessEndpointTestSupport.LoginInternalAsync(targetClient, target, cancellationToken);
            using (var lawyerAccess = await targetClient.GetAsync("/api/v1/attendances", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, lawyerAccess.StatusCode);
            }

            using var revoke = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Put,
                $"/api/v1/users/{target.AdminUserId:D}/profiles",
                administratorCsrf,
                new { expectedRevision = 2, profiles = new[] { "commercial" } },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
            using (var revokedLawyerSession = await targetClient.GetAsync("/api/v1/access/catalog", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, revokedLawyerSession.StatusCode);
            }

            _ = await AccessEndpointTestSupport.LoginInternalAsync(targetClient, target, cancellationToken);
            using var commercialCrm = await targetClient.GetAsync("/api/v1/attendances", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, commercialCrm.StatusCode);

            using var stale = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Put,
                $"/api/v1/users/{target.AdminUserId:D}/profiles",
                administratorCsrf,
                new { expectedRevision = 2, profiles = Array.Empty<string>() },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(nonAdministrator.Id, cancellationToken);
            await factory.DeleteUserAsync(target.Id, cancellationToken);
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Partner_create_rejects_missing_csrf_before_parsing_the_json_body()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/partners")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A valid CSRF token is required.", await AccessEndpointTestSupport.ReadProblemTitleAsync(
            response, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Internal_administrator_can_create_individual_and_company_partners_and_stale_revisions_conflict()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run partner administration route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);

            using var invalidDocument = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/partners",
                csrf,
                CreatePartnerRequest("individual", "Invalid CPF", cpf: "11111111111"),
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, invalidDocument.StatusCode);

            var individual = await CreatePartnerAsync(
                client,
                csrf,
                "individual",
                "Individual Partner",
                NewValidCpf(),
                null,
                cancellationToken);
            var company = await CreatePartnerAsync(
                client,
                csrf,
                "company",
                "Company Partner",
                null,
                NewValidCnpj(),
                cancellationToken);

            Assert.NotEqual(individual.Id, company.Id);

            using var partnersResponse = await client.GetAsync("/api/v1/partners", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, partnersResponse.StatusCode);
            Assert.Equal("no-store", partnersResponse.Headers.CacheControl?.ToString());
            var partnersBody = await partnersResponse.Content.ReadAsStringAsync(cancellationToken);
            Assert.Contains(individual.Id.ToString("D"), partnersBody, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(company.Id.ToString("D"), partnersBody, StringComparison.OrdinalIgnoreCase);

            using var staleUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/partners/{individual.Id:D}",
                csrf,
                new
                {
                    expectedRevision = individual.Revision + 1,
                    name = "Stale name",
                    cpf = NewValidCpf(),
                    address = NewAddress(),
                    maximumScope = new[] { LeadsCreateGrant }
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, staleUpdate.StatusCode);

            using var reducedScopeUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/partners/{individual.Id:D}",
                csrf,
                new
                {
                    expectedRevision = individual.Revision,
                    name = "Individual Partner",
                    cpf = NewValidCpf(),
                    address = NewAddress(),
                    maximumScope = Array.Empty<object>()
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, reducedScopeUpdate.StatusCode);
            using var reducedScopeDocument = JsonDocument.Parse(
                await reducedScopeUpdate.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(
                individual.Revision + 1,
                reducedScopeDocument.RootElement.GetProperty("accessRevision").GetInt64());
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Contact_access_is_limited_to_the_partner_scope_and_cross_partner_updates_are_hidden()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run partner contact route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            var firstPartner = await CreatePartnerAsync(
                client,
                csrf,
                "company",
                "Scoped Partner One",
                null,
                NewValidCnpj(),
                cancellationToken);
            var secondPartner = await CreatePartnerAsync(
                client,
                csrf,
                "company",
                "Scoped Partner Two",
                null,
                NewValidCnpj(),
                cancellationToken);
            var initialAccessLevel = GetInitialAccessLevel(factory);

            var firstContact = await CreateContactAsync(
                client,
                csrf,
                firstPartner.Id,
                "First Contact",
                $"first-{Guid.NewGuid():N}@example.test",
                initialAccessLevel,
                [LeadsCreateGrant],
                cancellationToken);
            await AssertPersistedEffectiveAccessAsync(
                factory,
                firstPartner.Id,
                firstContact.Id,
                initialAccessLevel,
                ["leads|lead|create"],
                ["leads"],
                cancellationToken);
            var secondContact = await CreateContactAsync(
                client,
                csrf,
                firstPartner.Id,
                "Second Contact",
                $"second-{Guid.NewGuid():N}@example.test",
                initialAccessLevel,
                [LeadsCreateGrant],
                cancellationToken);

            Assert.NotEqual(firstContact.Id, secondContact.Id);

            using var contactsResponse = await client.GetAsync(
                $"/api/v1/partners/{firstPartner.Id:D}/contacts",
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, contactsResponse.StatusCode);
            var contactsBody = await contactsResponse.Content.ReadAsStringAsync(cancellationToken);
            Assert.Contains(firstContact.Email, contactsBody, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(secondContact.Email, contactsBody, StringComparison.OrdinalIgnoreCase);

            using var contactUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/partners/{firstPartner.Id:D}/contacts/{firstContact.Id:D}",
                csrf,
                new
                {
                    expectedRevision = firstContact.Revision,
                    name = "First Contact Updated",
                    accessSetup = new
                    {
                        accessLevelId = initialAccessLevel.DefinitionId,
                        version = 1,
                        adjustments = new[]
                        {
                            new { grant = LeadsCreateGrant, isGranted = true }
                        },
                        visibleMenus = new[] { "leads" }
                    }
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, contactUpdate.StatusCode);
            using var contactUpdateDocument = JsonDocument.Parse(
                await contactUpdate.Content.ReadAsStringAsync(cancellationToken));
            var updatedContactRevision = contactUpdateDocument.RootElement
                .GetProperty("accessRevision")
                .GetInt64();
            Assert.Equal(firstContact.Revision + 1, updatedContactRevision);
            await AssertPersistedEffectiveAccessAsync(
                factory,
                firstPartner.Id,
                firstContact.Id,
                initialAccessLevel,
                ["leads|lead|create"],
                ["leads"],
                cancellationToken);

            using var outOfScopeContact = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/partners/{firstPartner.Id:D}/contacts",
                csrf,
                CreateContactRequest(
                    "Out of scope contact",
                    $"outside-{Guid.NewGuid():N}@example.test",
                    initialAccessLevel,
                    new[]
                    {
                        new
                        {
                            grant = new
                            {
                                moduleKey = "meetings",
                                resourceKey = "meeting",
                                actionKey = "consult"
                            },
                            isGranted = true
                        }
                    }),
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, outOfScopeContact.StatusCode);

            foreach (var aiAction in new[] { "minutes.generate", "precontract.generate" })
            {
                using var nonAssignableAiContact = await AccessEndpointTestSupport.SendJsonAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/v1/partners/{firstPartner.Id:D}/contacts",
                    csrf,
                    CreateContactRequest(
                        $"Non-assignable {aiAction} contact",
                        $"{Guid.NewGuid():N}@example.test",
                        initialAccessLevel,
                        [new
                        {
                            grant = new
                            {
                                moduleKey = "ai",
                                resourceKey = "workflow",
                                actionKey = aiAction
                            },
                            isGranted = true
                        }]),
                    cancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, nonAssignableAiContact.StatusCode);
            }

            using var crossPartnerUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/partners/{secondPartner.Id:D}/contacts/{firstContact.Id:D}",
                csrf,
                new { expectedRevision = updatedContactRevision, name = "Cross partner change" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, crossPartnerUpdate.StatusCode);

            using var staleContactUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/partners/{firstPartner.Id:D}/contacts/{firstContact.Id:D}",
                csrf,
                new { expectedRevision = firstContact.Revision, name = "Stale contact change" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, staleContactUpdate.StatusCode);

            using var reduceScope = await AccessEndpointTestSupport.SendJsonAsync(
                client, HttpMethod.Patch, $"/api/v1/partners/{firstPartner.Id:D}", csrf,
                new { expectedRevision = firstPartner.Revision, maximumScope = Array.Empty<object>() }, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, reduceScope.StatusCode);
            using var afterReduction = await client.GetAsync($"/api/v1/partners/{firstPartner.Id:D}/contacts", cancellationToken);
            using var afterReductionBody = JsonDocument.Parse(await afterReduction.Content.ReadAsStringAsync(cancellationToken));
            var firstAccess = afterReductionBody.RootElement.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("id").GetGuid() == firstContact.Id).GetProperty("effectiveAccess");
            Assert.Empty(firstAccess.GetProperty("grants").EnumerateArray());
            Assert.Single(firstAccess.GetProperty("snapshotGrants").EnumerateArray());
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Access_catalog_keeps_each_ai_action_separate_and_non_assignable_to_partners()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run access catalog route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var client = factory.CreateInternalClient();
            _ = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            using var response = await client.GetAsync("/api/v1/access/catalog", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var expectedLevelIds = factory.Services
                .GetRequiredService<JustinaAdministrationCatalog>()
                .InitialAccessLevels
                .Select(level => level.DefinitionId)
                .Order()
                .ToArray();
            var catalogLevelIds = document.RootElement.GetProperty("levels")
                .EnumerateArray()
                .Select(level => level.GetProperty("id").GetGuid())
                .Order()
                .ToArray();
            Assert.Equal(expectedLevelIds, catalogLevelIds);

            var actions = document.RootElement.GetProperty("actions").EnumerateArray().ToArray();
            var generateMinutes = FindAction(actions, "minutes.generate");
            var generatePreContract = FindAction(actions, "precontract.generate");
            Assert.NotEqual(
                generateMinutes.GetProperty("grant").GetProperty("actionKey").GetString(),
                generatePreContract.GetProperty("grant").GetProperty("actionKey").GetString());
            Assert.False(generateMinutes.GetProperty("isEnabled").GetBoolean());
            Assert.False(generatePreContract.GetProperty("isEnabled").GetBoolean());
            Assert.False(generateMinutes.GetProperty("isPartnerAssignable").GetBoolean());
            Assert.False(generatePreContract.GetProperty("isPartnerAssignable").GetBoolean());
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_user_provisioning_persists_name_without_creating_a_partner_contact()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run internal user provisioning tests.");
        await factory.MigrateAsync(cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? provisionedAdminUserId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);
            int contactCountBefore;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                contactCountBefore = await dbContext.PartnerContacts.CountAsync(cancellationToken);
            }

            var email = $"staff-{Guid.NewGuid():N}@example.test";
            using var response = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/users",
                csrf,
                new { name = "Staff Member", email, profiles = new[] { "commercial", "lawyer" } },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            using var responseDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var responseBody = responseDocument.RootElement;
            provisionedAdminUserId = responseBody.GetProperty("id").GetGuid();
            Assert.Equal("Staff Member", responseBody.GetProperty("name").GetString());
            Assert.Equal(email, responseBody.GetProperty("email").GetString());
            Assert.Equal("invited", responseBody.GetProperty("state").GetString());
            Assert.Equal(1, responseBody.GetProperty("revision").GetInt64());

            Guid provisionedIdentityUserId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var adminUser = await dbContext.AdminUsers.SingleAsync(
                    item => item.Id == provisionedAdminUserId.Value,
                    cancellationToken);
                Assert.Equal("Staff Member", adminUser.DisplayName);
                Assert.Equal(AdministrativeAudiences.Internal, adminUser.Audience);
                Assert.Equal("invited", adminUser.State);
                Assert.Null(adminUser.PartnerContactId);
                var identityUser = await dbContext.Users.SingleAsync(
                    item => item.AdminUserId == provisionedAdminUserId.Value,
                    cancellationToken);
                provisionedIdentityUserId = identityUser.Id;
                Assert.Equal(email.ToUpperInvariant(), identityUser.NormalizedEmail);
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
                Assert.False(await userManager.IsInRoleAsync(identityUser, "administrator"));
                Assert.True(await userManager.IsInRoleAsync(identityUser, "commercial"));
                Assert.True(await userManager.IsInRoleAsync(identityUser, "lawyer"));
                Assert.Equal(contactCountBefore, await dbContext.PartnerContacts.CountAsync(cancellationToken));
            }

            using var duplicate = await AccessEndpointTestSupport.SendJsonAsync(
                client, HttpMethod.Post, "/api/v1/users", csrf,
                new { name = "Duplicate Staff", email = email.ToUpperInvariant(), profiles = new[] { "commercial" } },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            using (var duplicateDocument = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync(cancellationToken)))
            {
                Assert.Contains("já está cadastrado", duplicateDocument.RootElement.GetProperty("errors")
                    .GetProperty("email")[0].GetString());
            }
            await using (var duplicateScope = factory.Services.CreateAsyncScope())
            {
                var dbContext = duplicateScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                Assert.False(await dbContext.AdminUsers.AnyAsync(
                    item => item.DisplayName == "Duplicate Staff", cancellationToken));
            }

            await factory.DeleteUserAsync(provisionedIdentityUserId, cancellationToken);
            provisionedAdminUserId = null;
        }
        finally
        {
            if (provisionedAdminUserId is { } adminUserId)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var identityUserId = await dbContext.Users.AsNoTracking()
                    .Where(item => item.AdminUserId == adminUserId)
                    .Select(item => (Guid?)item.Id)
                    .SingleOrDefaultAsync(cancellationToken);
                if (identityUserId is { } userId)
                {
                    await factory.DeleteUserAsync(userId, cancellationToken);
                }
            }

            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Resending_an_internal_activation_rotates_the_invitation_and_user_revision()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run activation resend tests.");
        await factory.MigrateAsync(cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? provisionedAdminUserId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);
            var email = $"resend-{Guid.NewGuid():N}@example.test";
            using var provisioned = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/users",
                csrf,
                new { name = "Invited Staff", email },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Created, provisioned.StatusCode);
            using var provisionedDocument = JsonDocument.Parse(await provisioned.Content.ReadAsStringAsync(cancellationToken));
            provisionedAdminUserId = provisionedDocument.RootElement.GetProperty("id").GetGuid();
            Guid identityUserId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                identityUserId = await dbContext.Users.AsNoTracking()
                    .Where(item => item.AdminUserId == provisionedAdminUserId.Value)
                    .Select(item => item.Id)
                    .SingleAsync(cancellationToken);
                Assert.Single(await dbContext.AccountInvitations
                    .Where(item => item.UserId == identityUserId)
                    .ToArrayAsync(cancellationToken));
            }

            using var resend = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/users/{provisionedAdminUserId:D}/activation",
                csrf,
                new { expectedRevision = 1 },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
            using var resendDocument = JsonDocument.Parse(await resend.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(2, resendDocument.RootElement.GetProperty("revision").GetInt64());
            Assert.Equal("invited", resendDocument.RootElement.GetProperty("state").GetString());

            using var staleResend = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/users/{provisionedAdminUserId:D}/activation",
                csrf,
                new { expectedRevision = 1 },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, staleResend.StatusCode);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var invitations = await dbContext.AccountInvitations.AsNoTracking()
                    .Where(item => item.UserId == identityUserId)
                    .OrderBy(item => item.Revision)
                    .ToArrayAsync(cancellationToken);
                Assert.Equal(2, invitations.Length);
                Assert.NotNull(invitations[0].RevokedAt);
                Assert.Null(invitations[1].RevokedAt);
                Assert.Equal(2, invitations[1].Revision);

                var deliveries = await dbContext.IdentityMessageDeliveries.AsNoTracking()
                    .Where(item => item.UserId == identityUserId
                        && item.Purpose == IdentityMessagePurposes.InternalAccountInvitation)
                    .OrderBy(item => item.CreatedAt)
                    .ToArrayAsync(cancellationToken);
                Assert.Equal(2, deliveries.Length);
                Assert.NotNull(deliveries[0].CancelledAt);
                Assert.NotNull(deliveries[1].ProtectedEnvelope);

                var identityUser = await dbContext.Users.SingleAsync(item => item.Id == identityUserId, cancellationToken);
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
                Assert.False(await userManager.IsInRoleAsync(identityUser, "administrator"));
            }
        }
        finally
        {
            if (provisionedAdminUserId is { } adminUserId)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var identityUserId = await dbContext.Users.AsNoTracking()
                    .Where(item => item.AdminUserId == adminUserId)
                    .Select(item => (Guid?)item.Id)
                    .SingleOrDefaultAsync(cancellationToken);
                if (identityUserId is { } userId)
                {
                    await factory.DeleteUserAsync(userId, cancellationToken);
                }
            }

            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_login_rejects_an_identity_whose_administrative_user_is_blocked()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run internal login state tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var adminUser = await dbContext.AdminUsers.SingleAsync(
                    item => item.Id == user.AdminUserId,
                    cancellationToken);
                adminUser.Revise(adminUser.Revision, displayName: null, state: "blocked", DateTimeOffset.UtcNow);
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            using var client = factory.CreateInternalClient();
            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            Assert.NotNull(csrf?.Token);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
            {
                Content = JsonContent.Create(new InternalLoginRequest(user.Email, "Correct-password-1!"))
            };
            request.Headers.Add("X-CSRF-Token", csrf!.Token);
            using var response = await client.SendAsync(request, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

            await using var verifyScope = factory.Services.CreateAsyncScope();
            var verifyDbContext = verifyScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            Assert.False(await verifyDbContext.AuthSessions.AnyAsync(
                item => item.UserId == user.Id,
                cancellationToken));
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Patch_cannot_activate_or_block_an_invited_internal_user()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run internal user state tests.");
        await factory.MigrateAsync(cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var target = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);

        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var adminUser = await dbContext.AdminUsers.SingleAsync(
                    item => item.Id == target.AdminUserId,
                    cancellationToken);
                dbContext.Entry(adminUser).Property(item => item.State).CurrentValue = "invited";
                var revision = dbContext.Entry(adminUser).Property(item => item.Revision);
                revision.OriginalValue = adminUser.Revision;
                revision.CurrentValue = checked(adminUser.Revision + 1);
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);

            using var activate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/users/{target.AdminUserId:D}",
                csrf,
                new { expectedRevision = 2, state = "active" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, activate.StatusCode);

            using var block = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/users/{target.AdminUserId:D}",
                csrf,
                new { expectedRevision = 2, state = "blocked" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, block.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(target.Id, cancellationToken);
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Blocking_then_unblocking_an_internal_user_does_not_restore_its_old_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run internal user state tests.");
        await factory.MigrateAsync(cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var target = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);

        try
        {
            using var administratorClient = factory.CreateInternalClient();
            using var targetClient = factory.CreateInternalClient();
            var administratorCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                administratorClient,
                administrator,
                cancellationToken);
            _ = await AccessEndpointTestSupport.LoginInternalAsync(targetClient, target, cancellationToken);
            var originalStamp = await ReadSecurityStampAsync(factory, target.Id, cancellationToken);

            using var sameState = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Patch,
                $"/api/v1/users/{target.AdminUserId:D}",
                administratorCsrf,
                new { expectedRevision = 1, state = "active" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, sameState.StatusCode);
            using var sameStateDocument = JsonDocument.Parse(await sameState.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(2, sameStateDocument.RootElement.GetProperty("revision").GetInt64());
            Assert.Equal(originalStamp, await ReadSecurityStampAsync(factory, target.Id, cancellationToken));
            using (var stillActive = await targetClient.GetAsync("/api/v1/auth/session", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, stillActive.StatusCode);
            }

            using var stale = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Patch,
                $"/api/v1/users/{target.AdminUserId:D}",
                administratorCsrf,
                new { expectedRevision = 1, state = "blocked" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            using var block = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Patch,
                $"/api/v1/users/{target.AdminUserId:D}",
                administratorCsrf,
                new { expectedRevision = 2, state = "blocked" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, block.StatusCode);
            using var blockDocument = JsonDocument.Parse(await block.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal("blocked", blockDocument.RootElement.GetProperty("state").GetString());
            Assert.Equal(3, blockDocument.RootElement.GetProperty("revision").GetInt64());
            var blockedStamp = await ReadSecurityStampAsync(factory, target.Id, cancellationToken);
            Assert.NotEqual(originalStamp, blockedStamp);

            Assert.True(await factory.HasRevokedSessionAsync(target.Id, cancellationToken));
            using var unblock = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Patch,
                $"/api/v1/users/{target.AdminUserId:D}",
                administratorCsrf,
                new { expectedRevision = 3, state = "active" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, unblock.StatusCode);
            Assert.NotEqual(blockedStamp, await ReadSecurityStampAsync(factory, target.Id, cancellationToken));

            using var oldSession = await targetClient.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);

            _ = await AccessEndpointTestSupport.LoginInternalAsync(targetClient, target, cancellationToken);
            using var newSession = await targetClient.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, newSession.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(target.Id, cancellationToken);
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Duplicate_partner_contact_email_returns_an_email_conflict()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run contact email conflict tests.");
        await factory.MigrateAsync(cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);
            var partner = await CreatePartnerAsync(
                client,
                csrf,
                "company",
                "Duplicate Contact Email Partner",
                null,
                NewValidCnpj(),
                cancellationToken);
            var accessLevel = GetInitialAccessLevel(factory);
            var email = $"duplicate-contact-{Guid.NewGuid():N}@example.test";
            await CreateContactAsync(
                client,
                csrf,
                partner.Id,
                "Original Contact",
                email,
                accessLevel,
                [LeadsCreateGrant],
                cancellationToken);

            using var duplicate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/partners/{partner.Id:D}/contacts",
                csrf,
                CreateContactRequest(
                    "Duplicate Contact",
                    email,
                    accessLevel,
                    [new { grant = LeadsCreateGrant, isGranted = true }]),
                cancellationToken);

            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            using var document = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal("E-mail já cadastrado.", document.RootElement.GetProperty("title").GetString());
            Assert.Equal(
                "Este e-mail já está associado a outro contato de parceiro.",
                document.RootElement.GetProperty("errors").GetProperty("email")[0].GetString());

            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            Assert.Equal(1, await dbContext.PartnerContacts.CountAsync(
                item => item.NormalizedEmail == email,
                cancellationToken));
        }
        finally
        {
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Contact_access_preview_uses_the_current_partner_revision_without_persisting_a_contact()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run contact preview tests.");
        await factory.MigrateAsync(cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);
            var partner = await CreatePartnerAsync(
                client,
                csrf,
                "company",
                "Preview Partner",
                null,
                NewValidCnpj(),
                cancellationToken);
            var accessLevel = GetInitialAccessLevel(factory);
            var email = $"preview-{Guid.NewGuid():N}@example.test";
            int contactsBefore;
            int assignmentsBefore;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                contactsBefore = await dbContext.PartnerContacts.CountAsync(cancellationToken);
                assignmentsBefore = await dbContext.ContactAccessAssignments.CountAsync(cancellationToken);
            }

            using var preview = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/partners/{partner.Id:D}/contacts/preview",
                csrf,
                new
                {
                    name = "Preview Contact",
                    email,
                    expectedPartnerRevision = partner.Revision,
                    accessSetup = new
                    {
                        accessLevelId = accessLevel.DefinitionId,
                        version = 1,
                        adjustments = new[] { new { grant = LeadsCreateGrant, isGranted = true } },
                        visibleMenus = new[] { "leads" }
                    }
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            using var previewDocument = JsonDocument.Parse(await preview.Content.ReadAsStringAsync(cancellationToken));
            var previewBody = previewDocument.RootElement;
            Assert.Equal("Preview Contact", previewBody.GetProperty("name").GetString());
            Assert.Equal(email, previewBody.GetProperty("email").GetString());
            var effectiveAccess = previewBody.GetProperty("effectiveAccess");
            Assert.True(effectiveAccess.GetProperty("canActivate").GetBoolean());
            Assert.True(effectiveAccess.GetProperty("canAuthenticate").GetBoolean());
            Assert.Equal(1, effectiveAccess.GetProperty("assignmentRevision").GetInt64());
            Assert.Equal(partner.Revision, effectiveAccess.GetProperty("partnerAccessRevision").GetInt64());
            Assert.Equal(1, effectiveAccess.GetProperty("grants").GetArrayLength());

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                Assert.Equal(contactsBefore, await dbContext.PartnerContacts.CountAsync(cancellationToken));
                Assert.Equal(assignmentsBefore, await dbContext.ContactAccessAssignments.CountAsync(cancellationToken));
                Assert.False(await dbContext.PartnerContacts.AnyAsync(
                    item => item.NormalizedEmail == email,
                    cancellationToken));
            }

            using var stalePreview = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/partners/{partner.Id:D}/contacts/preview",
                csrf,
                new
                {
                    name = "Stale Preview",
                    email = $"stale-{Guid.NewGuid():N}@example.test",
                    expectedPartnerRevision = partner.Revision + 1,
                    accessSetup = new
                    {
                        accessLevelId = accessLevel.DefinitionId,
                        version = 1,
                        adjustments = new[] { new { grant = LeadsCreateGrant, isGranted = true } },
                        visibleMenus = new[] { "leads" }
                    }
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, stalePreview.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    private static async Task<(Guid Id, long Revision)> CreatePartnerAsync(
        HttpClient client,
        string csrf,
        string kind,
        string name,
        string? cpf,
        string? cnpj,
        CancellationToken cancellationToken)
    {
        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Post,
            "/api/v1/partners",
            csrf,
            CreatePartnerRequest(kind, name, cpf, cnpj),
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return (
            document.RootElement.GetProperty("id").GetGuid(),
            document.RootElement.GetProperty("accessRevision").GetInt64());
    }

    private static async Task<(Guid Id, string Email, long Revision)> CreateContactAsync(
        HttpClient client,
        string csrf,
        Guid partnerId,
        string name,
        string email,
        JustinaAccessLevelSeed accessLevel,
        object[] grants,
        CancellationToken cancellationToken)
    {
        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/partners/{partnerId:D}/contacts",
            csrf,
            CreateContactRequest(name, email, accessLevel, grants.Select(grant => new
            {
                grant,
                isGranted = true
            }).ToArray()),
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return (
            document.RootElement.GetProperty("id").GetGuid(),
            email,
            document.RootElement.GetProperty("accessRevision").GetInt64());
    }

    private static object CreatePartnerRequest(string kind, string name, string? cpf = null, string? cnpj = null) => new
    {
        kind,
        name,
        cpf,
        cnpj,
        address = NewAddress(),
        maximumScope = new[] { LeadsCreateGrant }
    };

    private static object CreateUnauthenticatedRouteBody(string method, string path)
    {
        if (path == "/api/v1/users")
        {
            return new { name = "Unauthenticated staff", email = "unauthenticated-staff@example.test" };
        }

        if (path == "/api/v1/partners")
        {
            return CreatePartnerRequest("individual", "Unauthenticated", cpf: "52998224725");
        }

        if (path.EndsWith("/activation", StringComparison.Ordinal))
        {
            return new { expectedRevision = 1 };
        }

        if (path.StartsWith("/api/v1/users/", StringComparison.Ordinal))
        {
            return new { expectedRevision = 1, state = "active" };
        }

        if (path.EndsWith("/contacts/preview", StringComparison.Ordinal))
        {
            return new
            {
                name = "Unauthenticated preview",
                email = "unauthenticated-preview@example.test",
                expectedPartnerRevision = 1,
                accessSetup = new
                {
                    accessLevelId = Guid.NewGuid(),
                    version = 1,
                    adjustments = new[] { new { grant = LeadsCreateGrant, isGranted = true } },
                    visibleMenus = new[] { "leads" }
                }
            };
        }

        if (path.EndsWith("/contacts", StringComparison.Ordinal))
        {
            return new
            {
                name = "Unauthenticated contact",
                email = "unauthenticated-contact@example.test",
                accessSetup = new
                {
                    accessLevelId = Guid.NewGuid(),
                    version = 1,
                    adjustments = new[] { new { grant = LeadsCreateGrant, isGranted = true } },
                    visibleMenus = new[] { "leads" }
                }
            };
        }

        if (method == "PATCH" && path.Contains("/contacts/", StringComparison.Ordinal))
        {
            return new { expectedRevision = 1, name = "Unauthenticated contact update" };
        }

        return new { expectedRevision = 1, name = "Unauthenticated update" };
    }

    private static object CreateContactRequest(
        string name,
        string email,
        JustinaAccessLevelSeed accessLevel,
        object[] adjustments) => new
    {
        name,
        email,
        accessSetup = new
        {
            accessLevelId = accessLevel.DefinitionId,
            version = 1,
            adjustments,
            visibleMenus = new[] { "leads" }
        }
    };

    private static object NewAddress() => new { street = "Rua Teste, 100", city = "São Paulo", state = "SP" };

    private static JustinaAccessLevelSeed GetInitialAccessLevel(AuthApiFactory factory) =>
        factory.Services.GetRequiredService<JustinaAdministrationCatalog>().InitialAccessLevels[0];

    private static async Task<string> ReadSecurityStampAsync(
        AuthApiFactory factory,
        Guid identityUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
        var user = await userManager.FindByIdAsync(identityUserId.ToString("D"));
        Assert.NotNull(user);
        var stamp = await userManager.GetSecurityStampAsync(user);
        Assert.False(string.IsNullOrWhiteSpace(stamp));
        return stamp;
    }

    private static async Task AssertPersistedEffectiveAccessAsync(
        AuthApiFactory factory,
        Guid partnerId,
        Guid contactId,
        JustinaAccessLevelSeed accessLevel,
        string[] expectedGrants,
        string[] expectedMenus,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var assignment = await dbContext.ContactAccessAssignments.SingleAsync(
            item => item.PartnerId == partnerId && item.ContactId == contactId,
            cancellationToken);
        var revision = await dbContext.ContactAccessRevisions.SingleAsync(
            item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision,
            cancellationToken);

        Assert.Equal(accessLevel.VersionId, revision.SelectedLevelVersionId);

        var grants = await dbContext.ContactAccessRevisionGrants
            .Where(item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision)
            .Select(item => $"{item.ModuleKey}|{item.ResourceKey}|{item.ActionKey}")
            .ToArrayAsync(cancellationToken);
        Assert.Equal(expectedGrants.Order(), grants.Order());

        var menus = await dbContext.ContactAccessRevisionMenus
            .Where(item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision)
            .Select(item => item.MenuKey)
            .ToArrayAsync(cancellationToken);
        Assert.Equal(expectedMenus.Order(), menus.Order());
    }

    private static JsonElement FindAction(IEnumerable<JsonElement> actions, string actionKey) =>
        actions.Single(action => action.GetProperty("grant").GetProperty("actionKey").GetString() == actionKey);

    private static string NewValidCpf()
    {
        var firstNineDigits = Random.Shared.Next(100_000_000, 1_000_000_000)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var firstCheckDigit = CheckDigit(firstNineDigits, [10, 9, 8, 7, 6, 5, 4, 3, 2]);
        var firstTenDigits = $"{firstNineDigits}{firstCheckDigit}";
        return $"{firstTenDigits}{CheckDigit(firstTenDigits, [11, 10, 9, 8, 7, 6, 5, 4, 3, 2])}";
    }

    private static string NewValidCnpj()
    {
        var firstTwelveDigits = Random.Shared.Next(1_000_000_000, int.MaxValue)
            .ToString(System.Globalization.CultureInfo.InvariantCulture)[..9]
            + Random.Shared.Next(0, 1_000).ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
        var firstCheckDigit = CheckDigit(firstTwelveDigits, [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        var firstThirteenDigits = $"{firstTwelveDigits}{firstCheckDigit}";
        return $"{firstThirteenDigits}{CheckDigit(firstThirteenDigits, [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2])}";
    }

    private static int CheckDigit(string digits, IReadOnlyList<int> weights)
    {
        var remainder = digits.Select((digit, index) => (digit - '0') * weights[index]).Sum() % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }
}

internal static class AccessEndpointTestSupport
{
    public static async Task<string> LoginInternalAsync(
        HttpClient client,
        AppIdentityUser user,
        CancellationToken cancellationToken)
    {
        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.NotNull(csrf?.Token);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
        {
            Content = JsonContent.Create(new InternalLoginRequest(user.Email, "Correct-password-1!"))
        };
        request.Headers.Add("X-CSRF-Token", csrf!.Token);
        using var response = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await response.Content.ReadFromJsonAsync<InternalLoginResponse>(cancellationToken);
        Assert.NotNull(login?.CsrfToken);
        return login.CsrfToken;
    }

    public static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string csrf,
        object body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request, cancellationToken);
    }

    public static async Task<string?> ReadProblemTitleAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null;
    }
}
