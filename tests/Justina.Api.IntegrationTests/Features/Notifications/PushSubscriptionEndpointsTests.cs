using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Notifications;

[Collection(AuthApiTestCollection.Name)]
public sealed class PushSubscriptionEndpointsTests
{
    private const string ConfigurationPath = "/api/v1/notifications/push/configuration";
    private const string SubscriptionsPath = "/api/v1/notifications/push/subscriptions";
    private const string DatabaseRequirement =
        "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run push subscription route tests.";

    [Fact]
    public void Test_vapid_pairs_are_valid_distinct_and_loaded_after_base_factory_configuration()
    {
        var payload = Encoding.UTF8.GetBytes("Justina deterministic VAPID test key validation");
        using var internalKey = TestVapidKey.Internal.CreateEcdsa();
        using var partnerKey = TestVapidKey.Partner.CreateEcdsa();
        var internalSignature = internalKey.SignData(payload, HashAlgorithmName.SHA256);
        var partnerSignature = partnerKey.SignData(payload, HashAlgorithmName.SHA256);
        Assert.True(internalKey.VerifyData(payload, internalSignature, HashAlgorithmName.SHA256));
        Assert.True(partnerKey.VerifyData(payload, partnerSignature, HashAlgorithmName.SHA256));
        Assert.NotEqual(TestVapidKey.Internal.KeyId, TestVapidKey.Partner.KeyId);
        Assert.NotEqual(TestVapidKey.Internal.PublicKey, TestVapidKey.Partner.PublicKey);
        Assert.NotEqual(TestVapidKey.Internal.PrivateKey, TestVapidKey.Partner.PrivateKey);

        using var factory = new PushSubscriptionTestFactory();
        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        Assert.Equal(TestVapidKey.Internal.KeyId, configuration["Notifications:Push:Internal:Vapid:KeyId"]);
        Assert.Equal(TestVapidKey.Internal.PublicKey, configuration["Notifications:Push:Internal:Vapid:PublicKey"]);
        Assert.Equal("mailto:internal-push-tests@example.test",
            configuration["Notifications:Push:Internal:Vapid:Subject"]);
        Assert.Equal(TestVapidKey.Partner.KeyId, configuration["Notifications:Push:Partner:Vapid:KeyId"]);
        Assert.Equal(TestVapidKey.Partner.PublicKey, configuration["Notifications:Push:Partner:Vapid:PublicKey"]);
        Assert.Equal("mailto:partner-push-tests@example.test",
            configuration["Notifications:Push:Partner:Vapid:Subject"]);
        AssertConfiguredPrivateKey(
            configuration,
            "Notifications:Push:Internal:Vapid:PrivateKey",
            TestVapidKey.Internal.PrivateKey);
        AssertConfiguredPrivateKey(
            configuration,
            "Notifications:Push:Partner:Vapid:PrivateKey",
            TestVapidKey.Partner.PrivateKey);
    }

    [Theory]
    [InlineData(PublicAudience.Internal)]
    [InlineData(PublicAudience.Partner)]
    public async Task Configuration_requires_a_session_for_each_public_origin(PublicAudience audience)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        using var client = factory.CreateAudienceClient(audience);

