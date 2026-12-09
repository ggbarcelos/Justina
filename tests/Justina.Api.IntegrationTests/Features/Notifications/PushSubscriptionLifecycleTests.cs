using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Notifications;

[Collection(AuthApiTestCollection.Name)]
public sealed class PushSubscriptionLifecycleTests
{
    private const string SubscriptionsPath = "/api/v1/notifications/push/subscriptions";
    private const string DatabaseRequirement =
        "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run push subscription lifecycle tests.";

    [Fact]
    public async Task Logout_revokes_only_the_subscription_bound_to_the_validated_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var account = await CreateInternalAccountAsync(factory, cancellationToken);

        var subscriptionId = await RegisterAsync(account, cancellationToken);
        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutRequest.Headers.Add("X-CSRF-Token", account.CsrfToken);
        using var logoutResponse = await account.Client.SendAsync(logoutRequest, cancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var subscription = await dbContext.PushSubscriptions.AsNoTracking()
            .SingleAsync(item => item.Id == subscriptionId, cancellationToken);
        var session = await dbContext.AuthSessions.AsNoTracking()
            .SingleAsync(item => item.UserId == account.User.Id, cancellationToken);

        Assert.Equal(PushSubscriptionStates.Revoked, subscription.State);
        Assert.NotNull(subscription.RevokedAt);
        Assert.NotNull(session.RevokedAt);
        Assert.Equal(subscription.RevokedAt, session.RevokedAt);
    }

    [Fact]
    public async Task Concurrent_registration_and_logout_leave_no_active_subscription_for_the_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var account = await CreateInternalAccountAsync(factory, cancellationToken);

