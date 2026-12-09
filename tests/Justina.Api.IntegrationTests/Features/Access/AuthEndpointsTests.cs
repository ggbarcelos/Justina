using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Access;

public static class AuthApiTestCollection
{
    public const string Name = "Auth API";
}

[CollectionDefinition(AuthApiTestCollection.Name, DisableParallelization = true)]
public sealed class AuthApiTestCollectionDefinition
{
}

[Collection(AuthApiTestCollection.Name)]
public sealed class AuthEndpointsTests
{
    [Fact]
    public async Task Csrf_route_issues_token_and_rejects_mutation_before_json_parsing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateAudienceClient(PublicAudience.Internal);

        using var csrfResponse = await client.GetAsync("/api/v1/auth/csrf", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, csrfResponse.StatusCode);
        Assert.Equal("no-store", csrfResponse.Headers.CacheControl?.NoStore == true
            ? "no-store"
            : csrfResponse.Headers.CacheControl?.ToString());
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>(cancellationToken);
        Assert.NotNull(csrf?.Token);

        using var missingTokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };
        using var missingTokenResponse = await client.SendAsync(missingTokenRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missingTokenResponse.StatusCode);
        Assert.Equal("A valid CSRF token is required.", await ReadTitleAsync(missingTokenResponse, cancellationToken));

        using var malformedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };
        malformedRequest.Headers.Add("X-CSRF-Token", csrf!.Token);
        using var malformedResponse = await client.SendAsync(malformedRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, malformedResponse.StatusCode);
        using var malformedBody = JsonDocument.Parse(await malformedResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.True(malformedBody.RootElement.TryGetProperty("errors", out _));
    }

    [Fact]
    public async Task Session_and_logout_routes_require_a_valid_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateAudienceClient(PublicAudience.Internal);
        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.NotNull(csrf?.Token);

        using var sessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, sessionResponse.StatusCode);

        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logout.Headers.Add("X-CSRF-Token", csrf!.Token);
        using var logoutResponse = await client.SendAsync(logout, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, logoutResponse.StatusCode);
    }

    [Fact]
    public async Task Partner_origin_cannot_use_internal_password_login_or_session_route()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateAudienceClient(PublicAudience.Partner);
        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.NotNull(csrf?.Token);

        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
        {
            Content = JsonContent.Create(new InternalLoginRequest("staff@example.test", "unused"))
        };
        login.Headers.Add("X-CSRF-Token", csrf!.Token);
        using var loginResponse = await client.SendAsync(login, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, loginResponse.StatusCode);

        using var sessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, sessionResponse.StatusCode);
    }

    [Fact]
    public async Task Internal_login_returns_generic_failures_and_locks_after_five_bad_passwords()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);

        var active = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var invited = await factory.CreateUserAsync(emailConfirmed: false, cancellationToken);
        var locked = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var lockingOnNextFailure = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        await factory.LockUserAsync(locked.Id, DateTimeOffset.UtcNow.AddMinutes(5), cancellationToken);
        await factory.SetAccessFailedCountAsync(lockingOnNextFailure.Id, 4, cancellationToken);
        try
        {
            using var client = factory.CreateAudienceClient(PublicAudience.Internal);
            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            Assert.NotNull(csrf?.Token);

            using var alreadyLockedResponse = await PostLoginAsync(
                client, csrf!.Token, locked.Email!, "Correct-password-1!", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, alreadyLockedResponse.StatusCode);
            var alreadyLockedBody = await alreadyLockedResponse.Content.ReadAsStringAsync(cancellationToken);

            using var lockoutResponse = await PostLoginAsync(
                client, csrf.Token, lockingOnNextFailure.Email!, "wrong-password", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, lockoutResponse.StatusCode);
            var lockoutBody = await lockoutResponse.Content.ReadAsStringAsync(cancellationToken);

            var unknown = await AssertFiveFailedLoginsAsync(
                client,
                csrf.Token,
                $"missing-{Guid.NewGuid():N}@example.test",
                "bad-password",
                varyEmailCase: true,
                cancellationToken: cancellationToken);
            var invitedResult = await AssertFiveFailedLoginsAsync(
                client, csrf.Token, invited.Email!, "correct-password", varyEmailCase: false,
                cancellationToken: cancellationToken);
            var passwordResult = await AssertFiveFailedLoginsAsync(
                client, csrf.Token, active.Email!, "wrong-password", varyEmailCase: false,
                cancellationToken: cancellationToken);

            Assert.Equal(unknown.InvalidBody, NormalizeProblemDetails(alreadyLockedBody));
            Assert.Equal(unknown.InvalidBody, NormalizeProblemDetails(lockoutBody));
            Assert.Equal(unknown.InvalidBody, invitedResult.InvalidBody);
            Assert.Equal(unknown.InvalidBody, passwordResult.InvalidBody);
            Assert.Equal(unknown.LockedBody, invitedResult.LockedBody);
            Assert.Equal(unknown.LockedBody, passwordResult.LockedBody);
        }
        finally
        {
            await factory.DeleteUserAsync(active.Id, cancellationToken);
            await factory.DeleteUserAsync(invited.Id, cancellationToken);
            await factory.DeleteUserAsync(locked.Id, cancellationToken);
            await factory.DeleteUserAsync(lockingOnNextFailure.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_login_issues_absolute_secure_cookie_and_logout_revokes_the_server_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var client = factory.CreateAudienceClient(PublicAudience.Internal);
            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            Assert.NotNull(csrf?.Token);

            var loginStartedAt = DateTimeOffset.UtcNow;
            using var loginResponse = await PostLoginAsync(client, csrf!.Token, user.Email!, "Correct-password-1!", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
            Assert.True(loginResponse.Headers.TryGetValues("Set-Cookie", out var setCookieHeaders));
            var setCookie = setCookieHeaders!.Single(value =>
                value.StartsWith("__Host-Justina.Dashboard=", StringComparison.Ordinal));
            Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("domain=", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("expires=", setCookie, StringComparison.OrdinalIgnoreCase);

            var login = await loginResponse.Content.ReadFromJsonAsync<InternalLoginResponse>(cancellationToken);
            Assert.NotNull(login?.CsrfToken);
            Assert.InRange(
                login!.ExpiresAt,
                loginStartedAt.AddDays(30),
                DateTimeOffset.UtcNow.AddDays(30));
            var cookieExpires = Microsoft.Net.Http.Headers.SetCookieHeaderValue.Parse(setCookie).Expires;
            Assert.NotNull(cookieExpires);
            Assert.InRange(cookieExpires.Value, login.ExpiresAt.AddSeconds(-1), login.ExpiresAt);

            using var partnerClient = factory.CreateAudienceClient(PublicAudience.Partner);
            partnerClient.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", setCookie.Split(';')[0]);
            using var partnerSessionResponse = await partnerClient.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, partnerSessionResponse.StatusCode);

            using var sessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, sessionResponse.StatusCode);
            var session = await sessionResponse.Content.ReadFromJsonAsync<SessionResponse>(cancellationToken);
            Assert.Equal(IdentityAudiences.Internal, session?.Audience);
            Assert.Null(session?.PermissionsVersion);
            Assert.NotNull(session?.ExpiresAt);
            Assert.InRange(session!.ExpiresAt, login.ExpiresAt.AddTicks(-10), login.ExpiresAt.AddTicks(10));

            using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
            logout.Headers.Add("X-CSRF-Token", login!.CsrfToken);
            using var logoutResponse = await client.SendAsync(logout, cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
            Assert.True(logoutResponse.Headers.TryGetValues("Set-Cookie", out var logoutCookies));
            Assert.Contains(logoutCookies!, value =>
                value.StartsWith("__Host-Justina.Dashboard=", StringComparison.Ordinal));

            using var afterLogout = await client.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
            Assert.True(await factory.HasRevokedSessionAsync(user.Id, cancellationToken));
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Login_replacement_revokes_only_the_presented_session_and_its_push_bindings()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var previousUser = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var nextUser = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        try
        {
            using var browser = factory.CreateAudienceClient(PublicAudience.Internal);
            using var otherBrowser = factory.CreateAudienceClient(PublicAudience.Internal);
            var csrf = await browser.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            Assert.NotNull(csrf?.Token);
            using var firstLogin = await PostLoginAsync(browser, csrf!.Token, previousUser.Email!, "Correct-password-1!", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, firstLogin.StatusCode);
            Guid presentedSessionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                presentedSessionId = await db.AuthSessions.Where(item => item.UserId == previousUser.Id)
                    .OrderByDescending(item => item.CreatedAt).Select(item => item.Id).FirstAsync(cancellationToken);
                var now = DateTimeOffset.UtcNow;
                db.PushSubscriptions.Add(new Justina.Api.Features.Notifications.PushSubscription(
                    Guid.NewGuid(), previousUser.Id, IdentityAudiences.Internal, "https://dashboard.justina.test",
                    new string('a', 64), "protected-endpoint", "p256dh", "protected-auth", "test-key",
                    presentedSessionId, null, now));
                await db.SaveChangesAsync(cancellationToken);
            }

            var otherCsrf = await otherBrowser.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            using var otherLogin = await PostLoginAsync(otherBrowser, otherCsrf!.Token, previousUser.Email!, "Correct-password-1!", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, otherLogin.StatusCode);

            var replacementCsrf = await browser.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            using var replacement = await PostLoginAsync(browser, replacementCsrf!.Token, nextUser.Email!, "Correct-password-1!", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, replacement.StatusCode);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                Assert.NotNull(await db.AuthSessions.Where(item => item.Id == presentedSessionId)
                    .Select(item => item.RevokedAt).SingleAsync(cancellationToken));
                var binding = await db.PushSubscriptions.SingleAsync(item => item.AuthSessionId == presentedSessionId, cancellationToken);
                Assert.Equal(Justina.Api.Features.Notifications.PushSubscriptionStates.Revoked, binding.State);
                Assert.False(await db.AuthSessions.AnyAsync(item => item.UserId == previousUser.Id
                    && item.Id != presentedSessionId && item.RevokedAt != null, cancellationToken));
            }

            using var otherSession = await otherBrowser.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, otherSession.StatusCode);
        }
        finally
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                db.PushSubscriptions.RemoveRange(await db.PushSubscriptions.Where(item => item.UserId == previousUser.Id)
                    .ToArrayAsync(cancellationToken));
                await db.SaveChangesAsync(cancellationToken);
            }
            await factory.DeleteUserAsync(previousUser.Id, cancellationToken);
            await factory.DeleteUserAsync(nextUser.Id, cancellationToken);
        }
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(
        HttpClient client,
        string csrf,
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
        {
            Content = JsonContent.Create(new InternalLoginRequest(email, password))
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<(string InvalidBody, string LockedBody)> AssertFiveFailedLoginsAsync(
        HttpClient client,
        string csrf,
        string email,
        string password,
        bool varyEmailCase,
        CancellationToken cancellationToken)
    {
        string? invalidBody = null;
        string? lockedBody = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var attemptEmail = varyEmailCase && attempt % 2 == 1 ? email.ToUpperInvariant() : email;
            using var response = await PostLoginAsync(client, csrf, attemptEmail, password, cancellationToken);
            if (attempt < 4)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                var responseBody = NormalizeProblemDetails(
                    await response.Content.ReadAsStringAsync(cancellationToken));
                invalidBody ??= responseBody;
                Assert.Equal(invalidBody, responseBody);
                continue;
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.True(response.Headers.TryGetValues("Retry-After", out var retryAfter));
            Assert.True(int.TryParse(retryAfter!.Single(), out var retrySeconds));
            Assert.InRange(retrySeconds, 1, 300);
            lockedBody = NormalizeProblemDetails(
                await response.Content.ReadAsStringAsync(cancellationToken));
        }

        return (invalidBody!, lockedBody!);
    }

    private static string NormalizeProblemDetails(string body)
    {
        using var document = JsonDocument.Parse(body);
        var stableProperties = document.RootElement
            .EnumerateObject()
            .Where(property => !property.NameEquals("traceId"))
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToDictionary(property => property.Name, property => property.Value.Clone());
        return JsonSerializer.Serialize(stableProperties);
    }

    private static async Task<string?> ReadTitleAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null;
    }
}

internal sealed class AuthApiFactory : JustinaWebApplicationFactory
{
}
