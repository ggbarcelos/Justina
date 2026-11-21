using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Justina.Api.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.TestHost;

namespace Justina.Api.IntegrationTests.Features.Leads;

[Collection(AuthApiTestCollection.Name)]
public sealed class LeadCrmSignalRTests
{
    [Fact]
    public async Task Authenticated_internal_hub_receives_generic_refresh_after_lead_creation()
    {
        var ct = TestContext.Current.CancellationToken;
        var meetingLinkProvider = new DeterministicMeetingLinkProvider();
        using var factory = new LeadCrmSignalRApiFactory(meetingLinkProvider);
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var admin = await factory.CreateUserAsync(emailConfirmed: true, ct);
        await LeadFlowTestSupport.AssignRoleAsync(factory, admin.Id, "commercial", ct);
        using var client = factory.CreateInternalClient();
        Guid? attendanceId = null;
        try
        {
            using var csrf = await client.GetFromJsonAsync<JsonDocument>("/api/v1/auth/csrf", ct);
            using var login = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, "/api/v1/auth/internal/login",
                csrf!.RootElement.GetProperty("token").GetString()!, new { email = admin.Email, password = "Correct-password-1!" }, ct);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"), value => value.StartsWith("__Host-Justina.Dashboard=", StringComparison.Ordinal)).Split(';')[0];
            using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
            var loginCsrf = loginBody.RootElement.GetProperty("csrfToken").GetString()!;
            var dashboardUri = new Uri("https://dashboard.justina.test/api/v1/hubs/lead-crm");
            await using var connection = new HubConnectionBuilder().WithUrl(dashboardUri, options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Headers["Cookie"] = cookie;
                options.Headers["X-Forwarded-For"] = "127.0.0.1";
                options.Headers["X-Forwarded-Proto"] = "https";
                options.Headers["X-Forwarded-Host"] = "dashboard.justina.test";
                options.Headers["Origin"] = "https://dashboard.justina.test";
                options.Headers["X-Justina-Client-Version"] = "1.0.0";
                options.Headers["X-CSRF-Token"] = loginCsrf;
            }).Build();
            var received = Channel.CreateUnbounded<bool>();
            Exception? connectionError = null;
            connection.Closed += error => { connectionError = error; return Task.CompletedTask; };
            connection.On("crmChanged", () => received.Writer.TryWrite(true));
            await connection.StartAsync(ct);
            var partnerReceived = Channel.CreateUnbounded<bool>();
            await using var partnerConnection = new HubConnectionBuilder().WithUrl(
                new Uri("https://partner.justina.test/api/v1/hubs/lead-crm"), options =>
                {
                    options.Transports = HttpTransportType.LongPolling;
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.Headers["Cookie"] = partner.Client.DefaultRequestHeaders.GetValues("Cookie").Single();
                    options.Headers["X-Forwarded-For"] = "127.0.0.1";
                    options.Headers["X-Forwarded-Proto"] = "https";
                    options.Headers["X-Forwarded-Host"] = "partner.justina.test";
                    options.Headers["Origin"] = "https://partner.justina.test";
                    options.Headers["X-Justina-Client-Version"] = "1.0.0";
                    options.Headers["X-CSRF-Token"] = partner.CsrfToken;
                }).Build();
            partnerConnection.On("crmChanged", () => partnerReceived.Writer.TryWrite(true));
            await partnerConnection.StartAsync(ct);
            await Task.Delay(500, ct);
            Assert.True(connection.State == HubConnectionState.Connected, $"CRM connection closed: {connectionError}");
            Assert.Equal(HubConnectionState.Connected, partnerConnection.State);
            using var created = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Post, "/api/v1/leads", partner.CsrfToken,
                new { name = "Pessoa sintética", contact = "Contato", email = "test@example.test", reason = "Consulta", source = "referral", partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm" }, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = body.RootElement.GetProperty("attendanceId").GetGuid();
            async Task ExpectRefreshAsync()
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                Assert.True(await received.Reader.ReadAsync(timeout.Token));
            }
            await ExpectRefreshAsync();
            using var requested = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request", partner.CsrfToken,
                new { expectedVersion = 1, timeZoneId = "UTC", suggestions = new[] { new { at = DateTimeOffset.UtcNow.AddDays(2) } } }, ct);
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
            await ExpectRefreshAsync();
            using var forwarded = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request/forward", loginCsrf,
                new { participantUserId = admin.AdminUserId, expectedVersion = 2 }, ct);
            Assert.Equal(HttpStatusCode.OK, forwarded.StatusCode);
            await ExpectRefreshAsync();
            while (partnerReceived.Reader.TryRead(out _)) { }
            Guid meetingOptionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                meetingOptionId = await db.MeetingRequestOptions.AsNoTracking()
                    .Where(option => option.AttendanceId == attendanceId)
                    .Select(option => option.Id)
                    .SingleAsync(ct);
            }
            using var scheduled = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put,
                $"/api/v1/attendances/{attendanceId:D}/meeting-request/schedule", loginCsrf,
                new { expectedVersion = 3, selectedOptionId = meetingOptionId }, ct);
            Assert.Equal(HttpStatusCode.OK, scheduled.StatusCode);
            await ExpectRefreshAsync();
            using var partnerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            partnerTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            Assert.True(await partnerReceived.Reader.ReadAsync(partnerTimeout.Token));

            using var partnerNegotiate = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Post,
                "/api/v1/hubs/lead-crm/negotiate?negotiateVersion=1", partner.CsrfToken, new { }, ct);
            Assert.Equal(HttpStatusCode.OK, partnerNegotiate.StatusCode);
        }
        finally
        {
            if (attendanceId is { } id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            await factory.DeleteUserAsync(admin.Id, ct);
        }
    }
}

internal sealed class LeadCrmSignalRApiFactory(IMeetingLinkProvider meetingLinkProvider)
    : JustinaWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMeetingLinkProvider>();
            services.AddSingleton(meetingLinkProvider);
        });
    }
}
