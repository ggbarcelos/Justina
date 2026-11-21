using System.Collections;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Leads;

[Collection(AuthApiTestCollection.Name)]
public sealed class LeadFlowTests
{
    [Theory]
    [InlineData("POST", "/api/v1/leads")]
    [InlineData("GET", "/api/v1/attendances")]
    [InlineData("GET", "/api/v1/attendances/00000000-0000-0000-0000-000000000099")]
    [InlineData("POST", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/assignment")]
    [InlineData("PUT", "/api/v1/settings/assignment")]
    [InlineData("POST", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/documents")]
    [InlineData("GET", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/documents")]
    [InlineData("GET", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/documents/00000000-0000-0000-0000-000000000098/content")]
    public async Task Lead_queue_assignment_and_initial_document_routes_require_a_session(
        string method,
        string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        var csrf = method == "GET" ? null : await GetCsrfAsync(client, cancellationToken);

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { partnerId = Guid.NewGuid(), expectedVersion = 1 });
        }

        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        using var response = await client.SendAsync(request, cancellationToken);

        AssertT029Status(response, HttpStatusCode.Unauthorized, $"anonymous {method} {path}");
    }

    [Fact]
    public async Task Missing_partner_is_rejected_before_any_lead_or_attendance_row_is_written()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            var before = await LeadFlowTestSupport.CountLeadAndAttendanceRowsAsync(factory, cancellationToken);

            using var response = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/leads",
                csrf,
                new
                {
                    name = "Cliente sem vínculo",
                    contact = "+5511999999999",
                    email = $"lead-{Guid.NewGuid():N}@example.test",
                    reason = "Consulta inicial"
                },
                cancellationToken);

            AssertT029Status(response, HttpStatusCode.BadRequest, "POST /leads without partnerId");
            var after = await LeadFlowTestSupport.CountLeadAndAttendanceRowsAsync(factory, cancellationToken);
            Assert.True(
                before is not null && after is not null,
                "T028 test-first expectation: LeadEntity/AttendanceEntity must be mapped before the no-partial-row assertion can run.");
            Assert.Equal(before, after);
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_user_registers_for_a_partner_and_the_persisted_author_is_the_internal_user()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);

            using var response = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/leads",
                csrf,
                LeadFlowTestSupport.ValidLeadRequest(partnerId.Value),
                cancellationToken);

            AssertT029Status(response, HttpStatusCode.Created, "authorized internal POST /leads");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            attendanceId = document.RootElement.GetProperty("attendanceId").GetGuid();
            Assert.False(attendanceId.Value == Guid.Empty);
            Assert.True(document.RootElement.TryGetProperty("status", out _));

            var attendance = await LeadFlowTestSupport.ReadAttendanceAsync(factory, attendanceId.Value, cancellationToken);
            Assert.Equal(partnerId.Value, LeadFlowTestSupport.ReadGuid(attendance, "PartnerId"));
            Assert.Equal(user.AdminUserId, LeadFlowTestSupport.ReadGuid(attendance, "CreatedByUserId"));
            Assert.NotEqual(partnerId.Value, LeadFlowTestSupport.ReadGuid(attendance, "CreatedByUserId"));
        }
        finally
        {
            if (attendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Partner_contact_can_create_and_read_only_its_own_leads_with_active_grants()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, cancellationToken);
        var internalUser = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? otherAttendanceId = null;
        Guid? otherPartnerId = null;
        Guid? partnerAttendanceId = null;

        try
        {
            using var internalClient = factory.CreateInternalClient();
            var internalCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                internalClient,
                internalUser,
                cancellationToken);
            otherPartnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            otherAttendanceId = await LeadFlowTestSupport.RegisterLeadAsync(
                internalClient,
                internalCsrf,
                otherPartnerId.Value,
                cancellationToken);

            using var foreignCreate = await AccessEndpointTestSupport.SendJsonAsync(
                partner.Client,
                HttpMethod.Post,
                "/api/v1/leads",
                partner.CsrfToken,
                new
                {
                    partnerId = otherPartnerId.Value,
                    name = "Cliente fora do escopo",
                    contact = "+5511999999999",
                    email = $"foreign-lead-{Guid.NewGuid():N}@example.test",
                    reason = "Consulta jurídica inicial",
                    partyKind = "individual",
                    taxIdentifier = "52998224725",
                    temperature = "warm"
                },
                cancellationToken);
            AssertT029Status(foreignCreate, HttpStatusCode.NotFound, "partner cannot submit another partner scope");

            using var create = await AccessEndpointTestSupport.SendJsonAsync(
                partner.Client,
                HttpMethod.Post,
                "/api/v1/leads",
                partner.CsrfToken,
                new
                {
                    name = "Cliente de teste",
                    contact = "+5511999999999",
                    email = $"partner-lead-{Guid.NewGuid():N}@example.test",
                    reason = "Consulta jurídica inicial",
                    partyKind = "individual",
                    taxIdentifier = "52998224725",
                    temperature = "warm"
                },
                cancellationToken);
            AssertT029Status(create, HttpStatusCode.Created, "partner POST /leads derives own partner scope with active create grant");
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync(cancellationToken));
            partnerAttendanceId = body.RootElement.GetProperty("attendanceId").GetGuid();
            var partnerAttendance = await LeadFlowTestSupport.ReadAttendanceAsync(
                factory,
                partnerAttendanceId.Value,
                cancellationToken);
            Assert.Equal(partner.PartnerId, LeadFlowTestSupport.ReadGuid(partnerAttendance, "PartnerId"));
            Assert.Equal(partner.PartnerAdminUserId, LeadFlowTestSupport.ReadGuid(partnerAttendance, "CreatedByUserId"));

            using var queue = await partner.Client.GetAsync("/api/v1/attendances", cancellationToken);
            AssertT029Status(queue, HttpStatusCode.OK, "partner GET /attendances with active read grant");
            using (var queueBody = JsonDocument.Parse(await queue.Content.ReadAsStringAsync(cancellationToken)))
            {
                var items = queueBody.RootElement.GetProperty("items").EnumerateArray().ToArray();
                Assert.Contains(items, item => item.GetProperty("id").GetGuid() == partnerAttendanceId.Value);
                Assert.DoesNotContain(items, item => item.GetProperty("id").GetGuid() == otherAttendanceId.Value);
            }

            using var detail = await partner.Client.GetAsync(
                $"/api/v1/attendances/{partnerAttendanceId.Value:D}",
                cancellationToken);
            using var history = await partner.Client.GetAsync(
                $"/api/v1/attendances/{partnerAttendanceId.Value:D}/history",
                cancellationToken);
            using var foreignDetail = await partner.Client.GetAsync(
                $"/api/v1/attendances/{otherAttendanceId.Value:D}",
                cancellationToken);
            using var foreignHistory = await partner.Client.GetAsync(
                $"/api/v1/attendances/{otherAttendanceId.Value:D}/history",
                cancellationToken);
            using var foreignFilter = await partner.Client.GetAsync(
                $"/api/v1/attendances?partnerId={otherPartnerId.Value:D}",
                cancellationToken);
            AssertT029Status(detail, HttpStatusCode.OK, "partner own attendance detail");
            AssertT029Status(history, HttpStatusCode.OK, "partner own attendance history");
            AssertT029Status(foreignDetail, HttpStatusCode.NotFound, "partner foreign attendance detail");
            AssertT029Status(foreignHistory, HttpStatusCode.NotFound, "partner foreign attendance history");
            AssertT029Status(foreignFilter, HttpStatusCode.NotFound, "partner foreign partner filter");

            await LeadFlowTestSupport.RemoveContactGrantAsync(
                factory,
                partner,
                LeadFlowTestSupport.LeadCreateGrant,
                cancellationToken);
            using var createWithoutGrant = await AccessEndpointTestSupport.SendJsonAsync(
                partner.Client,
                HttpMethod.Post,
                "/api/v1/leads",
                partner.CsrfToken,
                LeadFlowTestSupport.ValidLeadRequest(partner.PartnerId),
                cancellationToken);
            AssertT029Status(
                createWithoutGrant,
                HttpStatusCode.Forbidden,
                "partner create after active grant removal",
                await createWithoutGrant.Content.ReadAsStringAsync(cancellationToken));

            await LeadFlowTestSupport.RemoveContactGrantAsync(
                factory,
                partner,
                LeadFlowTestSupport.LeadReadGrant,
                cancellationToken);
            using var readWithoutGrant = await partner.Client.GetAsync("/api/v1/attendances", cancellationToken);
            AssertT029Status(
                readWithoutGrant,
                HttpStatusCode.Forbidden,
                "partner read after active grant removal",
                await readWithoutGrant.Content.ReadAsStringAsync(cancellationToken));
        }
        finally
        {
            if (partnerAttendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, partnerAttendanceId.Value, cancellationToken);
            }

            if (otherAttendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, otherAttendanceId.Value, cancellationToken);
            }