        using var response = await client.GetAsync(ConfigurationPath, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(PublicAudience.Internal)]
    [InlineData(PublicAudience.Partner)]
    public async Task Mutating_subscription_route_rejects_csrf_before_parsing_json(PublicAudience audience)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        using var client = factory.CreateAudienceClient(audience);
        using var request = new HttpRequestMessage(HttpMethod.Put, SubscriptionsPath)
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A valid CSRF token is required.", await ReadTitleAsync(response, cancellationToken));
    }

    [Theory]
    [InlineData(PublicAudience.Internal)]
    [InlineData(PublicAudience.Partner)]
    public async Task Push_configuration_rejects_a_request_from_an_untrusted_origin(PublicAudience audience)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        using var client = factory.CreateAudienceClient(audience);
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", "https://attacker.example.test");

        using var response = await client.GetAsync(ConfigurationPath, cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("The request origin is not allowed.", await ReadTitleAsync(response, cancellationToken));
    }

    [Fact]
    public async Task Internal_session_cookie_does_not_authorize_the_partner_push_configuration()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var internalAccount = await CreateInternalAccountAsync(factory, cancellationToken);
        using var partnerClient = factory.CreateAudienceClient(PublicAudience.Partner);
        partnerClient.DefaultRequestHeaders.Add("Cookie", internalAccount.CookiePair);

        using var response = await partnerClient.GetAsync(ConfigurationPath, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(PublicAudience.Internal)]
    [InlineData(PublicAudience.Partner)]
    public async Task Authenticated_origin_can_read_its_configuration_and_manage_only_subscription_metadata(
        PublicAudience audience)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var account = await CreateAccountAsync(factory, audience, cancellationToken);

        using var configurationResponse = await account.Client.GetAsync(ConfigurationPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, configurationResponse.StatusCode);
        Assert.True(configurationResponse.Headers.CacheControl?.NoStore);
        var configurationBody = await configurationResponse.Content.ReadAsStringAsync(cancellationToken);
        using var configuration = JsonDocument.Parse(configurationBody);
        Assert.True(configuration.RootElement.TryGetProperty("available", out var availableValue));
        Assert.True(availableValue.ValueKind is JsonValueKind.True or JsonValueKind.False);
        Assert.DoesNotContain("private", configurationBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", configurationBody, StringComparison.OrdinalIgnoreCase);
        Assert.True(availableValue.GetBoolean());

        var vapidKeyId = configuration.RootElement.GetProperty("vapidKeyId").GetString();
        var expectedKey = TestVapidKey.For(audience);
        Assert.Equal(expectedKey.KeyId, vapidKeyId);
        Assert.Equal(expectedKey.PublicKey, configuration.RootElement.GetProperty("publicKey").GetString());
        Assert.False(configurationBody.Contains(expectedKey.PrivateKey, StringComparison.Ordinal),
            "The configuration response must not expose the private VAPID key.");
        var endpoint = NewEndpoint();
        var (p256dh, auth) = CreateSubscriptionKeys();
        using var putResponse = await PutSubscriptionAsync(
            account.Client,
            account.CsrfToken,
            endpoint,
            p256dh,
            auth,
            vapidKeyId!,
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);
        var registrationBody = await putResponse.Content.ReadAsStringAsync(cancellationToken);
        using var registration = JsonDocument.Parse(registrationBody);
        var subscriptionId = registration.RootElement.GetProperty("subscriptionId").GetGuid();

        using var listResponse = await account.Client.GetAsync(SubscriptionsPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var listBody = await listResponse.Content.ReadAsStringAsync(cancellationToken);
        using var listing = JsonDocument.Parse(listBody);
        Assert.Contains(subscriptionId.ToString("D"), listBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(endpoint, listBody, StringComparison.Ordinal);
        Assert.DoesNotContain(p256dh, listBody, StringComparison.Ordinal);
        Assert.DoesNotContain(auth, listBody, StringComparison.Ordinal);
        Assert.DoesNotContain("p256dh", listBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("auth", listBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("endpoint", listBody, StringComparison.OrdinalIgnoreCase);

        using var deleteResponse = await DeleteSubscriptionAsync(
            account.Client,
            account.CsrfToken,
            subscriptionId,
            cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        using var repeatedDeleteResponse = await DeleteSubscriptionAsync(
            account.Client,
            account.CsrfToken,
            subscriptionId,
            cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, repeatedDeleteResponse.StatusCode);
    }

    [Fact]
    public async Task Endpoint_association_is_exclusive_and_logout_revokes_the_binding_without_browser_unsubscribe()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var owner = await CreateInternalAccountAsync(factory, cancellationToken);
        await using var otherAccount = await CreateInternalAccountAsync(factory, cancellationToken);

        using var configurationResponse = await owner.Client.GetAsync(ConfigurationPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, configurationResponse.StatusCode);
        var configurationBody = await configurationResponse.Content.ReadAsStringAsync(cancellationToken);
        using var configuration = JsonDocument.Parse(configurationBody);
        Assert.True(configuration.RootElement.GetProperty("available").GetBoolean());
        var vapidKeyId = configuration.RootElement.GetProperty("vapidKeyId").GetString();
        Assert.Equal(TestVapidKey.Internal.KeyId, vapidKeyId);
        Assert.Equal(TestVapidKey.Internal.PublicKey, configuration.RootElement.GetProperty("publicKey").GetString());
        Assert.False(configurationBody.Contains(TestVapidKey.Internal.PrivateKey, StringComparison.Ordinal),
            "The configuration response must not expose the private VAPID key.");

        var endpoint = NewEndpoint();
        var (p256dh, auth) = CreateSubscriptionKeys();
        using var ownerPutResponse = await PutSubscriptionAsync(
            owner.Client,
            owner.CsrfToken,
            endpoint,
            p256dh,
            auth,
            vapidKeyId!,
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, ownerPutResponse.StatusCode);

        using var wrongSessionRequest = CreatePutRequest(endpoint, p256dh, auth, vapidKeyId!);
        wrongSessionRequest.Headers.Add("X-CSRF-Token", owner.CsrfToken);
        using var wrongSessionResponse = await otherAccount.Client.SendAsync(wrongSessionRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, wrongSessionResponse.StatusCode);
        Assert.Equal("A valid CSRF token is required.",
            await ReadTitleAsync(wrongSessionResponse, cancellationToken));

        using var conflictingPutResponse = await PutSubscriptionAsync(
            otherAccount.Client,
            otherAccount.CsrfToken,
            endpoint,
            p256dh,
            auth,
            vapidKeyId!,
            cancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, conflictingPutResponse.StatusCode);

        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutRequest.Headers.Add("X-CSRF-Token", owner.CsrfToken);
        using var logoutResponse = await owner.Client.SendAsync(logoutRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
        Assert.True(await factory.HasRevokedSessionAsync(owner.User.Id, cancellationToken));

        // No browser unsubscribe/DELETE is issued: logout must revoke the server binding by session.
        using var reassociationResponse = await PutSubscriptionAsync(
            otherAccount.Client,
            otherAccount.CsrfToken,
            endpoint,
            p256dh,
            auth,
            vapidKeyId!,
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, reassociationResponse.StatusCode);
    }

    [Fact]
    public async Task Delete_requires_csrf_and_cannot_revoke_another_accounts_subscription()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PushSubscriptionTestFactory();
        await RequireDatabaseAsync(factory, cancellationToken);
        await using var owner = await CreateInternalAccountAsync(factory, cancellationToken);
        await using var otherAccount = await CreateInternalAccountAsync(factory, cancellationToken);

        using var configurationResponse = await owner.Client.GetAsync(ConfigurationPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, configurationResponse.StatusCode);
        var configurationBody = await configurationResponse.Content.ReadAsStringAsync(cancellationToken);
        using var configuration = JsonDocument.Parse(configurationBody);
        Assert.True(configuration.RootElement.GetProperty("available").GetBoolean());
        Assert.Equal(TestVapidKey.Internal.KeyId, configuration.RootElement.GetProperty("vapidKeyId").GetString());
        var endpoint = NewEndpoint();
        var (p256dh, auth) = CreateSubscriptionKeys();
        using var putResponse = await PutSubscriptionAsync(
            owner.Client,
            owner.CsrfToken,
            endpoint,
            p256dh,
            auth,
            TestVapidKey.Internal.KeyId,
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);
        var registrationBody = await putResponse.Content.ReadAsStringAsync(cancellationToken);
        using var registration = JsonDocument.Parse(registrationBody);
        var subscriptionId = registration.RootElement.GetProperty("subscriptionId").GetGuid();

        using var missingCsrfRequest = CreateDeleteRequest(subscriptionId);
        using var missingCsrfResponse = await otherAccount.Client.SendAsync(missingCsrfRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrfResponse.StatusCode);
        Assert.Equal("A valid CSRF token is required.",
            await ReadTitleAsync(missingCsrfResponse, cancellationToken));

        using var invalidCsrfRequest = CreateDeleteRequest(subscriptionId, $"{otherAccount.CsrfToken}-invalid");
        using var invalidCsrfResponse = await otherAccount.Client.SendAsync(invalidCsrfRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, invalidCsrfResponse.StatusCode);
        Assert.Equal("A valid CSRF token is required.",
            await ReadTitleAsync(invalidCsrfResponse, cancellationToken));

        using var foreignDeleteResponse = await DeleteSubscriptionAsync(
            otherAccount.Client,
            otherAccount.CsrfToken,
            subscriptionId,
            cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, foreignDeleteResponse.StatusCode);

        using var ownerListResponse = await owner.Client.GetAsync(SubscriptionsPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, ownerListResponse.StatusCode);
        var ownerListBody = await ownerListResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains(subscriptionId.ToString("D"), ownerListBody, StringComparison.OrdinalIgnoreCase);

        using var stillAssociatedResponse = await PutSubscriptionAsync(
            otherAccount.Client,
            otherAccount.CsrfToken,
            endpoint,
            p256dh,
            auth,
            TestVapidKey.Internal.KeyId,
            cancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, stillAssociatedResponse.StatusCode);
    }

    private static async Task<TestAccount> CreateAccountAsync(
        JustinaWebApplicationFactory factory,
        PublicAudience audience,
        CancellationToken cancellationToken) => audience switch
    {
        PublicAudience.Internal => await CreateInternalAccountAsync(factory, cancellationToken),
        PublicAudience.Partner => await CreatePartnerAccountAsync(factory, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(audience))
    };

    private static async Task<TestAccount> CreateInternalAccountAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        await RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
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
            Assert.True(loginResponse.Headers.TryGetValues("Set-Cookie", out var cookies));
            var cookiePair = cookies!.Single(value =>
                value.StartsWith("__Host-Justina.Dashboard=", StringComparison.Ordinal)).Split(';')[0];
            return new TestAccount(factory, user, client, login.CsrfToken, cookiePair, PublicAudience.Internal);
        }
        catch
        {
            client.Dispose();
            await factory.DeleteUserAsync(user.Id, cancellationToken);
            throw;
        }
    }

    private static async Task<TestAccount> CreatePartnerAccountAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        await RequireDatabaseAsync(factory, cancellationToken);
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var actorAdminUserId = Guid.NewGuid();
        var email = $"push-{Guid.NewGuid():N}@example.test";
        var normalizedEmail = email.ToUpperInvariant();
        var sessionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        HttpClient? client = null;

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
                "Push Subscription Test Partner",
                PushSubscriptionTestData.CreateValidCpf(),
                new PartnerAddress("Rua Teste, 100", "São Paulo", "SP"),
                PartnerScope.Create([grant]),
                cancellationToken);
            var initialLevel = catalog.InitialAccessLevels[0];
            await administration.AddContactAsync(
                partnerId,
                contactId,
                "Push Subscription Test Contact",
                email,
                new ContactAccessSetup(
                    initialLevel.DefinitionId,
                    version: 1,
                    [new PermissionAdjustment(grant, isGranted: true)],
                    [JustinaAdministrationCatalog.MenuKeys.Leads]),
                actorAdminUserId,
                cancellationToken);

            var identityAdapter = services.GetRequiredService<HostIdentityAdapter>();
            var account = await identityAdapter.EnsurePartnerAccountAsync(
                partnerId,
                contactId,
                normalizedEmail,
                cancellationToken);
            var userManager = services.GetRequiredService<UserManager<AppIdentityUser>>();
            var user = await userManager.FindByIdAsync(account.IdentityUserId.ToString("D"))
                ?? throw new InvalidOperationException("The partner identity user was not provisioned.");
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
            var setCookies = ticketContext.Response.Headers["Set-Cookie"].ToArray();
            Assert.Single(setCookies);
            var setCookie = setCookies[0]
                ?? throw new InvalidOperationException("Partner authentication did not emit its session cookie.");
            var cookiePair = setCookie.Split(';')[0];

            client = factory.CreateAudienceClient(PublicAudience.Partner);
            client.DefaultRequestHeaders.Add("Cookie", cookiePair);
            var csrf = await GetCsrfAsync(client, cancellationToken);
            return new TestAccount(
                factory,
                user,
                client,
                csrf,
                cookiePair,
                PublicAudience.Partner,
                partnerId);
        }
    }

    private static async Task RequireDatabaseAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        Assert.SkipWhen(!factory.HasDatabase, DatabaseRequirement);
        await factory.MigrateAsync(cancellationToken);
    }

    private static void AssertConfiguredPrivateKey(
        IConfiguration configuration,
        string path,
        string expectedPrivateKey)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expectedPrivateKey));
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuration[path] ?? string.Empty));
        Assert.True(CryptographicOperations.FixedTimeEquals(expectedHash, actualHash),
            "The deterministic private VAPID key must be loaded into the test host.");
    }

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("/api/v1/auth/csrf", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csrf = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>(cancellationToken);
        Assert.NotNull(csrf?.Token);
        return csrf.Token;
    }

    private static async Task<HttpResponseMessage> PutSubscriptionAsync(
        HttpClient client,
        string csrfToken,
        string endpoint,
        string p256dh,
        string auth,
        string vapidKeyId,
        CancellationToken cancellationToken)
    {
        using var request = CreatePutRequest(endpoint, p256dh, auth, vapidKeyId);
        request.Headers.Add("X-CSRF-Token", csrfToken);
        return await client.SendAsync(request, cancellationToken);
    }

    private static HttpRequestMessage CreatePutRequest(
        string endpoint,
        string p256dh,
        string auth,
        string vapidKeyId) => new(HttpMethod.Put, SubscriptionsPath)
    {
        Content = JsonContent.Create(new
        {
            endpoint,
            expirationTime = (long?)null,
            keys = new { p256dh, auth },
            vapidKeyId
        })
    };

    private static async Task<HttpResponseMessage> DeleteSubscriptionAsync(
        HttpClient client,
        string csrfToken,
        Guid subscriptionId,
        CancellationToken cancellationToken)
    {
        using var request = CreateDeleteRequest(subscriptionId, csrfToken);
        return await client.SendAsync(request, cancellationToken);
    }

    private static HttpRequestMessage CreateDeleteRequest(Guid subscriptionId, string? csrfToken = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"{SubscriptionsPath}/{subscriptionId:D}");
        if (csrfToken is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrfToken);
        }

        return request;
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

    private static string NewEndpoint() => $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";

    private static async Task<string?> ReadTitleAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null;
    }

    private sealed class TestAccount(
        JustinaWebApplicationFactory factory,
        AppIdentityUser user,
        HttpClient client,
        string csrfToken,
        string cookiePair,
        PublicAudience audience,
        Guid? partnerId = null) : IAsyncDisposable
    {
        public AppIdentityUser User { get; } = user;
        public HttpClient Client { get; } = client;
        public string CsrfToken { get; } = csrfToken;
        public string CookiePair { get; } = cookiePair;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await DeletePushSubscriptionsAsync();
            if (audience == PublicAudience.Internal)
            {
                await factory.DeleteUserAsync(User.Id, CancellationToken.None);
                return;
            }

            await factory.DeleteUserAsync(User.Id, CancellationToken.None);
            await using var cleanupScope = factory.Services.CreateAsyncScope();
            var cleanup = cleanupScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var partnerAccountId = partnerId
                ?? throw new InvalidOperationException("A partner test account must have a partner ID.");
            cleanup.PartnerScopeGrants.RemoveRange(await cleanup.PartnerScopeGrants
                .Where(item => item.PartnerId == partnerAccountId)
                .ToListAsync());
            // Retain partner/contact records and their append-only access history.
            await cleanup.SaveChangesAsync();
        }

        private async Task DeletePushSubscriptionsAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            dbContext.PushSubscriptions.RemoveRange(await dbContext.PushSubscriptions
                .Where(item => item.UserId == User.Id)
                .ToListAsync());
            await dbContext.SaveChangesAsync();
        }
    }
}

