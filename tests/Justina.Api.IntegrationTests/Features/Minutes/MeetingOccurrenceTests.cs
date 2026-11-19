using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Minutes;

[Collection(AuthApiTestCollection.Name)]
public sealed class MeetingOccurrenceTests
{
    [Fact]
    public async Task Recording_requires_permission_and_replays_the_same_occurrence()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        var scenario = await CreateScenarioAsync(factory, ct);
        using var client = scenario.Client;
        using var missingCsrf = await client.PostAsJsonAsync($"/api/v1/attendances/{scenario.AttendanceId:D}/meeting/occurrence", new { occurred = true, expectedVersion = 1 }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        using var denied = await SendAsync(scenario, true, 1, ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;
        using var invalid = await SendAsync(scenario, true, 0, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);
        using var invalidBody = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(ct));
        Assert.Equal(400, invalidBody.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("invalid_occurrence_request", invalidBody.RootElement.GetProperty("code").GetString());
        using var stale = await SendAsync(scenario, true, 2, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var responses = await Task.WhenAll(SendAsync(scenario, true, 1, ct), SendAsync(scenario, true, 1, ct));
        using var first = responses[0];
        using var replay = responses[1];
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync(ct));
        using var replayJson = JsonDocument.Parse(await replay.Content.ReadAsStringAsync(ct));
        Assert.Equal(firstJson.RootElement.GetProperty("occurrenceId").GetGuid(), replayJson.RootElement.GetProperty("occurrenceId").GetGuid());
        using var falseAfterOccurrence = await SendAsync(scenario, false, 1, ct);
        using var falseBody = JsonDocument.Parse(await falseAfterOccurrence.Content.ReadAsStringAsync(ct));
        Assert.True(falseBody.RootElement.GetProperty("occurred").GetBoolean());
        Assert.Equal(firstJson.RootElement.GetProperty("occurrenceId").GetGuid(), falseBody.RootElement.GetProperty("occurrenceId").GetGuid());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        Assert.Equal(1, await db.MeetingOccurrences.CountAsync(x => x.MeetingId == scenario.MeetingId, ct));
        Assert.Contains(factory.AccessPolicy.Requests, x => x.Target.Action == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords && x.Target.ResourceId == scenario.MeetingId);
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = false;
        using var deniedReplay = await SendAsync(scenario, true, 1, ct);
        Assert.Equal(HttpStatusCode.Forbidden, deniedReplay.StatusCode);
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("permission")]
    [InlineData("session")]
    public async Task Changes_are_seen_after_waiting_for_the_meeting_lock(string change)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        var scenario = await CreateScenarioAsync(factory, ct);
        using var client = scenario.Client;
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;
        await using var lockScope = factory.Services.CreateAsyncScope();
        var lockDb = lockScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        await using var transaction = await lockDb.Database.BeginTransactionAsync(ct);
        await lockDb.Database.ExecuteSqlAsync($"SELECT id FROM justina.meetings WHERE id = {scenario.MeetingId} FOR UPDATE", ct);
        var pending = SendAsync(scenario, true, 1, ct);
        try
        {
            await using var probeScope = factory.Services.CreateAsyncScope();
            var probeDb = probeScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var waiting = false;
            for (var attempt = 0; attempt < 100 && !waiting; attempt++)
            {
                waiting = await probeDb.Database.SqlQueryRaw<bool>("SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%FOR UPDATE%') AS \"Value\"").SingleAsync(ct);
                if (!waiting) await Task.Delay(50, ct);
            }
            Assert.True(waiting, "The request did not reach the database row lock.");
            if (change == "permission")
                factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = false;
            else if (change == "session")
                await probeDb.Database.ExecuteSqlAsync($"UPDATE justina.auth_sessions SET revoked_at = {DateTimeOffset.UtcNow}, version = version + 1 WHERE id = {scenario.SessionId}", ct);
            else
                await lockDb.Database.ExecuteSqlAsync($"UPDATE justina.meetings SET revision = 2 WHERE id = {scenario.MeetingId}", ct);
            await transaction.CommitAsync(ct);
            using var response = await pending;
            Assert.Equal(change == "permission" ? HttpStatusCode.Forbidden : change == "session" ? HttpStatusCode.Unauthorized : HttpStatusCode.Conflict, response.StatusCode);
            if (change == "revision")
            {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                Assert.Equal(2, body.RootElement.GetProperty("currentVersion").GetInt64());
            }
            Assert.Equal(0, await probeDb.MeetingOccurrences.CountAsync(x => x.MeetingId == scenario.MeetingId, ct));
        }
        finally
        {
            if (!pending.IsCompleted) await transaction.RollbackAsync(ct);
        }
    }

    private static async Task<Scenario> CreateScenarioAsync(MinutesApiFactory factory, CancellationToken ct)
    {
        Assert.SkipWhen(!factory.HasDatabase, "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database.");
        await factory.MigrateAsync(ct);
        var user = await factory.CreateUserAsync(true, ct);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, ct);
        var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, ct);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var sessionId = await db.AuthSessions.Where(x => x.UserId == user.Id).Select(x => x.Id).SingleAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var leadId = Guid.NewGuid();
        var attendanceId = Guid.NewGuid();
        var meetingId = Guid.NewGuid();
        db.Leads.Add(new LeadEntity(leadId, partnerId, user.AdminUserId, "Synthetic", "contact", "test@example.test", "reason", "internal", now));
        db.Attendances.Add(new AttendanceEntity(attendanceId, leadId, partnerId, user.AdminUserId, null, now));
        await db.SaveChangesAsync(ct);
        db.Meetings.Add(new MeetingEntity(meetingId, attendanceId, user.AdminUserId, "tenant", "organizer@example.test", now.AddHours(1), now.AddHours(2), "UTC", now));
        await db.SaveChangesAsync(ct);
        return new Scenario(client, csrf, attendanceId, meetingId, sessionId);
    }

    private static Task<HttpResponseMessage> SendAsync(Scenario scenario, bool occurred, long expectedVersion, CancellationToken ct) =>
        AccessEndpointTestSupport.SendJsonAsync(scenario.Client, HttpMethod.Post, $"/api/v1/attendances/{scenario.AttendanceId:D}/meeting/occurrence", scenario.Csrf, new { occurred, expectedVersion }, ct);

    private sealed record Scenario(HttpClient Client, string Csrf, Guid AttendanceId, Guid MeetingId, Guid SessionId);
}