        Guid sessionId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            sessionId = await dbContext.AuthSessions
                .Where(item => item.UserId == account.User.Id)
                .Select(item => item.Id)
                .SingleAsync(cancellationToken);
        }

        var connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES")!;
        var contextOptions = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using var lockContext = new JustinaDbContext(contextOptions);
        await using var heldTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
        var lockedSessionId = await lockContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM justina.auth_sessions
                WHERE id = {sessionId}
                FOR UPDATE
                """)
            .SingleAsync(cancellationToken);
        Assert.Equal(sessionId, lockedSessionId);

        using var registrationRequest = CreateRegistrationRequest(account);
        var registrationTask = account.Client.SendAsync(registrationRequest, cancellationToken);
        await WaitForSessionLockWaitAsync(contextOptions, minimumWaiters: 1, cancellationToken);

        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutRequest.Headers.Add("X-CSRF-Token", account.CsrfToken);
        var logoutTask = account.Client.SendAsync(logoutRequest, cancellationToken);
        await WaitForSessionLockWaitAsync(contextOptions, minimumWaiters: 2, cancellationToken);

        await heldTransaction.CommitAsync(cancellationToken);
        using var registrationResponse = await registrationTask;
        using var logoutResponse = await logoutTask;

        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
        Assert.Contains(registrationResponse.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        Assert.Empty(await verifyContext.PushSubscriptions.AsNoTracking()
            .Where(item => item.AuthSessionId == sessionId && item.State == PushSubscriptionStates.Active)
            .ToArrayAsync(cancellationToken));
    }

    [Fact]
    public async Task Blocking_an_internal_user_revokes_sessions_and_push_subscriptions_atomically()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var administrator = await CreateInternalAccountAsync(factory, cancellationToken);
        await using var account = await CreateInternalAccountAsync(factory, cancellationToken, administrator: false);

        var subscriptionId = await RegisterAsync(account, cancellationToken);
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/v1/users/{account.User.AdminUserId:D}")
        {
            Content = JsonContent.Create(new { expectedRevision = 1, state = "blocked" })
        };
        request.Headers.Add("X-CSRF-Token", administrator.CsrfToken);

        using var response = await administrator.Client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var subscription = await dbContext.PushSubscriptions.AsNoTracking()
            .SingleAsync(item => item.Id == subscriptionId, cancellationToken);
        var session = await dbContext.AuthSessions.AsNoTracking()
            .SingleAsync(item => item.UserId == account.User.Id, cancellationToken);
        var adminUser = await dbContext.AdminUsers.AsNoTracking()
            .SingleAsync(item => item.Id == account.User.AdminUserId, cancellationToken);

        Assert.Equal("blocked", adminUser.State);
        Assert.Equal(PushSubscriptionStates.Revoked, subscription.State);
        Assert.NotNull(session.RevokedAt);
        Assert.Equal(session.RevokedAt, subscription.RevokedAt);
    }

    [Fact]
    public async Task Blocking_a_partner_contact_revokes_its_sessions_and_push_subscriptions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var contact = await CreatePartnerContactAsync(factory, cancellationToken);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var administration = scope.ServiceProvider.GetRequiredService<AdministrationService>();
            await administration.BlockContactAsync(
                contact.PartnerId,
                contact.ContactId,
                expectedContactRevision: contact.ContactRevision,
                contact.ActorAdminUserId,
                cancellationToken);
        }

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var dbContext = verifyScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var persistedContact = await dbContext.PartnerContacts.AsNoTracking()
            .SingleAsync(item => item.Id == contact.ContactId, cancellationToken);
        var subscription = await dbContext.PushSubscriptions.AsNoTracking()
            .SingleAsync(item => item.Id == contact.SubscriptionId, cancellationToken);
        var session = await dbContext.AuthSessions.AsNoTracking()
            .SingleAsync(item => item.Id == contact.SessionId, cancellationToken);

        Assert.Equal("blocked", persistedContact.State);
        Assert.Equal(PushSubscriptionStates.Revoked, subscription.State);
        Assert.NotNull(session.RevokedAt);
        Assert.Equal(session.RevokedAt, subscription.RevokedAt);
    }

    private static async Task<TestAccount> CreateInternalAccountAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken,
        bool administrator = true)
    {
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: administrator);
        var client = factory.CreateAudienceClient(PublicAudience.Internal);
        try
        {
            var anonymousCsrf = await GetCsrfAsync(client, cancellationToken);
            using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
            {
                Content = JsonContent.Create(new InternalLoginRequest(user.Email, "Correct-password-1!"))
            };
            loginRequest.Headers.Add("X-CSRF-Token", anonymousCsrf);
            using var loginResponse = await client.SendAsync(loginRequest, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
            var login = await loginResponse.Content.ReadFromJsonAsync<InternalLoginResponse>(cancellationToken);
            Assert.NotNull(login?.CsrfToken);
            return new TestAccount(factory, user, client, login.CsrfToken);
        }
        catch
        {
            client.Dispose();
            await factory.DeleteUserAsync(user.Id, cancellationToken);
            throw;
        }
    }

    private static async Task<Guid> RegisterAsync(TestAccount account, CancellationToken cancellationToken)
    {
        using var request = CreateRegistrationRequest(account);

        using var response = await account.Client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("subscriptionId").GetGuid();
    }

    private static HttpRequestMessage CreateRegistrationRequest(TestAccount account)
    {
        var (p256dh, auth) = CreateSubscriptionKeys();
        var request = new HttpRequestMessage(HttpMethod.Put, SubscriptionsPath)
        {
            Content = JsonContent.Create(new
            {
                endpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}",
                expirationTime = (long?)null,
                keys = new { p256dh, auth },
                vapidKeyId = TestVapidKey.Internal.KeyId
            })
        };
        request.Headers.Add("X-CSRF-Token", account.CsrfToken);
        return request;
    }

    private static async Task WaitForSessionLockWaitAsync(
        DbContextOptions<JustinaDbContext> contextOptions,
        int minimumWaiters,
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
                        AND query ILIKE '%auth_sessions%'
                    """)
                .SingleAsync(cancellationToken);
            if (waitingCount >= minimumWaiters)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
        }

        throw new TimeoutException($"Expected at least {minimumWaiters} API request(s) waiting on an auth session row lock.");
    }

    private static async Task<PartnerContactFixture> CreatePartnerContactAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var actorAdminUserId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var email = $"push-lifecycle-{Guid.NewGuid():N}@example.test";
        var now = DateTimeOffset.UtcNow;
        AppIdentityUser user;
        Guid subscriptionId;
        long contactRevision;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            var dbContext = services.GetRequiredService<JustinaDbContext>();
            var catalog = services.GetRequiredService<JustinaAdministrationCatalog>();
            var administration = services.GetRequiredService<AdministrationService>();
            var grant = catalog.Actions.First(action => action.IsEnabled && action.IsPartnerAssignable).Grant;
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
                "Push Lifecycle Test Partner",
                PushSubscriptionTestData.CreateValidCpf(),
                new PartnerAddress("Rua Teste, 100", "São Paulo", "SP"),
                PartnerScope.Create([grant]),
                cancellationToken);
            var initialLevel = catalog.InitialAccessLevels[0];
            var partnerContact = await administration.AddContactAsync(
                partnerId,
                contactId,
                "Push Lifecycle Test Contact",
                email,
                new ContactAccessSetup(
                    initialLevel.DefinitionId,
                    version: 1,
                    [new PermissionAdjustment(grant, isGranted: true)],
                    [JustinaAdministrationCatalog.MenuKeys.Leads]),
                actorAdminUserId,
                cancellationToken);
            contactRevision = partnerContact.AccessRevision;

            var identityAdapter = services.GetRequiredService<HostIdentityAdapter>();
            var identityAccount = await identityAdapter.EnsurePartnerAccountAsync(
                partnerId,
                contactId,
                email.ToUpperInvariant(),
                cancellationToken);
            var userManager = services.GetRequiredService<UserManager<AppIdentityUser>>();
            user = await userManager.FindByIdAsync(identityAccount.IdentityUserId.ToString("D"))
                ?? throw new InvalidOperationException("The partner test identity was not provisioned.");
            user.EmailConfirmed = true;
            var update = await userManager.UpdateAsync(user);
            Assert.True(update.Succeeded, string.Join(", ", update.Errors.Select(error => error.Code)));

            dbContext.AuthSessions.Add(new AuthSession(
                sessionId,
                user.Id,
                IdentityAudiences.Partner,
                now,
                now.AddHours(8),
                partnerId));
            var endpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";
            subscriptionId = Guid.NewGuid();
            dbContext.PushSubscriptions.Add(new PushSubscription(
                subscriptionId,
                user.Id,
                IdentityAudiences.Partner,
                "https://partner.justina.test",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint))).ToLowerInvariant(),
                "protected-endpoint",
                "browser-public-key",
                "protected-auth",
                TestVapidKey.Partner.KeyId,
                sessionId,
                expirationTime: null,
                now));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return new PartnerContactFixture(
            factory,
            user,
            partnerId,
            contactId,
            actorAdminUserId,
            contactRevision,
            sessionId,
            subscriptionId);
    }

    private static async Task RequireDatabaseAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        Assert.SkipWhen(!factory.HasDatabase, DatabaseRequirement);
        await factory.MigrateAsync(cancellationToken);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("/api/v1/auth/csrf", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csrf = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>(cancellationToken);
        Assert.NotNull(csrf?.Token);
        return csrf.Token;
    }

    private static (string P256dh, string Auth) CreateSubscriptionKeys()
    {
        using var clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var point = clientKey.ExportParameters(includePrivateParameters: false).Q;
        var publicKey = new byte[65];
        publicKey[0] = 0x04;
        point.X!.CopyTo(publicKey, 1);
        point.Y!.CopyTo(publicKey, 33);
        return (EncodeBase64Url(publicKey), EncodeBase64Url(RandomNumberGenerator.GetBytes(16)));
    }

    private static string EncodeBase64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class TestAccount(
        JustinaWebApplicationFactory factory,
        AppIdentityUser user,
        HttpClient client,
        string csrfToken) : IAsyncDisposable
    {
        public AppIdentityUser User { get; } = user;
        public HttpClient Client { get; } = client;
        public string CsrfToken { get; } = csrfToken;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                dbContext.PushSubscriptions.RemoveRange(await dbContext.PushSubscriptions
                    .Where(item => item.UserId == User.Id)
                    .ToListAsync());
                await dbContext.SaveChangesAsync();
            }

            await factory.DeleteUserAsync(User.Id, CancellationToken.None);
        }
    }

    private sealed class PartnerContactFixture(
        JustinaWebApplicationFactory factory,
        AppIdentityUser user,
        Guid partnerId,
        Guid contactId,
        Guid actorAdminUserId,
        long contactRevision,
        Guid sessionId,
        Guid subscriptionId) : IAsyncDisposable
    {
        public Guid PartnerId { get; } = partnerId;
        public Guid ContactId { get; } = contactId;
        public Guid ActorAdminUserId { get; } = actorAdminUserId;
        public long ContactRevision { get; } = contactRevision;
        public Guid SessionId { get; } = sessionId;
        public Guid SubscriptionId { get; } = subscriptionId;

        public async ValueTask DisposeAsync()
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                dbContext.PushSubscriptions.RemoveRange(await dbContext.PushSubscriptions
                    .Where(item => item.UserId == user.Id)
                    .ToListAsync());
                await dbContext.SaveChangesAsync();
            }

            await factory.DeleteUserAsync(user.Id, CancellationToken.None);

            await using var cleanupScope = factory.Services.CreateAsyncScope();
            var cleanup = cleanupScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            // Retain the partner/contact and immutable access history. The identity,
            // sessions, subscriptions, and partner-wide grants are removed below.
            cleanup.PartnerScopeGrants.RemoveRange(await cleanup.PartnerScopeGrants
                .Where(item => item.PartnerId == PartnerId).ToListAsync());
            await cleanup.SaveChangesAsync();
        }
    }
}