internal sealed class PushSubscriptionTestFactory : JustinaWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        // This later provider makes the deterministic test key pair override base host settings.
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(TestVapidKey.Configuration));
    }
}

internal static class TestVapidKey
{
    public static readonly VapidTestKey Internal = new(
        "test-internal-vapid-v1",
        "BGsX0fLhLEJH-Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT-NC4v4af5uO5-tKfA-eFivOM1drMV7Oy7ZAaDe_UfU",
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAE");

    public static readonly VapidTestKey Partner = new(
        "test-partner-vapid-v1",
        "BHzyexiNA09-ilI4AwS1GsPAiWnid_IbNaYLSPxHZpl4B3dVENuO0EApPZrGn3Qw27p9reY86YIpngS3nSJ4c9E",
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAI");

    public static IReadOnlyDictionary<string, string?> Configuration { get; } = new Dictionary<string, string?>
    {
        ["Notifications:Push:Internal:Vapid:KeyId"] = Internal.KeyId,
        ["Notifications:Push:Internal:Vapid:PublicKey"] = Internal.PublicKey,
        ["Notifications:Push:Internal:Vapid:PrivateKey"] = Internal.PrivateKey,
        ["Notifications:Push:Internal:Vapid:Subject"] = "mailto:internal-push-tests@example.test",
        ["Notifications:Push:Partner:Vapid:KeyId"] = Partner.KeyId,
        ["Notifications:Push:Partner:Vapid:PublicKey"] = Partner.PublicKey,
        ["Notifications:Push:Partner:Vapid:PrivateKey"] = Partner.PrivateKey,
        ["Notifications:Push:Partner:Vapid:Subject"] = "mailto:partner-push-tests@example.test"
    };

    public static VapidTestKey For(PublicAudience audience) => audience switch
    {
        PublicAudience.Internal => Internal,
        PublicAudience.Partner => Partner,
        _ => throw new ArgumentOutOfRangeException(nameof(audience))
    };
}

internal sealed record VapidTestKey(string KeyId, string PublicKey, string PrivateKey)
{
    public ECDsa CreateEcdsa()
    {
        var publicKey = DecodeBase64Url(PublicKey);
        if (publicKey.Length != 65 || publicKey[0] != 0x04)
        {
            throw new InvalidOperationException("The deterministic VAPID test public key must be an uncompressed P-256 point.");
        }

        return ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = publicKey[1..33],
                Y = publicKey[33..65]
            },
            D = DecodeBase64Url(PrivateKey)
        });
    }

    private static byte[] DecodeBase64Url(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '='));
    }
}

internal static class PushSubscriptionTestData
{
    public static string CreateValidCpf()
    {
        var firstNineDigits = Random.Shared.Next(100_000_000, 1_000_000_000)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var firstCheckDigit = CheckDigit(firstNineDigits, [10, 9, 8, 7, 6, 5, 4, 3, 2]);
        var firstTenDigits = $"{firstNineDigits}{firstCheckDigit}";
        return $"{firstTenDigits}{CheckDigit(firstTenDigits, [11, 10, 9, 8, 7, 6, 5, 4, 3, 2])}";
    }

    private static int CheckDigit(string digits, IReadOnlyList<int> weights)
    {
        var remainder = digits.Select((digit, index) => (digit - '0') * weights[index]).Sum() % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }
}