            if (otherPartnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, otherPartnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(internalUser.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Lawyer_can_register_and_read_leads_within_the_internal_office_scope()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, user.Id, "lawyer", cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);

            using var register = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/leads",
                csrf,
                LeadFlowTestSupport.ValidLeadRequest(partnerId.Value),
                cancellationToken);
            AssertT029Status(register, HttpStatusCode.Created, "lawyer internal POST /leads");
            using var body = JsonDocument.Parse(await register.Content.ReadAsStringAsync(cancellationToken));
            attendanceId = body.RootElement.GetProperty("attendanceId").GetGuid();

            using var queue = await client.GetAsync("/api/v1/attendances", cancellationToken);
            using var detail = await client.GetAsync($"/api/v1/attendances/{attendanceId.Value:D}", cancellationToken);
            using var history = await client.GetAsync($"/api/v1/attendances/{attendanceId.Value:D}/history", cancellationToken);
            AssertT029Status(queue, HttpStatusCode.OK, "lawyer internal GET /attendances");
            AssertT029Status(detail, HttpStatusCode.OK, "lawyer internal GET /attendances/{id}");
            AssertT029Status(history, HttpStatusCode.OK, "lawyer internal GET /attendances/{id}/history");
        }
        finally
        {
            if (attendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_commercial_can_read_but_cannot_create_leads()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, user.Id, "commercial", cancellationToken);
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);

            using var create = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/leads",
                csrf,
                LeadFlowTestSupport.ValidLeadRequest(partnerId.Value),
                cancellationToken);
            using var queue = await client.GetAsync("/api/v1/attendances", cancellationToken);
            using var detail = await client.GetAsync(
                "/api/v1/attendances/00000000-0000-0000-0000-000000000099",
                cancellationToken);
            using var history = await client.GetAsync(
                "/api/v1/attendances/00000000-0000-0000-0000-000000000099/history",
                cancellationToken);

            AssertT029Status(create, HttpStatusCode.Forbidden, "commercial internal POST /leads");
            AssertT029Status(queue, HttpStatusCode.OK, "commercial internal GET /attendances");
            AssertT029Status(detail, HttpStatusCode.NotFound, "commercial internal GET missing /attendances/{id}");
            AssertT029Status(history, HttpStatusCode.NotFound, "commercial internal GET missing /attendances/{id}/history");
        }
        finally
        {
            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Lead_authorization_rechecks_the_persisted_role_after_login()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            await LeadFlowTestSupport.RemoveRoleAsync(factory, user.Id, "administrator", cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);

            using var create = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/leads",
                csrf,
                LeadFlowTestSupport.ValidLeadRequest(partnerId.Value),
                cancellationToken);
            using var queue = await client.GetAsync("/api/v1/attendances", cancellationToken);

            AssertT029Status(create, HttpStatusCode.Forbidden, "lead role revoked after login");
            AssertT029Status(queue, HttpStatusCode.Forbidden, "lead role revoked after login");
        }
        finally
        {
            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Queue_is_available_but_an_unprofiled_user_cannot_be_assigned_as_commercial()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            var assignmentPolicyVersion = await LeadFlowTestSupport.ReadAssignmentPolicyVersionAsync(
                factory,
                cancellationToken);

            using var policyResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Put,
                "/api/v1/settings/assignment",
                csrf,
                new { mode = "manual", expectedVersion = assignmentPolicyVersion },
                cancellationToken);
            AssertT029Status(policyResponse, HttpStatusCode.OK, "administrator configures manual assignment");

            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(
                client,
                csrf,
                partnerId.Value,
                cancellationToken);

            using var queueResponse = await client.GetAsync("/api/v1/attendances", cancellationToken);
            AssertT029Status(queueResponse, HttpStatusCode.OK, "GET /attendances");
            Assert.True(queueResponse.Headers.CacheControl?.NoStore == true);
            var queueBody = await queueResponse.Content.ReadAsStringAsync(cancellationToken);
            Assert.Contains(attendanceId.Value.ToString("D"), queueBody, StringComparison.OrdinalIgnoreCase);

            using var detailResponse = await client.GetAsync($"/api/v1/attendances/{attendanceId.Value:D}", cancellationToken);
            AssertT029Status(detailResponse, HttpStatusCode.OK, "GET /attendances/{id}");
            Assert.True(detailResponse.Headers.CacheControl?.NoStore == true);
            using var detail = JsonDocument.Parse(await detailResponse.Content.ReadAsStringAsync(cancellationToken));
            var expectedVersion = LeadFlowTestSupport.ReadVersion(detail.RootElement);

            var assignmentBody = new { commercialUserId = user.AdminUserId, expectedVersion };
            using var assignedResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId.Value:D}/assignment",
                csrf,
                assignmentBody,
                cancellationToken);
            AssertT029Status(assignedResponse, HttpStatusCode.Conflict, "unprofiled administrator is not an eligible commercial user");

            using var staleResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId.Value:D}/assignment",
                csrf,
                assignmentBody,
                cancellationToken);
            AssertT029Status(staleResponse, HttpStatusCode.Conflict, "unprofiled administrator remains ineligible");
        }
        finally
        {
            var preserveAppendOnlyRecords = await LeadFlowTestSupport.HasAppendOnlyReferencesAsync(
                factory,
                attendanceId,
                user.AdminUserId,
                cancellationToken);
            if (attendanceId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            if (!preserveAppendOnlyRecords)
            {
                await factory.DeleteUserAsync(user.Id, cancellationToken);
            }
        }
    }

    [Fact]
    public async Task Rotation_uses_only_active_commercial_profiles_and_only_administrators_assign_manually()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var activeCommercial = await factory.CreateUserAsync(
            emailConfirmed: true,
            cancellationToken,
            administrator: false);
        var blockedCommercial = await factory.CreateUserAsync(
            emailConfirmed: true,
            cancellationToken,
            administrator: false);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var administratorClient = factory.CreateInternalClient();
            using var activeCommercialClient = factory.CreateInternalClient();
            var administratorCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                administratorClient,
                administrator,
                cancellationToken);

            using var activeProfile = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Put,
                $"/api/v1/users/{activeCommercial.AdminUserId:D}/profiles",
                administratorCsrf,
                new { expectedRevision = 1, profiles = new[] { "commercial" } },
                cancellationToken);
            AssertT029Status(activeProfile, HttpStatusCode.OK, "administrator assigns the commercial profile");

            using var blockedProfile = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Put,
                $"/api/v1/users/{blockedCommercial.AdminUserId:D}/profiles",
                administratorCsrf,
                new { expectedRevision = 1, profiles = new[] { "commercial" } },
                cancellationToken);
            AssertT029Status(blockedProfile, HttpStatusCode.OK, "administrator assigns a second commercial profile");

            using var block = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Patch,
                $"/api/v1/users/{blockedCommercial.AdminUserId:D}",
                administratorCsrf,
                new { expectedRevision = 2, state = "blocked" },
                cancellationToken);
            AssertT029Status(block, HttpStatusCode.OK, "administrator blocks the second commercial user");

            var assignmentPolicyVersion = await LeadFlowTestSupport.ReadAssignmentPolicyVersionAsync(
                factory,
                cancellationToken);
            using var rotation = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Put,
                "/api/v1/settings/assignment",
                administratorCsrf,
                new { mode = "rotation", expectedVersion = assignmentPolicyVersion },
                cancellationToken);
            AssertT029Status(rotation, HttpStatusCode.OK, "administrator configures rotation");

            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            using var registration = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Post,
                "/api/v1/leads",
                administratorCsrf,
                LeadFlowTestSupport.ValidLeadRequest(partnerId.Value),
                cancellationToken);
            AssertT029Status(registration, HttpStatusCode.Created, "lead registration with one active commercial profile");
            using var registered = JsonDocument.Parse(await registration.Content.ReadAsStringAsync(cancellationToken));
            attendanceId = registered.RootElement.GetProperty("attendanceId").GetGuid();
            Assert.Equal(
                activeCommercial.AdminUserId,
                registered.RootElement.GetProperty("assignedTo").GetGuid());

            var expectedVersion = await LeadFlowTestSupport.ReadAttendanceVersionAsync(
                administratorClient,
                attendanceId.Value,
                cancellationToken);
            var commercialCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                activeCommercialClient,
                activeCommercial,
                cancellationToken);
            using var nonAdminAssignment = await AccessEndpointTestSupport.SendJsonAsync(
                activeCommercialClient,
                HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId.Value:D}/assignment",
                commercialCsrf,
                new { commercialUserId = activeCommercial.AdminUserId, expectedVersion },
                cancellationToken);
            AssertT029Status(nonAdminAssignment, HttpStatusCode.Forbidden, "commercial user cannot manually assign a lead");

            using var administratorAssignment = await AccessEndpointTestSupport.SendJsonAsync(
                administratorClient,
                HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId.Value:D}/assignment",
                administratorCsrf,
                new { commercialUserId = activeCommercial.AdminUserId, expectedVersion },
                cancellationToken);
            AssertT029Status(administratorAssignment, HttpStatusCode.OK, "administrator manually assigns an active commercial user");
        }
        finally
        {
            using var resetClient = factory.CreateInternalClient();
            var resetCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                resetClient,
                administrator,
                cancellationToken);
            var currentPolicyVersion = await LeadFlowTestSupport.ReadAssignmentPolicyVersionAsync(
                factory,
                cancellationToken);
            using var resetPolicy = await AccessEndpointTestSupport.SendJsonAsync(
                resetClient,
                HttpMethod.Put,
                "/api/v1/settings/assignment",
                resetCsrf,
                new { mode = "manual", expectedVersion = currentPolicyVersion },
                cancellationToken);
            AssertT029Status(resetPolicy, HttpStatusCode.OK, "test restores manual assignment mode");

            var preserveAppendOnlyRecords = await LeadFlowTestSupport.HasAppendOnlyReferencesAsync(
                factory,
                attendanceId,
                administrator.AdminUserId,
                cancellationToken);
            if (attendanceId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(blockedCommercial.Id, cancellationToken);
            await factory.DeleteUserAsync(activeCommercial.Id, cancellationToken);
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Concurrent_assignment_requests_for_an_unprofiled_user_both_return_conflict()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);
            var expectedVersion = await LeadFlowTestSupport.ReadAttendanceVersionAsync(
                client,
                attendanceId.Value,
                cancellationToken);

            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = PostAssignmentAfterStartAsync();
            var second = PostAssignmentAfterStartAsync();
            start.SetResult();
            using var firstResponse = await first;
            using var secondResponse = await second;

            AssertT029Status(
                firstResponse,
                HttpStatusCode.Conflict,
                "first concurrent assignment request for an unprofiled user");
            AssertT029Status(
                secondResponse,
                HttpStatusCode.Conflict,
                "second concurrent assignment request for an unprofiled user");

            async Task<HttpResponseMessage> PostAssignmentAfterStartAsync()
            {
                await start.Task;
                return await AccessEndpointTestSupport.SendJsonAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/v1/attendances/{attendanceId.Value:D}/assignment",
                    csrf,
                    new { commercialUserId = user.AdminUserId, expectedVersion },
                    cancellationToken);
            }
        }
        finally
        {
            var preserveAppendOnlyRecords = await LeadFlowTestSupport.HasAppendOnlyReferencesAsync(
                factory,
                attendanceId,
                user.AdminUserId,
                cancellationToken);
            if (attendanceId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            if (!preserveAppendOnlyRecords)
            {
                await factory.DeleteUserAsync(user.Id, cancellationToken);
            }
        }
    }

    [Fact]
    public async Task Manual_assignment_rechecks_commercial_profile_after_waiting_for_profile_revocation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var commercial = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, commercial.Id, "commercial", cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(
                client,
                csrf,
                partnerId.Value,
                cancellationToken);
            var expectedVersion = await LeadFlowTestSupport.ReadAttendanceVersionAsync(
                client,
                attendanceId.Value,
                cancellationToken);

            var contextOptions = LeadFlowTestSupport.CreateDatabaseOptions();
            await using var lockContext = new JustinaDbContext(contextOptions);
            await using var heldTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
            var identityUserId = await lockContext.Users.AsNoTracking()
                .Where(item => item.AdminUserId == commercial.AdminUserId)
                .Select(item => item.Id)
                .SingleAsync(cancellationToken);
            var lockedIdentityUserId = await lockContext.Database.SqlQuery<Guid>($"""
                    SELECT "Id" AS "Value"
                    FROM justina.identity_users
                    WHERE "Id" = {identityUserId}
                    FOR UPDATE
                    """)
                .SingleAsync(cancellationToken);
            Assert.Equal(identityUserId, lockedIdentityUserId);

            var assignmentTask = AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId.Value:D}/assignment",
                csrf,
                new { commercialUserId = commercial.AdminUserId, expectedVersion },
                cancellationToken);
            await LeadFlowTestSupport.WaitForIdentityUserLockWaitAsync(contextOptions, cancellationToken);

            var commercialRoleId = await lockContext.Roles.AsNoTracking()
                .Where(item => item.NormalizedName == "COMMERCIAL")
                .Select(item => item.Id)
                .SingleAsync(cancellationToken);
            await lockContext.Database.ExecuteSqlAsync($"""
                DELETE FROM justina.identity_user_roles
                WHERE "UserId" = {identityUserId} AND "RoleId" = {commercialRoleId}
                """, cancellationToken);
            await heldTransaction.CommitAsync(cancellationToken);

            using var response = await assignmentTask;
            AssertT029Status(response, HttpStatusCode.Conflict, "manual assignment after concurrent commercial-profile revocation");
            var persistedAttendance = await LeadFlowTestSupport.ReadAttendanceAsync(
                factory,
                attendanceId.Value,
                cancellationToken);
            Assert.Null(LeadFlowTestSupport.ReadNullableGuid(persistedAttendance, "AssignedToUserId"));
        }
        finally
        {
            var preserveAppendOnlyRecords = await LeadFlowTestSupport.HasAppendOnlyReferencesAsync(
                factory,
                attendanceId,
                administrator.AdminUserId,
                cancellationToken);
            if (attendanceId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(commercial.Id, cancellationToken);
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Rotation_registration_rechecks_active_state_after_waiting_for_state_revocation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var commercial = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, commercial.Id, "commercial", cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);
            var policyVersion = await LeadFlowTestSupport.ReadAssignmentPolicyVersionAsync(factory, cancellationToken);
            using (var policyResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Put,
                "/api/v1/settings/assignment",
                csrf,
                new { mode = "rotation", expectedVersion = policyVersion },
                cancellationToken))
            {
                AssertT029Status(policyResponse, HttpStatusCode.OK, "administrator configures rotation for the race test");
            }

            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            var contextOptions = LeadFlowTestSupport.CreateDatabaseOptions();
            await using var lockContext = new JustinaDbContext(contextOptions);
            await using var heldTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
            var identityUserId = await lockContext.Users.AsNoTracking()
                .Where(item => item.AdminUserId == commercial.AdminUserId)
                .Select(item => item.Id)
                .SingleAsync(cancellationToken);
            var lockedIdentityUserId = await lockContext.Database.SqlQuery<Guid>($"""
                    SELECT "Id" AS "Value"
                    FROM justina.identity_users
                    WHERE "Id" = {identityUserId}
                    FOR UPDATE
                    """)
                .SingleAsync(cancellationToken);
            Assert.Equal(identityUserId, lockedIdentityUserId);

            var registrationTask = AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/leads",
                csrf,
                LeadFlowTestSupport.ValidLeadRequest(partnerId.Value),
                cancellationToken);
            await LeadFlowTestSupport.WaitForIdentityUserLockWaitAsync(contextOptions, cancellationToken);

            await lockContext.Database.ExecuteSqlAsync($"""
                UPDATE justina.admin_users
                SET state = 'blocked', revision = revision + 1
                WHERE id = {commercial.AdminUserId}
                """, cancellationToken);
            await heldTransaction.CommitAsync(cancellationToken);

            using var response = await registrationTask;
            AssertT029Status(response, HttpStatusCode.Created, "rotation registration after concurrent commercial-state revocation");
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            attendanceId = body.RootElement.GetProperty("attendanceId").GetGuid();
            Assert.True(body.RootElement.GetProperty("assignedTo").ValueKind == JsonValueKind.Null);
            Assert.Equal(AttendanceStates.AwaitingAssignment, body.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            using (var resetClient = factory.CreateInternalClient())
            {
                var resetCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                    resetClient,
                    administrator,
                    cancellationToken);
                var currentPolicyVersion = await LeadFlowTestSupport.ReadAssignmentPolicyVersionAsync(
                    factory,
                    cancellationToken);
                using var resetPolicy = await AccessEndpointTestSupport.SendJsonAsync(
                    resetClient,
                    HttpMethod.Put,
                    "/api/v1/settings/assignment",
                    resetCsrf,
                    new { mode = "manual", expectedVersion = currentPolicyVersion },
                    cancellationToken);
                AssertT029Status(resetPolicy, HttpStatusCode.OK, "test restores manual assignment mode");
            }

            var preserveAppendOnlyRecords = await LeadFlowTestSupport.HasAppendOnlyReferencesAsync(
                factory,
                attendanceId,
                administrator.AdminUserId,
                cancellationToken);
            if (attendanceId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(commercial.Id, cancellationToken);
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Rotation_registration_does_not_assign_a_newly_eligible_user_without_locking_them()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var initialCommercial = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        var newlyEligibleCommercial = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, initialCommercial.Id, "commercial", cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, administrator, cancellationToken);
            var policyVersion = await LeadFlowTestSupport.ReadAssignmentPolicyVersionAsync(factory, cancellationToken);
            using (var policyResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Put,
                "/api/v1/settings/assignment",
                csrf,
                new { mode = "rotation", expectedVersion = policyVersion },
                cancellationToken))
            {
                AssertT029Status(policyResponse, HttpStatusCode.OK, "administrator configures rotation for eligibility-race test");
            }

            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            var contextOptions = LeadFlowTestSupport.CreateDatabaseOptions();
            await using var lockContext = new JustinaDbContext(contextOptions);
            await using var heldTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
            var initialIdentityId = await lockContext.Users.AsNoTracking()
                .Where(item => item.AdminUserId == initialCommercial.AdminUserId)
                .Select(item => item.Id)
                .SingleAsync(cancellationToken);
            var newlyEligibleIdentityId = await lockContext.Users.AsNoTracking()
                .Where(item => item.AdminUserId == newlyEligibleCommercial.AdminUserId)
                .Select(item => item.Id)
                .SingleAsync(cancellationToken);
            var lockedIdentityUserId = await lockContext.Database.SqlQuery<Guid>($"""
                    SELECT "Id" AS "Value"
                    FROM justina.identity_users
                    WHERE "Id" = {initialIdentityId}
                    FOR UPDATE
                    """)
                .SingleAsync(cancellationToken);
            Assert.Equal(initialIdentityId, lockedIdentityUserId);

            var registrationTask = AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                "/api/v1/leads",
                csrf,
                LeadFlowTestSupport.ValidLeadRequest(partnerId.Value),
                cancellationToken);
            await LeadFlowTestSupport.WaitForIdentityUserLockWaitAsync(contextOptions, cancellationToken);

            var commercialRoleId = await lockContext.Roles.AsNoTracking()
                .Where(item => item.NormalizedName == "COMMERCIAL")
                .Select(item => item.Id)
                .SingleAsync(cancellationToken);
            await lockContext.Database.ExecuteSqlAsync($"""
                DELETE FROM justina.identity_user_roles
                WHERE "UserId" = {initialIdentityId} AND "RoleId" = {commercialRoleId}
                """, cancellationToken);
            await lockContext.Database.ExecuteSqlAsync($"""
                INSERT INTO justina.identity_user_roles ("UserId", "RoleId")
                VALUES ({newlyEligibleIdentityId}, {commercialRoleId})
                """, cancellationToken);
            await heldTransaction.CommitAsync(cancellationToken);

            using var response = await registrationTask;
            AssertT029Status(response, HttpStatusCode.Created, "rotation registration after candidate-set change");
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            attendanceId = body.RootElement.GetProperty("attendanceId").GetGuid();
            Assert.True(
                body.RootElement.GetProperty("assignedTo").ValueKind == JsonValueKind.Null,
                "A newly eligible user who was not in the locked candidate set must wait until the next rotation.");
            Assert.Equal(AttendanceStates.AwaitingAssignment, body.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            using (var resetClient = factory.CreateInternalClient())
            {
                var resetCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                    resetClient,
                    administrator,
                    cancellationToken);
                var currentPolicyVersion = await LeadFlowTestSupport.ReadAssignmentPolicyVersionAsync(
                    factory,
                    cancellationToken);
                using var resetPolicy = await AccessEndpointTestSupport.SendJsonAsync(
                    resetClient,
                    HttpMethod.Put,
                    "/api/v1/settings/assignment",
                    resetCsrf,
                    new { mode = "manual", expectedVersion = currentPolicyVersion },
                    cancellationToken);
                AssertT029Status(resetPolicy, HttpStatusCode.OK, "test restores manual assignment mode");
            }

            var preserveAppendOnlyRecords = await LeadFlowTestSupport.HasAppendOnlyReferencesAsync(
                factory,
                attendanceId,
                administrator.AdminUserId,
                cancellationToken);
            if (attendanceId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null && !preserveAppendOnlyRecords)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(newlyEligibleCommercial.Id, cancellationToken);
            await factory.DeleteUserAsync(initialCommercial.Id, cancellationToken);
            await factory.DeleteUserAsync(administrator.Id, cancellationToken);
        }
    }

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var response = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(response?.Token));
        return response!.Token;
    }

    private static void AssertT029Status(
        HttpResponseMessage response,
        HttpStatusCode expected,
        string operation,
        string? responseBody = null)
    {
        Assert.True(
            response.StatusCode == expected,
            $"T029 contract: {operation} expected {(int)expected}, observed {(int)response.StatusCode}. Response body: {responseBody ?? "(not captured)"}. A 404 identifies the expected tests-first missing route; a 5xx indicates a route/fixture failure.");
    }
}

