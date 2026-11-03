using System.Net;
using System.Text.Json;
using Justina.Api.Features.CalendarConnections;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class OutlookConnectionTests
{
    [Fact]
    public async Task Authorization_challenge_is_session_bound_and_consumed_when_consent_is_denied()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "An isolated PostgreSQL test database is required.");
        await factory.MigrateAsync(ct);
        var user = await factory.CreateUserAsync(emailConfirmed: true, ct);
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var userId = (await db.Users.SingleAsync(x => x.Id == user.Id, ct)).AdminUserId;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["OutlookConnection:TenantId"] = Guid.NewGuid().ToString(),
                ["OutlookConnection:ClientId"] = Guid.NewGuid().ToString(),
                ["OutlookConnection:ClientSecret"] = "test-only",
                ["OutlookConnection:RedirectUri"] = "https://dashboard.justina.test/api/v1/me/outlook/callback" }).Build();
            var handler = new OutlookConnectionHandler(db, configuration, new EphemeralDataProtectionProvider(),
                scope.ServiceProvider.GetRequiredService<IHttpClientFactory>(), TimeProvider.System);
            var sessionId = Guid.NewGuid();
            await handler.ConnectAsync(userId, sessionId, ct);
            var row = await db.Set<OutlookConnection>().SingleAsync(x => x.UserId == userId, ct);
            var state = row.State;
            Assert.NotNull(state);
            Assert.NotNull(row.ProtectedVerifier);
            var wrongSession = (Microsoft.AspNetCore.Http.HttpResults.RedirectHttpResult)await handler.CallbackAsync(userId, Guid.NewGuid(), state, null, ct);
            Assert.EndsWith("result=invalid", wrongSession.Url);
            var denied = (Microsoft.AspNetCore.Http.HttpResults.RedirectHttpResult)await handler.CallbackAsync(userId, sessionId, state, null, ct);
            Assert.EndsWith("result=denied", denied.Url);
            db.ChangeTracker.Clear();
            var consumed = await db.Set<OutlookConnection>().SingleAsync(x => x.UserId == userId, ct);
            Assert.Null(consumed.State);
            Assert.Null(consumed.ProtectedVerifier);
            var replay = (Microsoft.AspNetCore.Http.HttpResults.RedirectHttpResult)await handler.CallbackAsync(userId, sessionId, state, "replayed", ct);
            Assert.EndsWith("result=invalid", replay.Url);
        }
        finally { await factory.DeleteUserAsync(user.Id, ct); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("/callback?state=invalid&code=invalid")]
    [InlineData("/availability?start=2026-11-05T10:00:00Z&end=2026-11-05T11:00:00Z")]
    public async Task Calendar_routes_require_an_authenticated_session(string suffix)
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        using var response = await client.GetAsync("/api/v1/me/outlook" + suffix, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Disconnect_only_removes_the_authenticated_users_connection()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "An isolated PostgreSQL test database is required.");
        await factory.MigrateAsync(ct);
        var first = await factory.CreateUserAsync(emailConfirmed: true, ct);
        var second = await factory.CreateUserAsync(emailConfirmed: true, ct);
        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, first, ct);
            Guid firstId, secondId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                firstId = (await db.Users.SingleAsync(x => x.Id == first.Id, ct)).AdminUserId;
                secondId = (await db.Users.SingleAsync(x => x.Id == second.Id, ct)).AdminUserId;
                db.AddRange(new OutlookConnection { UserId = firstId, Account = "first@example.test", ProtectedRefreshToken = "protected-first" },
                    new OutlookConnection { UserId = secondId, Account = "second@example.test", ProtectedRefreshToken = "protected-second" });
                await db.SaveChangesAsync(ct);
            }
            using var status = await client.GetAsync("/api/v1/me/outlook", ct);
            var body = await status.Content.ReadAsStringAsync(ct);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            Assert.Contains("first@example.test", body);
            Assert.DoesNotContain("second@example.test", body);
            Assert.DoesNotContain("protected-first", body);
            using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/me/outlook");
            request.Headers.Add("X-CSRF-Token", csrf);
            using var deleted = await client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            await using var verifyScope = factory.Services.CreateAsyncScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            Assert.False(await verifyDb.Set<OutlookConnection>().AnyAsync(x => x.UserId == firstId, ct));
            Assert.True(await verifyDb.Set<OutlookConnection>().AnyAsync(x => x.UserId == secondId, ct));
        }
        finally
        {
            await factory.DeleteUserAsync(first.Id, ct);
            await factory.DeleteUserAsync(second.Id, ct);
        }
    }
}
