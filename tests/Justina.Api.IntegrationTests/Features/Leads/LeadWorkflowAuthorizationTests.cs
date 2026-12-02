using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.TestHost;

namespace Justina.Api.IntegrationTests.Features.Leads;

[Collection(AuthApiTestCollection.Name)]
public sealed class LeadWorkflowAuthorizationTests
{
    [Theory]
    [InlineData("PUT", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/lead")]
    [InlineData("DELETE", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/lead")]
    [InlineData("PUT", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/commercial-follow-up")]
    [InlineData("POST", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/meeting-request")]
    [InlineData("GET", "/api/v1/meeting-requests")]
    [InlineData("PUT", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/meeting-request/forward")]
    [InlineData("PUT", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/meeting-request/schedule")]
    public async Task Workflow_routes_reject_anonymous_requests(string method, string path)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET")
        {
            using var csrf = await client.GetFromJsonAsync<JsonDocument>("/api/v1/auth/csrf", ct);
            request.Headers.Add("X-CSRF-Token", csrf!.RootElement.GetProperty("token").GetString());
        }
        if (method is "PUT" or "POST") request.Content = JsonContent.Create(new { expectedVersion = 1 });
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Partner_edits_are_versioned_and_cannot_cross_partner_scope()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        await using var other = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, ct);
        var commercial = await factory.CreateUserAsync(emailConfirmed: true, ct, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, commercial.Id, "commercial", ct);
        using var internalClient = factory.CreateInternalClient();
        using var commercialClient = factory.CreateInternalClient();
        var internalCsrf = await AccessEndpointTestSupport.LoginInternalAsync(internalClient, administrator, ct);
        var commercialCsrf = await AccessEndpointTestSupport.LoginInternalAsync(commercialClient, commercial, ct);
        Guid? attendanceId = null;
        try
        {
            using var created = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = body.RootElement.GetProperty("attendanceId").GetGuid();
            var path = $"/api/v1/attendances/{attendanceId:D}/lead";
            var edit = new { name = "Nome alterado", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "website", expectedVersion = 1 };
            using var foreign = await AccessEndpointTestSupport.SendJsonAsync(other.Client, HttpMethod.Put, path, other.CsrfToken, edit, ct);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using var updated = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Put, path, owner.CsrfToken, edit, ct);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var stale = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Put, path, owner.CsrfToken,
                new { name = "Não deve salvar", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", expectedVersion = 1 }, ct);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var detail = await owner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var detailBody = JsonDocument.Parse(await detail.Content.ReadAsStringAsync(ct));
            Assert.Equal("Nome alterado", detailBody.RootElement.GetProperty("lead").GetProperty("name").GetString());
            Assert.Equal("website", detailBody.RootElement.GetProperty("lead").GetProperty("source").GetString());
            var maskedTaxIdentifier = detailBody.RootElement.GetProperty("lead").GetProperty("taxIdentifier").GetString();
            Assert.NotNull(maskedTaxIdentifier);
            Assert.DoesNotContain("52998224725", maskedTaxIdentifier);

            var followUpPath = $"/api/v1/attendances/{attendanceId:D}/commercial-follow-up";
            var nextAt = DateTimeOffset.UtcNow.AddDays(2);
            var followUp = new { temperature = "hot", nextAction = "contact", nextActionAt = nextAt, expectedVersion = 2 };
            using var forbiddenFollowUp = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Put, followUpPath, owner.CsrfToken, followUp, ct);
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenFollowUp.StatusCode);
            using var invalidFollowUp = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put, followUpPath, internalCsrf,
                new { temperature = "hot", nextAction = "contact", nextActionAt = (DateTimeOffset?)null, expectedVersion = 2 }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalidFollowUp.StatusCode);
            using var savedFollowUp = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put, followUpPath, internalCsrf, followUp, ct);
            Assert.Equal(HttpStatusCode.OK, savedFollowUp.StatusCode);
            using var staleFollowUp = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put, followUpPath, internalCsrf, followUp, ct);
            Assert.Equal(HttpStatusCode.Conflict, staleFollowUp.StatusCode);
            using var partnerDetail = await owner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            using var partnerBody = JsonDocument.Parse(await partnerDetail.Content.ReadAsStringAsync(ct));
            Assert.Equal("none", partnerBody.RootElement.GetProperty("nextAction").GetString());
            Assert.Equal(JsonValueKind.Null, partnerBody.RootElement.GetProperty("nextActionAt").ValueKind);
            Assert.DoesNotContain(partnerBody.RootElement.GetProperty("history").EnumerateArray(), item => item.GetProperty("action").GetString() == "lead.follow_up.updated");

            using var foreignRequest = await AccessEndpointTestSupport.SendJsonAsync(other.Client, HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request", other.CsrfToken,
                new { expectedVersion = 3, timeZoneId = "UTC", suggestions = new[] { new { at = DateTimeOffset.UtcNow.AddDays(2) } } }, ct);
            Assert.Equal(HttpStatusCode.NotFound, foreignRequest.StatusCode);
            using var requested = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request", owner.CsrfToken,
                new { expectedVersion = 3, timeZoneId = "UTC", suggestions = new[] { new { at = DateTimeOffset.UtcNow.AddDays(2) } } }, ct);
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
            using var repeat = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request", owner.CsrfToken,
                new { expectedVersion = 3, timeZoneId = "UTC", suggestions = new[] { new { at = DateTimeOffset.UtcNow.AddDays(3) } } }, ct);
            Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
            using var locked = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Put, path, owner.CsrfToken,
                new { name = "Não deve salvar", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", expectedVersion = 4 }, ct);
            Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
            using var lockedDelete = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Delete,
                path + "?expectedVersion=4", owner.CsrfToken, new { }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, lockedDelete.StatusCode);
            using var partnerAlerts = await owner.Client.GetAsync("/api/v1/meeting-requests", ct);
            Assert.NotEqual(HttpStatusCode.OK, partnerAlerts.StatusCode);
            using var alerts = await internalClient.GetAsync("/api/v1/meeting-requests", ct);
            Assert.Equal(HttpStatusCode.OK, alerts.StatusCode);
            using var alertsBody = JsonDocument.Parse(await alerts.Content.ReadAsStringAsync(ct));
            Assert.Contains(alertsBody.RootElement.EnumerateArray(), item => item.GetProperty("attendanceId").GetGuid() == attendanceId);

            var forwardPath = $"/api/v1/attendances/{attendanceId:D}/meeting-request/forward";
            using var foreignForward = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Put, forwardPath, owner.CsrfToken,
                new { participantUserId = commercial.AdminUserId, expectedVersion = 4 }, ct);
            Assert.NotEqual(HttpStatusCode.OK, foreignForward.StatusCode);
            using var staleForward = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put, forwardPath, internalCsrf,
                new { participantUserId = commercial.AdminUserId, expectedVersion = 3 }, ct);
            Assert.Equal(HttpStatusCode.Conflict, staleForward.StatusCode);
            Guid meetingOptionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                meetingOptionId = await db.MeetingRequestOptions.AsNoTracking()
                    .Where(option => option.AttendanceId == attendanceId)
                    .Select(option => option.Id)
                    .SingleAsync(ct);
            }
            using var prematureSchedule = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request/schedule", internalCsrf,
                new { expectedVersion = 4, selectedOptionId = meetingOptionId, meetingUrl = "https://teams.microsoft.com/l/meetup-join/test" }, ct);
            Assert.Equal(HttpStatusCode.Conflict, prematureSchedule.StatusCode);
            using var forwarded = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put, forwardPath, internalCsrf,
                new { participantUserId = commercial.AdminUserId, expectedVersion = 4 }, ct);
            Assert.Equal(HttpStatusCode.OK, forwarded.StatusCode);
            using var commercialQueue = await commercialClient.GetAsync("/api/v1/meeting-requests", ct);
            Assert.Equal(HttpStatusCode.OK, commercialQueue.StatusCode);
            using var commercialQueueBody = JsonDocument.Parse(await commercialQueue.Content.ReadAsStringAsync(ct));
            var commercialRequest = commercialQueueBody.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("attendanceId").GetGuid() == attendanceId);
            Assert.Equal(attendanceId, commercialRequest.GetProperty("attendanceId").GetGuid());
            Assert.True(commercialRequest.GetProperty("canSchedule").GetBoolean());
            Assert.False(commercialRequest.GetProperty("canManageParticipant").GetBoolean());
            using var adminQueue = await internalClient.GetAsync("/api/v1/meeting-requests", ct);
            using var adminQueueBody = JsonDocument.Parse(await adminQueue.Content.ReadAsStringAsync(ct));
            var adminRequest = adminQueueBody.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("attendanceId").GetGuid() == attendanceId);
            Assert.False(adminRequest.GetProperty("canSchedule").GetBoolean());
            Assert.True(adminRequest.GetProperty("canManageParticipant").GetBoolean());
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var forwardedEventId = await db.AttendanceEvents.AsNoTracking()
                    .Where(item => item.AttendanceId == attendanceId && item.Action == "meeting.forwarded")
                    .Select(item => item.Id).SingleAsync(ct);
                var delivery = await db.MeetingEmailDeliveries.AsNoTracking()
                    .SingleAsync(item => item.AttendanceEventId == forwardedEventId, ct);
                Assert.Equal(commercial.Email, delivery.RecipientEmail, ignoreCase: true);
                var protector = scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>();
                var envelope = JsonDocument.Parse(protector.Unprotect(delivery.ProtectedEnvelope!));
                using (envelope)
                    Assert.Contains("Horários sugeridos", envelope.RootElement.GetProperty("TextBody").GetString());
            }
            var schedulePath = $"/api/v1/attendances/{attendanceId:D}/meeting-request/schedule";
            using var invalidSchedule = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put, schedulePath, internalCsrf,
                new { expectedVersion = 5, selectedOptionId = Guid.Empty, meetingUrl = "https://teams.microsoft.com/l/meetup-join/test" }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalidSchedule.StatusCode);
            using var adminSchedule = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put, schedulePath, internalCsrf,
                new { expectedVersion = 5, selectedOptionId = meetingOptionId, meetingUrl = "https://teams.microsoft.com/l/meetup-join/test" }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, adminSchedule.StatusCode);

            using var missingLink = await AccessEndpointTestSupport.SendJsonAsync(commercialClient, HttpMethod.Put, schedulePath, commercialCsrf,
                new { expectedVersion = 5, selectedOptionId = meetingOptionId }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, missingLink.StatusCode);
            using var invalidLink = await AccessEndpointTestSupport.SendJsonAsync(commercialClient, HttpMethod.Put, schedulePath, commercialCsrf,
                new { expectedVersion = 5, selectedOptionId = meetingOptionId, meetingUrl = "http://teams.microsoft.com/l/meetup-join/test" }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalidLink.StatusCode);
            using var unchangedAfterInvalidLinks = await owner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            using var unchangedBody = JsonDocument.Parse(await unchangedAfterInvalidLinks.Content.ReadAsStringAsync(ct));
            Assert.Equal("forwarded", unchangedBody.RootElement.GetProperty("meetingRequestStatus").GetString());
            Assert.Equal(JsonValueKind.Null, unchangedBody.RootElement.GetProperty("meetingUrl").ValueKind);
            Assert.Equal(5, unchangedBody.RootElement.GetProperty("version").GetInt64());

            using var scheduled = await AccessEndpointTestSupport.SendJsonAsync(commercialClient, HttpMethod.Put, schedulePath, commercialCsrf,
                new { expectedVersion = 5, selectedOptionId = meetingOptionId, meetingUrl = "https://teams.microsoft.com/l/meetup-join/test" }, ct);
            Assert.Equal(HttpStatusCode.OK, scheduled.StatusCode);
            using var scheduledDetail = await owner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            using var scheduledBody = JsonDocument.Parse(await scheduledDetail.Content.ReadAsStringAsync(ct));
            Assert.Equal("scheduled", scheduledBody.RootElement.GetProperty("meetingRequestStatus").GetString());
            Assert.Equal(6, scheduledBody.RootElement.GetProperty("version").GetInt64());
            Assert.Equal("https://teams.microsoft.com/l/meetup-join/test", scheduledBody.RootElement.GetProperty("meetingUrl").GetString());
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var scheduledEventId = await db.AttendanceEvents.AsNoTracking()
                    .Where(item => item.AttendanceId == attendanceId && item.Action == "meeting.scheduled")
                    .Select(item => item.Id).SingleAsync(ct);
                var inviteDeliveries = await db.MeetingEmailDeliveries.AsNoTracking()
                    .Where(item => item.AttendanceEventId == scheduledEventId).ToArrayAsync(ct);
                Assert.Equal(3, inviteDeliveries.Length);
                Assert.All(inviteDeliveries, item => Assert.NotNull(item.ProtectedEnvelope));
                var protector = scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>();
                var expectedInvitees = new[]
                {
                    "test@example.test",
                    commercial.Email!,
                    alertsBody.RootElement.EnumerateArray()
                        .Single(item => item.GetProperty("attendanceId").GetGuid() == attendanceId)
                        .GetProperty("requesterContactEmail").GetString()!
                };
                foreach (var delivery in inviteDeliveries)
                {
                    var invite = JsonDocument.Parse(protector.Unprotect(delivery.ProtectedEnvelope!));
                    using (invite)
                    {
                        var calendar = invite.RootElement.GetProperty("CalendarContent").GetString();
                        Assert.NotNull(calendar);
                        var unfoldedCalendar = calendar!.Replace("\r\n ", string.Empty, StringComparison.Ordinal);
                        Assert.Contains("METHOD:REQUEST", unfoldedCalendar);
                        Assert.Contains("https://teams.microsoft.com/l/meetup-join/test", unfoldedCalendar);
                        Assert.Contains("ORGANIZER;CN=Justina:mailto:controladoria@advgoulart.com.br", unfoldedCalendar,
                            StringComparison.OrdinalIgnoreCase);
                        foreach (var expectedInvitee in expectedInvitees)
                            Assert.Contains($"mailto:{expectedInvitee}", unfoldedCalendar, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            using var completedAlerts = await internalClient.GetAsync("/api/v1/meeting-requests", ct);
            using var completedAlertsBody = JsonDocument.Parse(await completedAlerts.Content.ReadAsStringAsync(ct));
            Assert.DoesNotContain(completedAlertsBody.RootElement.EnumerateArray(), item => item.GetProperty("attendanceId").GetGuid() == attendanceId);
        }
        finally
        {
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            await factory.DeleteUserAsync(commercial.Id, ct);
            await factory.DeleteUserAsync(administrator.Id, ct);
        }
    }

    [Fact]
    public async Task Company_registration_normalizes_cnpj_and_masks_partner_view()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var administrator = await factory.CreateUserAsync(emailConfirmed: true, ct);
        using var internalClient = factory.CreateInternalClient();
        await AccessEndpointTestSupport.LoginInternalAsync(internalClient, administrator, ct);
        Guid? attendanceId = null;
        try
        {
            using var created = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Representante", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "event", partyKind = "company", taxIdentifier = "11.222.333/0001-81", legalName = "Empresa sintética", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = body.RootElement.GetProperty("attendanceId").GetGuid();
            using var internalResponse = await internalClient.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            Assert.Equal(HttpStatusCode.OK, internalResponse.StatusCode);
            using var internalBody = JsonDocument.Parse(await internalResponse.Content.ReadAsStringAsync(ct));
            Assert.Equal("11222333000181", internalBody.RootElement.GetProperty("lead").GetProperty("taxIdentifier").GetString());
            using var partnerResponse = await owner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            Assert.Equal(HttpStatusCode.OK, partnerResponse.StatusCode);
            using var partnerBody = JsonDocument.Parse(await partnerResponse.Content.ReadAsStringAsync(ct));
            Assert.DoesNotContain("11222333000181", partnerBody.RootElement.GetProperty("lead").GetProperty("taxIdentifier").GetString()!);
            Assert.Equal("event", partnerBody.RootElement.GetProperty("lead").GetProperty("source").GetString());
        }
        finally
        {
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            await factory.DeleteUserAsync(administrator.Id, ct);
        }
    }

    [Fact]
    public async Task Only_assigned_commercial_can_change_follow_up()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var assigned = await factory.CreateUserAsync(emailConfirmed: true, ct, administrator: false);
        var other = await factory.CreateUserAsync(emailConfirmed: true, ct, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, assigned.Id, "commercial", ct);
        await LeadFlowTestSupport.AssignRoleAsync(factory, other.Id, "commercial", ct);
        using var assignedClient = factory.CreateInternalClient();
        using var otherClient = factory.CreateInternalClient();
        var assignedCsrf = await AccessEndpointTestSupport.LoginInternalAsync(assignedClient, assigned, ct);
        var otherCsrf = await AccessEndpointTestSupport.LoginInternalAsync(otherClient, other, ct);
        Guid? attendanceId = null;
        try
        {
            using var created = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = createdBody.RootElement.GetProperty("attendanceId").GetGuid();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var attendance = await db.Attendances.SingleAsync(x => x.Id == attendanceId, ct);
                attendance.Assign(assigned.AdminUserId, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(ct);
            }
            var path = $"/api/v1/attendances/{attendanceId:D}/commercial-follow-up";
            var input = new { temperature = "warm", nextAction = "contact", nextActionAt = DateTimeOffset.UtcNow.AddDays(1), expectedVersion = 2 };
            using var denied = await AccessEndpointTestSupport.SendJsonAsync(otherClient, HttpMethod.Put, path, otherCsrf, input, ct);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var allowed = await AccessEndpointTestSupport.SendJsonAsync(assignedClient, HttpMethod.Put, path, assignedCsrf, input, ct);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            await using var verifyScope = factory.Services.CreateAsyncScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            Assert.True(await verifyDb.AttendanceEvents.AnyAsync(x => x.AttendanceId == attendanceId && x.Action == "lead.follow_up.updated" && x.ActorUserId == assigned.AdminUserId && x.ResourceVersion == 3, ct));
        }
        finally
        {
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            await factory.DeleteUserAsync(assigned.Id, ct);
            await factory.DeleteUserAsync(other.Id, ct);
        }
    }

    [Fact]
    public async Task Invalid_fiscal_identity_and_source_never_create_partial_records()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var initialCount = await db.Leads.CountAsync(x => x.PartnerId == owner.PartnerId, ct);
        var inputs = new[]
        {
            new { partyKind = "individual", taxIdentifier = (string?)"11111111111", legalName = (string?)null, source = "referral" },
            new { partyKind = "company", taxIdentifier = (string?)"11111111111111", legalName = (string?)"Empresa", source = "referral" },
            new { partyKind = "company", taxIdentifier = (string?)"11222333000181", legalName = (string?)null, source = "referral" },
            new { partyKind = "unknown", taxIdentifier = (string?)null, legalName = (string?)null, source = "referral" },
            new { partyKind = "individual", taxIdentifier = (string?)"52998224725", legalName = (string?)null, source = "unsupported" }
        };
        foreach (var input in inputs)
        {
            using var response = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", input.partyKind, input.taxIdentifier, input.legalName, input.source }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Equal(initialCount, await db.Leads.CountAsync(x => x.PartnerId == owner.PartnerId, ct));
        Assert.Equal(0, await db.Attendances.CountAsync(x => x.PartnerId == owner.PartnerId, ct));
    }

    [Fact]
    public async Task Concurrent_edits_with_same_revision_commit_only_one_change()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        Guid? attendanceId = null;
        try
        {
            using var created = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = createdBody.RootElement.GetProperty("attendanceId").GetGuid();
            var path = $"/api/v1/attendances/{attendanceId:D}/lead";
            await using var lockScope = factory.Services.CreateAsyncScope();
            var lockDb = lockScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            await using var transaction = await lockDb.Database.BeginTransactionAsync(ct);
            await lockDb.Database.ExecuteSqlAsync($"SELECT id FROM justina.attendances WHERE id = {attendanceId.Value} FOR UPDATE", ct);
            Task<HttpResponseMessage> Edit(string name) => AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Put, path, owner.CsrfToken,
                new { name, contact = "Contato", email = "test@example.test", reason = "Consulta", source = "website", expectedVersion = 1 }, ct);
            var first = Edit("Primeira edição");
            var second = Edit("Segunda edição");
            try
            {
                await using var probeScope = factory.Services.CreateAsyncScope();
                var probeDb = probeScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var waiting = false;
                for (var attempt = 0; attempt < 100 && !waiting; attempt++)
                {
                    waiting = await probeDb.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%UPDATE%'").SingleAsync(ct) >= 2;
                    if (!waiting) await Task.Delay(50, ct);
                }
                Assert.True(waiting, "Both updates must reach a PostgreSQL lock before release.");
                await transaction.CommitAsync(ct);
                var responses = await Task.WhenAll(first, second);
                using var firstResponse = responses[0];
                using var secondResponse = responses[1];
                Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
                Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
                var updated = await probeDb.Attendances.AsNoTracking().SingleAsync(x => x.Id == attendanceId, ct);
                var lead = await probeDb.Leads.AsNoTracking().SingleAsync(x => x.Id == updated.LeadId, ct);
                Assert.Equal(2, updated.Revision);
                Assert.Contains(lead.Name, new[] { "Primeira edição", "Segunda edição" });
                Assert.Equal(1, await probeDb.AttendanceEvents.CountAsync(x => x.AttendanceId == attendanceId && x.Action == "lead.updated", ct));
            }
            finally
            {
                if (!first.IsCompleted || !second.IsCompleted) await transaction.RollbackAsync(ct);
            }
        }
        finally
        {
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
        }
    }

    [Fact]
    public async Task Concurrent_deletions_with_same_revision_produce_one_audit_event()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var admin = await factory.CreateUserAsync(emailConfirmed: true, ct);
        using var adminClient = factory.CreateInternalClient();
        var adminCsrf = await AccessEndpointTestSupport.LoginInternalAsync(adminClient, admin, ct);
        Guid? attendanceId = null;
        try
        {
            using var created = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = createdBody.RootElement.GetProperty("attendanceId").GetGuid();
            var path = $"/api/v1/attendances/{attendanceId:D}/lead?expectedVersion=1";
            await using var lockScope = factory.Services.CreateAsyncScope();
            var lockDb = lockScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            await using var transaction = await lockDb.Database.BeginTransactionAsync(ct);
            await lockDb.Database.ExecuteSqlAsync($"SELECT id FROM justina.attendances WHERE id = {attendanceId.Value} FOR UPDATE", ct);
            Task<HttpResponseMessage> Delete() => AccessEndpointTestSupport.SendJsonAsync(adminClient, HttpMethod.Delete, path, adminCsrf, new { }, ct);
            var first = Delete();
            var second = Delete();
            try
            {
                await using var probeScope = factory.Services.CreateAsyncScope();
                var db = probeScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var waiting = false;
                for (var attempt = 0; attempt < 100 && !waiting; attempt++)
                {
                    waiting = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%UPDATE%'").SingleAsync(ct) >= 2;
                    if (!waiting) await Task.Delay(50, ct);
                }
                Assert.True(waiting, "Both deletions must reach a PostgreSQL lock before release.");
                await transaction.CommitAsync(ct);
                var responses = await Task.WhenAll(first, second);
                using var firstResponse = responses[0];
                using var secondResponse = responses[1];
                Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
                Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
                Assert.Equal(1, await db.AttendanceEvents.CountAsync(x => x.AttendanceId == attendanceId && x.Action == "lead.deleted", ct));
                var saved = await db.Attendances.AsNoTracking().SingleAsync(x => x.Id == attendanceId, ct);
                Assert.True(saved.IsDeleted);
                Assert.Equal(2, saved.Revision);
            }
            finally
            {
                if (!first.IsCompleted || !second.IsCompleted) await transaction.RollbackAsync(ct);
            }
        }
        finally
        {
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            await factory.DeleteUserAsync(admin.Id, ct);
        }
    }

    [Fact]
    public async Task Deletion_requires_current_revision_and_preserves_audit()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        await using var other = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var admin = await factory.CreateUserAsync(emailConfirmed: true, ct);
        using var adminClient = factory.CreateInternalClient();
        var adminCsrf = await AccessEndpointTestSupport.LoginInternalAsync(adminClient, admin, ct);
        Guid? attendanceId = null;
        try
        {
            using var created = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = createdBody.RootElement.GetProperty("attendanceId").GetGuid();
            var path = $"/api/v1/attendances/{attendanceId:D}/lead";
            using var missing = await AccessEndpointTestSupport.SendJsonAsync(adminClient, HttpMethod.Delete, path, adminCsrf, new { }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            using var foreign = await AccessEndpointTestSupport.SendJsonAsync(other.Client, HttpMethod.Delete, path + "?expectedVersion=1", other.CsrfToken, new { }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
            using var updated = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Put, path, owner.CsrfToken,
                new { name = "Atualizado", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "website", expectedVersion = 1 }, ct);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var stale = await AccessEndpointTestSupport.SendJsonAsync(adminClient, HttpMethod.Delete, path + "?expectedVersion=1", adminCsrf, new { }, ct);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var beforeDelete = await owner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            Assert.Equal(HttpStatusCode.OK, beforeDelete.StatusCode);
            using var deleted = await AccessEndpointTestSupport.SendJsonAsync(adminClient, HttpMethod.Delete, path + "?expectedVersion=2", adminCsrf, new { }, ct);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var afterDelete = await owner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", ct);
            Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var persisted = await db.Attendances.AsNoTracking().SingleAsync(x => x.Id == attendanceId, ct);
            Assert.True(persisted.IsDeleted);
            Assert.Equal(3, persisted.Revision);
            Assert.True(await db.AttendanceEvents.AnyAsync(x => x.AttendanceId == attendanceId && x.Action == "lead.deleted" && x.ActorUserId == admin.AdminUserId, ct));
        }
        finally
        {
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            await factory.DeleteUserAsync(admin.Id, ct);
        }
    }

    [Fact]
    public async Task Forwarding_push_is_required_and_other_meeting_notifications_respect_preferences()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var owner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var recipient = await factory.CreateUserAsync(emailConfirmed: true, ct);
        await LeadFlowTestSupport.AssignRoleAsync(factory, recipient.Id, "commercial", ct);
        using var internalClient = factory.CreateInternalClient();
        var internalCsrf = await AccessEndpointTestSupport.LoginInternalAsync(internalClient, recipient, ct);
        Guid? attendanceId = null;
        try
        {
            using var created = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post, "/api/v1/leads", owner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = createdBody.RootElement.GetProperty("attendanceId").GetGuid();

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var now = DateTimeOffset.UtcNow;
                var attendance = await db.Attendances.SingleAsync(x => x.Id == attendanceId, ct);
                attendance.Assign(recipient.AdminUserId, now);
                var session = await db.AuthSessions.SingleAsync(x => x.UserId == recipient.Id && x.RevokedAt == null, ct);
                var origin = new Uri(scope.ServiceProvider.GetRequiredService<IConfiguration>()["TrustedProxy:DashboardOrigin"]!).GetLeftPart(UriPartial.Authority);
                var protector = new EphemeralDataProtectionProvider().CreateProtector("Justina.PushSubscription.v1");
                var endpointHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N"))));
                db.PushSubscriptions.Add(new PushSubscription(Guid.NewGuid(), recipient.Id, IdentityAudiences.Internal, origin, endpointHash,
                    protector.Protect("https://fcm.googleapis.com/fcm/send/synthetic"), "BExTtestP256dhPublicKey", protector.Protect("synthetic-auth"), "internal-v1", session.Id, null, now));
                db.NotificationPreferences.Add(new NotificationPreference(recipient.Id, IdentityAudiences.Internal, origin, "meeting.requested", NotificationChannels.Push, true, now));
                db.NotificationPreferences.Add(new NotificationPreference(recipient.Id, IdentityAudiences.Internal, origin, "meeting.forwarded", NotificationChannels.Push, false, now));
                db.NotificationPreferences.Add(new NotificationPreference(recipient.Id, IdentityAudiences.Internal, origin, "meeting.scheduled", NotificationChannels.Push, true, now));
                await db.SaveChangesAsync(ct);
            }

            using var requested = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request", owner.CsrfToken,
                new { expectedVersion = 2, timeZoneId = "UTC", suggestions = new[] { new { at = DateTimeOffset.UtcNow.AddDays(2) } } }, ct);
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
            using var repeated = await AccessEndpointTestSupport.SendJsonAsync(owner.Client, HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request", owner.CsrfToken,
                new { expectedVersion = 2, timeZoneId = "UTC", suggestions = new[] { new { at = DateTimeOffset.UtcNow.AddDays(3) } } }, ct);
            Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
            using var forwarded = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request/forward", internalCsrf,
                new { participantUserId = recipient.AdminUserId, expectedVersion = 3 }, ct);
            Assert.Equal(HttpStatusCode.OK, forwarded.StatusCode);
            Guid meetingOptionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                meetingOptionId = await db.MeetingRequestOptions.AsNoTracking()
                    .Where(option => option.AttendanceId == attendanceId)
                    .Select(option => option.Id)
                    .SingleAsync(ct);
            }
            using var scheduled = await AccessEndpointTestSupport.SendJsonAsync(internalClient, HttpMethod.Put,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request/schedule", internalCsrf,
                new { expectedVersion = 4, selectedOptionId = meetingOptionId, meetingUrl = "https://teams.microsoft.com/l/meetup-join/test" }, ct);
            Assert.Equal(HttpStatusCode.OK, scheduled.StatusCode);

            await using var verifyScope = factory.Services.CreateAsyncScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var notifications = await (from notification in verifyDb.Notifications.AsNoTracking()
                join businessEvent in verifyDb.AttendanceEvents.AsNoTracking() on notification.EventId equals businessEvent.Id
                where businessEvent.AttendanceId == attendanceId && notification.RecipientUserId == recipient.Id
                select new { businessEvent.Action, notification.Status, notification.SubscriptionId }).ToArrayAsync(ct);
            Assert.Equal(3, notifications.Length);
            Assert.Equal(new[] { "meeting.forwarded", "meeting.requested", "meeting.scheduled" }, notifications.Select(x => x.Action).Order().ToArray());
            Assert.All(notifications, notification =>
            {
                Assert.Equal("pending", notification.Status);
                Assert.NotNull(notification.SubscriptionId);
            });
        }
        finally
        {
            await using var cleanupScope = factory.Services.CreateAsyncScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            await db.Notifications.Where(x => x.RecipientUserId == recipient.Id).ExecuteDeleteAsync(ct);
            await db.NotificationPreferences.Where(x => x.UserId == recipient.Id).ExecuteDeleteAsync(ct);
            await db.PushSubscriptions.Where(x => x.UserId == recipient.Id).ExecuteDeleteAsync(ct);
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            await factory.DeleteUserAsync(recipient.Id, ct);
        }
    }
}