internal static class LeadFlowTestSupport
{
    private const string DatabaseRequirement =
        "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run lead route tests.";
    private static readonly Assembly ApiAssembly = typeof(JustinaDbContext).Assembly;
    public static readonly PermissionGrant LeadCreateGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        JustinaAdministrationCatalog.ActionKeys.CreateLead);
    public static readonly PermissionGrant LeadReadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        JustinaAdministrationCatalog.ActionKeys.ReadLead);
    public static readonly PermissionGrant DocumentUploadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Documents,
        JustinaAdministrationCatalog.ResourceKeys.Document,
        JustinaAdministrationCatalog.ActionKeys.UploadDocument);
    public static readonly PermissionGrant DocumentReadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Documents,
        JustinaAdministrationCatalog.ResourceKeys.Document,
        JustinaAdministrationCatalog.ActionKeys.ReadDocument);

    public static async Task RequireDatabaseAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        Assert.SkipWhen(!factory.HasDatabase, DatabaseRequirement);
        await factory.MigrateAsync(cancellationToken);
    }

    public static async Task<long> ReadAssignmentPolicyVersionAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var version = await dbContext.AssignmentPolicies.AsNoTracking()
            .Where(policy => policy.Id == AssignmentPolicyEntity.GlobalId)
            .Select(policy => (long?)policy.Revision)
            .SingleOrDefaultAsync(cancellationToken);
        Assert.True(version is not null, "The persisted global assignment policy must exist before it can be configured.");
        return version!.Value;
    }

    public static async Task<PartnerApiTestAccount> CreatePartnerAccountAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var actorAdminUserId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var email = $"t029-partner-{Guid.NewGuid():N}@example.test";
        var grants = new[] { LeadCreateGrant, LeadReadGrant, DocumentUploadGrant, DocumentReadGrant };
        var now = DateTimeOffset.UtcNow;
        AppIdentityUser user;
        Guid partnerAdminUserId;
        string csrfToken;
        HttpClient client;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            var dbContext = services.GetRequiredService<JustinaDbContext>();
            var catalog = services.GetRequiredService<JustinaAdministrationCatalog>();
            var administration = services.GetRequiredService<AdministrationService>();
            dbContext.AdminUsers.Add(new AdminUserEntity(
                actorAdminUserId,
                AdministrativeAudiences.Internal,
                "active",
                partnerContactId: null,
                revision: 1,
                createdAt: now,
                updatedAt: now));
            await dbContext.SaveChangesAsync(cancellationToken);

            await administration.RegisterIndividualPartnerAsync(
                partnerId,
                "T029 Partner Test",
                CreateValidCpf(),
                new PartnerAddress("Rua Teste, 100", "São Paulo", "SP"),
                PartnerScope.Create(grants),
                cancellationToken);
            var initialLevel = catalog.InitialAccessLevels[0];
            await administration.AddContactAsync(
                partnerId,
                contactId,
                "T029 Partner Contact",
                email,
                new ContactAccessSetup(
                    initialLevel.DefinitionId,
                    version: 1,
                    grants.Select(grant => new PermissionAdjustment(grant, isGranted: true)),
                    [JustinaAdministrationCatalog.MenuKeys.Leads, JustinaAdministrationCatalog.MenuKeys.Documents]),
                actorAdminUserId,
                cancellationToken);

            var identityAdapter = services.GetRequiredService<HostIdentityAdapter>();
            var identityAccount = await identityAdapter.EnsurePartnerAccountAsync(
                partnerId,
                contactId,
                email.ToUpperInvariant(),
                cancellationToken);
            partnerAdminUserId = identityAccount.AdminUserId;
            var userManager = services.GetRequiredService<UserManager<AppIdentityUser>>();
            user = await userManager.FindByIdAsync(identityAccount.IdentityUserId.ToString("D"))
                ?? throw new InvalidOperationException("The T029 partner test identity was not provisioned.");
            user.EmailConfirmed = true;
            var update = await userManager.UpdateAsync(user);
            Assert.True(update.Succeeded, string.Join(", ", update.Errors.Select(error => error.Code)));

            var partnerIdentity = await identityAdapter.ReadActivePartnerIdentityAsync(user, partnerId, cancellationToken);
            Assert.NotNull(partnerIdentity);
            var session = new AuthSession(
                sessionId,
                user.Id,
                IdentityAudiences.Partner,
                now,
                now.AddHours(8),
                partnerId);
            dbContext.AuthSessions.Add(session);
            await dbContext.SaveChangesAsync(cancellationToken);

            var claims = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
                new Claim(ClaimTypes.Name, email),
                new Claim(ClaimTypes.Email, email),
                new Claim(JustinaSessionClaims.SessionId, sessionId.ToString("D")),
                new Claim(JustinaSessionClaims.Audience, IdentityAudiences.Partner),
                new Claim(JustinaSessionClaims.SecurityStamp, user.SecurityStamp!),
                new Claim(JustinaSessionClaims.PermissionsVersion, partnerIdentity.PermissionsVersion)
            ], JustinaAuthenticationSchemes.PartnerCookie));
            var ticketContext = new DefaultHttpContext { RequestServices = services };
            ticketContext.Features.Set(new PublicRequestContext(
                PublicAudience.Partner,
                new Uri("https://partner.justina.test")));
            await ticketContext.SignInAsync(
                JustinaAuthenticationSchemes.PartnerCookie,
                claims,
                new AuthenticationProperties { ExpiresUtc = session.ExpiresAt });
            var setCookieHeaders = ticketContext.Response.Headers["Set-Cookie"].ToArray();
            Assert.Single(setCookieHeaders);
            var cookiePair = setCookieHeaders[0]!.Split(';')[0];

            client = factory.CreateAudienceClient(PublicAudience.Partner);
            client.DefaultRequestHeaders.Add("Cookie", cookiePair);
            using var csrfResponse = await client.GetAsync("/api/v1/auth/csrf", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, csrfResponse.StatusCode);
            var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>(cancellationToken);
            Assert.NotNull(csrf?.Token);
            csrfToken = csrf.Token;
        }

        return new PartnerApiTestAccount(
            factory,
            client,
            partnerId,
            contactId,
            actorAdminUserId,
            partnerAdminUserId,
            sessionId,
            user.Id,
            csrfToken);
    }

    public static async Task RemoveContactGrantAsync(
        JustinaWebApplicationFactory factory,
        PartnerApiTestAccount account,
        PermissionGrant grant,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var contact = await dbContext.PartnerContacts.AsNoTracking().SingleAsync(
            item => item.Id == account.ContactId,
            cancellationToken);
        var assignment = await dbContext.ContactAccessAssignments.AsNoTracking().SingleAsync(
            item => item.ContactId == account.ContactId,
            cancellationToken);
        var currentRevision = await dbContext.ContactAccessRevisions.AsNoTracking().SingleAsync(
            item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision,
            cancellationToken);
        var selectedLevel = await dbContext.AccessLevelVersions.AsNoTracking().SingleAsync(
            item => item.Id == currentRevision.SelectedLevelVersionId,
            cancellationToken);
        var configuredGrants = await dbContext.ContactAccessRevisionGrants.AsNoTracking()
            .Where(item => item.AssignmentId == assignment.Id
                && item.Revision == assignment.Revision)
            .Select(item => new PermissionGrant(item.ModuleKey, item.ResourceKey, item.ActionKey))
            .ToArrayAsync(cancellationToken);
        Assert.Contains(grant, configuredGrants);
        var visibleMenus = await dbContext.ContactAccessRevisionMenus.AsNoTracking()
            .Where(item => item.AssignmentId == assignment.Id && item.Revision == assignment.Revision)
            .Select(item => item.MenuKey)
            .ToArrayAsync(cancellationToken);
        var administration = scope.ServiceProvider.GetRequiredService<AdministrationService>();
        await administration.ConfigureContactAccessAsync(
            account.PartnerId,
            account.ContactId,
            contact.AccessRevision,
            assignment.Revision,
            new ContactAccessSetup(
                selectedLevel.DefinitionId,
                selectedLevel.Version,
                [new PermissionAdjustment(grant, isGranted: false)],
                visibleMenus),
            account.ActorAdminUserId,
            cancellationToken);
        await account.RefreshPartnerSessionAsync(cancellationToken);
    }

    public static async Task DeletePartnerAccountAsync(
        JustinaWebApplicationFactory factory,
        PartnerApiTestAccount account,
        CancellationToken cancellationToken)
    {
        await factory.DeleteUserAsync(account.IdentityUserId, cancellationToken);
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        // Keep partner/contact records with their immutable access-history rows. The
        // identity and partner-scope grants are removed, so this unique test account
        // cannot authenticate or act while its audit trail remains intact.
        dbContext.PartnerScopeGrants.RemoveRange(await dbContext.PartnerScopeGrants
            .Where(item => item.PartnerId == account.PartnerId).ToListAsync(cancellationToken));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string CreateValidCpf()
    {
        var firstNineDigits = Random.Shared.Next(100_000_000, 1_000_000_000)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var firstCheckDigit = CheckDigit(firstNineDigits, [10, 9, 8, 7, 6, 5, 4, 3, 2]);
        var firstTenDigits = $"{firstNineDigits}{firstCheckDigit}";
        return $"{firstTenDigits}{CheckDigit(firstTenDigits, [11, 10, 9, 8, 7, 6, 5, 4, 3, 2])}";
    }

    private static string CreateValidCnpj()
    {
        var firstTwelveDigits = Random.Shared.NextInt64(100_000_000_000L, 1_000_000_000_000L)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var firstCheckDigit = CheckDigit(firstTwelveDigits, [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        var firstThirteenDigits = $"{firstTwelveDigits}{firstCheckDigit}";
        return $"{firstThirteenDigits}{CheckDigit(firstThirteenDigits, [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2])}";
    }

    private static int CheckDigit(string digits, IReadOnlyList<int> weights)
    {
        var remainder = digits.Select((digit, index) => (digit - '0') * weights[index]).Sum() % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }

    public static async Task AssignRoleAsync(
        JustinaWebApplicationFactory factory,
        Guid userId,
        string roleName,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            var createdRole = await roleManager.CreateAsync(new IdentityRole<Guid>(roleName));
            Assert.True(createdRole.Succeeded, string.Join(", ", createdRole.Errors.Select(error => error.Code)));
        }

        var user = await userManager.FindByIdAsync(userId.ToString("D"));
        Assert.NotNull(user);
        var assignedRole = await userManager.AddToRoleAsync(user, roleName);
        Assert.True(assignedRole.Succeeded, string.Join(", ", assignedRole.Errors.Select(error => error.Code)));
    }

    public static async Task RemoveRoleAsync(
        JustinaWebApplicationFactory factory,
        Guid userId,
        string roleName,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
        var user = await userManager.FindByIdAsync(userId.ToString("D"));
        Assert.NotNull(user);
        var removedRole = await userManager.RemoveFromRoleAsync(user, roleName);
        Assert.True(removedRole.Succeeded, string.Join(", ", removedRole.Errors.Select(error => error.Code)));
    }

    public static DbContextOptions<JustinaDbContext> CreateDatabaseOptions() =>
        new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES")!)
            .Options;

    public static async Task WaitForIdentityUserLockWaitAsync(
        DbContextOptions<JustinaDbContext> contextOptions,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            await using var dbContext = new JustinaDbContext(contextOptions);
            var waitingCount = await dbContext.Database.SqlQuery<long>($"""
                    SELECT COUNT(*)::bigint AS "Value"
                    FROM pg_stat_activity
                    WHERE datname = current_database()
                        AND pid <> pg_backend_pid()
                        AND wait_event_type = 'Lock'
                        AND query ILIKE '%justina.identity_users%'
                    """)
                .SingleAsync(cancellationToken);
            if (waitingCount > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
        }

        throw new TimeoutException("Expected the assignment request to wait for an identity_users row lock.");
    }

    public static object ValidLeadRequest(Guid partnerId) => new
    {
        partnerId,
        name = "Cliente de teste",
        contact = "+5511999999999",
        email = $"lead-{Guid.NewGuid():N}@example.test",
        reason = "Consulta jurídica inicial",
        partyKind = "individual",
        taxIdentifier = CreateValidCpf(),
        temperature = "warm"
    };

    public static async Task<Guid> CreatePartnerAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var partnerId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        dbContext.Partners.Add(new PartnerEntity(
            partnerId,
            "company",
            $"Lead Test Partner {partnerId:N}",
            cpf: null,
            cnpj: CreateValidCnpj(),
            street: "Rua Teste, 100",
            city: "São Paulo",
            state: "SP",
            status: "active",
            accessRevision: 1,
            createdAt: now,
            updatedAt: now));
        dbContext.PartnerScopeGrants.Add(new PartnerScopeGrantEntity(partnerId, "leads", "lead", "create"));
        await dbContext.SaveChangesAsync(cancellationToken);
        return partnerId;
    }

    public static async Task DeletePartnerAsync(
        JustinaWebApplicationFactory factory,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var grants = await dbContext.PartnerScopeGrants
            .Where(grant => grant.PartnerId == partnerId)
            .ToListAsync(cancellationToken);
        dbContext.PartnerScopeGrants.RemoveRange(grants);
        var partner = await dbContext.Partners.SingleOrDefaultAsync(item => item.Id == partnerId, cancellationToken);
        if (partner is not null)
        {
            dbContext.Partners.Remove(partner);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public static async Task<Guid> RegisterLeadAsync(
        HttpClient client,
        string csrf,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Post,
            "/api/v1/leads",
            csrf,
            ValidLeadRequest(partnerId),
            cancellationToken);
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"T029 test-first expectation: valid lead registration returns 201; observed {(int)response.StatusCode}. A 404 is the expected missing-route baseline.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.GetProperty("attendanceId").GetGuid();
    }

    public static async Task<object> ReadAttendanceAsync(
        JustinaWebApplicationFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var attendanceType = RequireEntityType(dbContext, "AttendanceEntity");
        var set = CreateSet(dbContext, attendanceType);
        var attendance = ((IEnumerable)set).Cast<object>().SingleOrDefault(entity =>
            ReadGuid(entity, "Id") == attendanceId);
        Assert.True(
            attendance is not null,
            $"T028 test-first expectation: attendance {attendanceId:D} must be persisted after 201.");
        return attendance!;
    }

    public static async Task<int?> CountLeadAndAttendanceRowsAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var types = dbContext.Model.GetEntityTypes()
            .Where(entity => entity.ClrType.Name is "LeadEntity" or "AttendanceEntity")
            .ToArray();
        if (types.Length == 0)
        {
            return null;
        }

        return types.Sum(entity => ((IEnumerable)CreateSet(dbContext, entity)).Cast<object>().Count());
    }

    public static Guid ReadGuid(object entity, string propertyName)
    {
        var property = entity.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(
            property is not null,
            $"T028 test-first expectation: {entity.GetType().Name}.{propertyName} must be public for a persisted domain record.");
        return Assert.IsType<Guid>(property!.GetValue(entity));
    }

    public static Guid? ReadNullableGuid(object entity, string propertyName)
    {
        var property = entity.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(
            property is not null,
            $"T028 test-first expectation: {entity.GetType().Name}.{propertyName} must be public for a persisted domain record.");
        return (Guid?)property!.GetValue(entity);
    }

    public static long ReadVersion(JsonElement response)
    {
        foreach (var propertyName in new[] { "version", "revision" })
        {
            if (response.TryGetProperty(propertyName, out var value) && value.TryGetInt64(out var version))
            {
                return version;
            }
        }

        throw new Xunit.Sdk.XunitException(
            "T029 detail response must expose the concurrency version as version or revision.");
    }

    public static async Task<long> ReadAttendanceVersionAsync(
        HttpClient client,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync($"/api/v1/attendances/{attendanceId:D}", cancellationToken);
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"T029 test-first expectation: attendance detail returns 200; observed {(int)response.StatusCode}.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ReadVersion(document.RootElement);
    }

    public static async Task DeleteLeadRecordsAsync(
        JustinaWebApplicationFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        // The T028 schema owns these rows; cleanup is best-effort so a baseline
        // with no such tables remains a reported missing-schema case, not a
        // replacement failure for the behavior under test.
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var leadId = await dbContext.Attendances.AsNoTracking()
            .Where(item => item.Id == attendanceId)
            .Select(item => (Guid?)item.LeadId)
            .SingleOrDefaultAsync(cancellationToken);
        var attendanceEventIds = dbContext.AttendanceEvents.Where(item => item.AttendanceId == attendanceId)
            .Select(item => item.Id);
        await dbContext.MeetingEmailDeliveries.Where(item => attendanceEventIds.Contains(item.AttendanceEventId))
            .ExecuteDeleteAsync(cancellationToken);
        var meetings = dbContext.Meetings.Where(m => m.AttendanceId == attendanceId).Select(m => m.Id);
        var revisions = dbContext.MeetingRevisions.Where(r => meetings.Contains(r.MeetingId)).Select(r => r.Id);
        await dbContext.MeetingReservations.Where(r => meetings.Contains(r.MeetingId)).ExecuteDeleteAsync(cancellationToken);
        await dbContext.SchedulingOperations.Where(o => o.AttendanceId == attendanceId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.MeetingParticipants.Where(p => revisions.Contains(p.MeetingRevisionId)).ExecuteDeleteAsync(cancellationToken);
        await dbContext.MeetingRevisions.Where(r => meetings.Contains(r.MeetingId)).ExecuteDeleteAsync(cancellationToken);
        await dbContext.Meetings.Where(m => m.AttendanceId == attendanceId).ExecuteDeleteAsync(cancellationToken);
        var pending = dbContext.Model.GetEntityTypes()
            .Where(type => type.ClrType.Name is "DocumentEntity" or "LeadEntity" or "AttendanceEntity")
            .ToList();
        var orderedForDelete = new List<IEntityType>();
        while (pending.Count > 0)
        {
            var next = pending.FirstOrDefault(candidate => !pending.Any(other =>
                other != candidate
                && other.GetForeignKeys().Any(foreignKey => foreignKey.PrincipalEntityType == candidate)))
                ?? pending[0];
            orderedForDelete.Add(next);
            pending.Remove(next);
        }

        foreach (var entityType in orderedForDelete)
        {
            var propertyName = entityType.ClrType.Name == "DocumentEntity"
                ? "AttendanceId"
                : "Id";
            var entityId = entityType.ClrType.Name == "LeadEntity" ? leadId : attendanceId;
            if (entityId is not null && entityType.FindProperty(propertyName) is not null)
            {
                await DeleteByPropertyAsync(dbContext, entityType.ClrType, propertyName, entityId.Value, cancellationToken);
            }
        }
    }

    public static async Task<bool> HasAppendOnlyReferencesAsync(
        JustinaWebApplicationFactory factory,
        Guid? attendanceId,
        Guid adminUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        if (await dbContext.AssignmentPolicies.AnyAsync(
                policy => policy.UpdatedByUserId == adminUserId || policy.CursorUserId == adminUserId,
                cancellationToken))
        {
            return true;
        }

        var hasAttendanceEvents = attendanceId is Guid id
            && await dbContext.AssignmentEvents.AnyAsync(item => item.AttendanceId == id, cancellationToken);
        if (hasAttendanceEvents)
        {
            return true;
        }

        return await dbContext.AssignmentEvents.AnyAsync(
            item => item.ActorUserId == adminUserId
                || item.PreviousUserId == adminUserId
                || item.AssignedUserId == adminUserId,
            cancellationToken);
    }

    private static IEntityType RequireEntityType(JustinaDbContext context, string simpleName)
    {
        var entity = context.Model.GetEntityTypes().SingleOrDefault(type => type.ClrType.Name == simpleName);
        Assert.True(
            entity is not null,
            $"Expected T028 EF entity {simpleName}; null is the known tests-first baseline before its migration is added.");
        return entity!;
    }

    private static object CreateSet(JustinaDbContext dbContext, IEntityType entityType)
    {
        var method = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(candidate => candidate.Name == "Set"
                && candidate.IsGenericMethodDefinition
                && candidate.GetParameters().Length == 0);
        return method.MakeGenericMethod(entityType.ClrType).Invoke(dbContext, null)!;
    }

    private static async Task DeleteByPropertyAsync(
        DbContext dbContext,
        Type entityClrType,
        string propertyName,
        Guid id,
        CancellationToken cancellationToken)
    {
        var setMethod = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(candidate => candidate.Name == "Set"
                && candidate.IsGenericMethodDefinition
                && candidate.GetParameters().Length == 0)
            .MakeGenericMethod(entityClrType);
        var query = (IQueryable)setMethod.Invoke(dbContext, null)!;
        var parameter = System.Linq.Expressions.Expression.Parameter(entityClrType, "entity");
        var idProperty = System.Linq.Expressions.Expression.Property(parameter, propertyName);
        System.Linq.Expressions.Expression idConstant = idProperty.Type == typeof(Guid?)
            ? System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Constant(id), typeof(Guid?))
            : System.Linq.Expressions.Expression.Constant(id, idProperty.Type);
        var predicate = System.Linq.Expressions.Expression.Lambda(
            System.Linq.Expressions.Expression.Equal(idProperty, idConstant),
            parameter);
        var where = typeof(Queryable).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(candidate => candidate.Name == "Where"
                && candidate.IsGenericMethodDefinition
                && candidate.GetParameters().Length == 2
                && candidate.GetParameters()[1].ParameterType.IsGenericType
                && candidate.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(System.Linq.Expressions.Expression<>)
                && candidate.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(entityClrType);
        var filtered = (IQueryable)where.Invoke(null, [query, predicate])!;
        var executeDelete = typeof(EntityFrameworkQueryableExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(candidate => candidate.Name == "ExecuteDeleteAsync"
                && candidate.IsGenericMethodDefinition
                && candidate.GetParameters().Length == 2)
            .MakeGenericMethod(entityClrType);
        var operation = (Task<int>)executeDelete.Invoke(null, [filtered, cancellationToken])!;
        await operation;
    }
}

internal sealed class PartnerApiTestAccount(
    JustinaWebApplicationFactory factory,
    HttpClient client,
    Guid partnerId,
    Guid contactId,
    Guid actorAdminUserId,
    Guid partnerAdminUserId,
    Guid sessionId,
    Guid identityUserId,
    string csrfToken) : IAsyncDisposable
{
    public HttpClient Client { get; } = client;
    public Guid PartnerId { get; } = partnerId;
    public Guid ContactId { get; } = contactId;
    public Guid ActorAdminUserId { get; } = actorAdminUserId;
    public Guid PartnerAdminUserId { get; } = partnerAdminUserId;
    public Guid SessionId { get; private set; } = sessionId;
    public Guid IdentityUserId { get; } = identityUserId;
    public string CsrfToken { get; private set; } = csrfToken;

    public async Task RefreshPartnerSessionAsync(CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var dbContext = services.GetRequiredService<JustinaDbContext>();
        var identityUser = await dbContext.Users.SingleAsync(item => item.Id == IdentityUserId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var previousSession = await dbContext.AuthSessions.SingleAsync(
            item => item.Id == SessionId,
            cancellationToken);
        previousSession.Revoke(now);

        var newSessionId = Guid.NewGuid();
        var newSession = new AuthSession(
            newSessionId,
            IdentityUserId,
            IdentityAudiences.Partner,
            now,
            now.AddHours(8),
            PartnerId);
        dbContext.AuthSessions.Add(newSession);
        await dbContext.SaveChangesAsync(cancellationToken);

        var identityAdapter = services.GetRequiredService<HostIdentityAdapter>();
        var partnerIdentity = await identityAdapter.ReadActivePartnerIdentityAsync(
            identityUser,
            PartnerId,
            cancellationToken);
        Assert.NotNull(partnerIdentity);
        var claims = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, identityUser.Id.ToString("D")),
            new Claim(ClaimTypes.Name, identityUser.Email ?? string.Empty),
            new Claim(ClaimTypes.Email, identityUser.Email ?? string.Empty),
            new Claim(JustinaSessionClaims.SessionId, newSessionId.ToString("D")),
            new Claim(JustinaSessionClaims.Audience, IdentityAudiences.Partner),
            new Claim(JustinaSessionClaims.SecurityStamp, identityUser.SecurityStamp ?? string.Empty),
            new Claim(JustinaSessionClaims.PermissionsVersion, partnerIdentity.PermissionsVersion)
        ], JustinaAuthenticationSchemes.PartnerCookie));
        var ticketContext = new DefaultHttpContext { RequestServices = services };
        ticketContext.Features.Set(new PublicRequestContext(
            PublicAudience.Partner,
            new Uri("https://partner.justina.test")));
        await ticketContext.SignInAsync(
            JustinaAuthenticationSchemes.PartnerCookie,
            claims,
            new AuthenticationProperties { ExpiresUtc = newSession.ExpiresAt });
        var setCookieHeaders = ticketContext.Response.Headers["Set-Cookie"].ToArray();
        Assert.Single(setCookieHeaders);
        Client.DefaultRequestHeaders.Remove("Cookie");
        Client.DefaultRequestHeaders.Add("Cookie", setCookieHeaders[0]!.Split(';')[0]);

        using var csrfResponse = await Client.GetAsync("/api/v1/auth/csrf", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, csrfResponse.StatusCode);
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>(cancellationToken);
        Assert.NotNull(csrf?.Token);

        SessionId = newSessionId;
        CsrfToken = csrf.Token;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await LeadFlowTestSupport.DeletePartnerAccountAsync(factory, this, CancellationToken.None);
    }
}
