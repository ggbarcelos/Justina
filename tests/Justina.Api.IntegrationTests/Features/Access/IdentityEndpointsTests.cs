using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.Features.Notifications;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class IdentityEndpointsTests
{
    [Fact]
    public async Task Dashboard_code_is_single_use_and_issues_a_shorter_session_than_password()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "Requires isolated PostgreSQL.");
        await factory.MigrateAsync(ct);
        var user = await factory.CreateUserAsync(true, ct);
        using var dashboard = factory.CreateAudienceClient(PublicAudience.Internal);
        using var partner = factory.CreateAudienceClient(PublicAudience.Partner);

        var request = "/api/v1/auth/internal-code/request";
        var verify = "/api/v1/auth/internal-code/verify";
        using var wrongHost = await PostJsonAsync(partner, request, await GetCsrfAsync(partner, ct), new { email = user.Email }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongHost.StatusCode);
        using var requested = await PostJsonAsync(dashboard, request, await GetCsrfAsync(dashboard, ct), new { email = user.Email }, ct);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        string code;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var delivery = await db.IdentityMessageDeliveries.SingleAsync(item => item.UserId == user.Id &&
                item.Purpose == IdentityMessagePurposes.InternalAccessCode, ct);
            using var message = JsonDocument.Parse(scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>()
                .Unprotect(delivery.ProtectedEnvelope!));
            code = message.RootElement.GetProperty("Code").GetString()!;
        }

        var credential = new { email = user.Email, code };
        using var accepted = await PostJsonAsync(dashboard, verify, await GetCsrfAsync(dashboard, ct), credential, ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var codeSession = await accepted.Content.ReadFromJsonAsync<PartnerLoginResponse>(ct);
        Assert.Equal(IdentityAudiences.Internal, codeSession!.Audience);
        using var replay = await PostJsonAsync(dashboard, verify, await GetCsrfAsync(dashboard, ct), credential, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        using var password = await PostJsonAsync(dashboard, "/api/v1/auth/internal/login", await GetCsrfAsync(dashboard, ct),
            new { email = user.Email, password = "Correct-password-1!" }, ct);
        Assert.Equal(HttpStatusCode.OK, password.StatusCode);
        var passwordSession = await password.Content.ReadFromJsonAsync<InternalLoginResponse>(ct);
        Assert.True(passwordSession!.ExpiresAt > codeSession.ExpiresAt.AddDays(1));
    }

    [Fact]
    public async Task Only_superadmin_can_assign_and_invite_administrative_access()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "Requires isolated PostgreSQL.");
        await factory.MigrateAsync(ct);
        var actor = await factory.CreateUserAsync(true, ct);
        var target = await factory.CreateUserAsync(true, ct, administrator: false);
        using var dashboard = factory.CreateAudienceClient(PublicAudience.Internal);
        using var login = await PostJsonAsync(dashboard, "/api/v1/auth/internal/login", await GetCsrfAsync(dashboard, ct),
            new { email = actor.Email, password = "Correct-password-1!" }, ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var csrf = await GetCsrfAsync(dashboard, ct);
        var invite = new { name = "Admin de teste", email = $"admin-{Guid.NewGuid():N}@example.test", level = "administrator" };
        using var forbidden = await PostJsonAsync(dashboard, "/api/v1/users", csrf, invite, ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        async Task<HttpStatusCode> SetLevelAsync()
        {
            using var req = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/users/{target.AdminUserId:D}/administrative-access");
            req.Headers.Add("X-CSRF-Token", csrf);
            req.Content = JsonContent.Create(new { expectedRevision = 1, level = "superadmin" });
            using var response = await dashboard.SendAsync(req, ct);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await SetLevelAsync());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(actor.Id.ToString()))!, "superadmin")).Succeeded);
        }
        Assert.Equal(HttpStatusCode.OK, await SetLevelAsync());
        Assert.Equal(HttpStatusCode.Conflict, await SetLevelAsync());
        using var created = await PostJsonAsync(dashboard, "/api/v1/users", csrf, invite, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
            var stored = (await users.FindByIdAsync(target.Id.ToString()))!;
            Assert.True(await users.IsInRoleAsync(stored, "administrator"));
            Assert.True(await users.IsInRoleAsync(stored, "superadmin"));
            Assert.True(await users.IsInRoleAsync((await users.FindByEmailAsync(invite.email))!, "administrator"));
        }
    }

    [Fact]
    public async Task Partner_otp_replacement_revokes_only_the_presented_session_and_subscription()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Partner Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var actor = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var email = $"partner-takeover-{contactId:N}@example.test";
        Guid? partnerIdentityUserId = null;
        var now = DateTimeOffset.UtcNow;
        var readLead = new PermissionGrant(JustinaAdministrationCatalog.ModuleKeys.Leads,
            JustinaAdministrationCatalog.ResourceKeys.Lead, JustinaAdministrationCatalog.ActionKeys.ReadLead);
        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var administration = scope.ServiceProvider.GetRequiredService<AdministrationService>();
                var catalog = scope.ServiceProvider.GetRequiredService<JustinaAdministrationCatalog>();
                await administration.RegisterIndividualPartnerAsync(partnerId, "OTP takeover test", NewValidCpf(),
                    new PartnerAddress("Rua Teste, 100", "São Paulo", "SP"), PartnerScope.Create([readLead]), cancellationToken);
                var level = catalog.InitialAccessLevels[0];
                await administration.AddContactAsync(partnerId, contactId, "OTP takeover contact", email,
                    new ContactAccessSetup(level.DefinitionId, 1, [new PermissionAdjustment(readLead, true)],
                        [JustinaAdministrationCatalog.MenuKeys.Leads]), actor.AdminUserId, cancellationToken);
            }

            using var browser = factory.CreateAudienceClient(PublicAudience.Partner);
            using var otherBrowser = factory.CreateAudienceClient(PublicAudience.Partner);
            await CreatePartnerSessionAsync(browser, email, factory, cancellationToken);
            Guid identityUserId;
            Guid presentedSessionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                identityUserId = await db.Users.Where(item => item.Email == email).Select(item => item.Id).SingleAsync(cancellationToken);
                partnerIdentityUserId = identityUserId;
                presentedSessionId = await db.AuthSessions.Where(item => item.UserId == identityUserId
                    && item.Audience == IdentityAudiences.Partner && item.RevokedAt == null)
                    .Select(item => item.Id).SingleAsync(cancellationToken);
                db.PushSubscriptions.Add(new PushSubscription(Guid.NewGuid(), identityUserId, IdentityAudiences.Partner,
                    "https://partner.justina.test", new string('c', 64), "encrypted", "p256dh", "encrypted", "test-key",
                    presentedSessionId, null, now));
                await db.SaveChangesAsync(cancellationToken);
            }

            await CreatePartnerSessionAsync(otherBrowser, email, factory, cancellationToken);
            await CreatePartnerSessionAsync(browser, email, factory, cancellationToken);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var oldSession = await db.AuthSessions.SingleAsync(item => item.Id == presentedSessionId, cancellationToken);
                Assert.NotNull(oldSession.RevokedAt);
                var binding = await db.PushSubscriptions.SingleAsync(item => item.AuthSessionId == presentedSessionId, cancellationToken);
                Assert.Equal(PushSubscriptionStates.Revoked, binding.State);
                Assert.Equal(2, await db.AuthSessions.CountAsync(item => item.UserId == identityUserId
                    && item.Audience == IdentityAudiences.Partner && item.RevokedAt == null, cancellationToken));
            }

            using var otherSession = await otherBrowser.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, otherSession.StatusCode);
            const string partnerPassword = "Partner-password-1!";
            var change = new { newPassword = partnerPassword, confirmPassword = partnerPassword };
            using var saved = await PostJsonAsync(browser, "/api/v1/auth/password", await GetCsrfAsync(browser, cancellationToken), change, cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
            using var oldSessionResponse = await otherBrowser.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, oldSessionResponse.StatusCode);

            using var signedIn = await PostJsonAsync(browser, "/api/v1/auth/partner/password-login",
                await GetCsrfAsync(browser, cancellationToken), new { email, password = partnerPassword }, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
            using var missingCurrent = await PostJsonAsync(browser, "/api/v1/auth/password", await GetCsrfAsync(browser, cancellationToken),
                new { newPassword = "New-partner-password-2!", confirmPassword = "New-partner-password-2!" }, cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, missingCurrent.StatusCode);
            using var changed = await PostJsonAsync(browser, "/api/v1/auth/password", await GetCsrfAsync(browser, cancellationToken),
                new { currentPassword = partnerPassword, newPassword = "New-partner-password-2!", confirmPassword = "New-partner-password-2!" }, cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        }
        finally
        {
            if (partnerIdentityUserId is Guid identityId)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                db.PushSubscriptions.RemoveRange(await db.PushSubscriptions.Where(item => item.UserId == identityId)
                    .ToArrayAsync(cancellationToken));
                await db.SaveChangesAsync(cancellationToken);
            }
            await factory.DeleteUserAsync(actor.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Unknown_partner_email_returns_not_found_without_creating_a_user_or_delivery()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run partner-code request tests.");
        await factory.MigrateAsync(cancellationToken);
        var email = $"missing-{Guid.NewGuid():N}@example.test";
        using var client = factory.CreateAudienceClient(PublicAudience.Partner);
        var csrf = await GetCsrfAsync(client, cancellationToken);
        using var response = await PostJsonAsync(client, "/api/v1/auth/partner-code/request", csrf, new { email }, cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>().FindByEmailAsync(email));
        Assert.False(await db.IdentityMessageDeliveries.AnyAsync(item => item.RecipientEmail == email, cancellationToken));
    }

    [Fact]
    public async Task Mixed_case_partner_code_requests_persist_encrypted_intent_and_reissues_remain_neutral()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run partner-code request tests.");
        await factory.MigrateAsync(cancellationToken);

        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var email = $"Partner-Request-{contactId:N}@Example.Test";
        var now = DateTimeOffset.UtcNow;
        var createLead = new PermissionGrant(
            JustinaAdministrationCatalog.ModuleKeys.Leads,
            JustinaAdministrationCatalog.ResourceKeys.Lead,
            JustinaAdministrationCatalog.ActionKeys.CreateLead);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var administration = scope.ServiceProvider.GetRequiredService<AdministrationService>();
            var catalog = scope.ServiceProvider.GetRequiredService<JustinaAdministrationCatalog>();
            dbContext.AdminUsers.Add(new AdminUserEntity(
                actorId,
                AdministrativeAudiences.Internal,
                "active",
                partnerContactId: null,
                revision: 1,
                createdAt: now,
                updatedAt: now));
            await dbContext.SaveChangesAsync(cancellationToken);
            await administration.RegisterIndividualPartnerAsync(
                partnerId,
                "Partner Code Reissue Test",
                NewValidCpf(),
                new PartnerAddress("Rua Teste, 100", "São Paulo", "SP"),
                PartnerScope.Create([createLead]),
                cancellationToken);
            var initialLevel = catalog.InitialAccessLevels[0];
            await administration.AddContactAsync(
                partnerId,
                contactId,
                "Partner Code Reissue Contact",
                email,
                new ContactAccessSetup(
                    initialLevel.DefinitionId,
                    version: 1,
                    [new PermissionAdjustment(createLead, isGranted: true)],
                    [JustinaAdministrationCatalog.MenuKeys.Leads]),
                actorId,
                cancellationToken);
        }

        using var client = factory.CreateAudienceClient(PublicAudience.Partner);
        var csrf = await GetCsrfAsync(client, cancellationToken);
        using var firstResponse = await PostJsonAsync(client,
            "/api/v1/auth/partner-code/request",
            csrf,
            new { email },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);

        DateTimeOffset lastFailedAt;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var contact = await dbContext.PartnerContacts.SingleAsync(item => item.Id == contactId, cancellationToken);
            var code = await dbContext.PartnerAccessCodes.SingleAsync(
                item => item.NormalizedEmail == email.ToUpperInvariant() && item.RevokedAt == null,
                cancellationToken);
            var identityUser = await dbContext.Users.SingleAsync(item => item.Id == code.UserId, cancellationToken);
            Assert.Equal(email.ToLowerInvariant(), contact.NormalizedEmail);
            Assert.Equal(email.ToUpperInvariant(), identityUser.NormalizedEmail);

            var delivery = await dbContext.IdentityMessageDeliveries.SingleAsync(
                item => item.UserId == identityUser.Id && item.Purpose == IdentityMessagePurposes.PartnerAccessCode,
                cancellationToken);
            Assert.Equal(email.ToLowerInvariant(), delivery.RecipientEmail);
            Assert.NotNull(delivery.ProtectedEnvelope);

            var protector = scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>();
            var message = protector.Unprotect(delivery.ProtectedEnvelope);
            Assert.NotEqual(message, delivery.ProtectedEnvelope);
            using var messageDocument = JsonDocument.Parse(message);
            var messageRoot = messageDocument.RootElement;
            Assert.Equal(email.ToLowerInvariant(), messageRoot.GetProperty("Recipient").GetString());
            var issuedCode = messageRoot.GetProperty("Code").GetString();
            Assert.False(string.IsNullOrWhiteSpace(issuedCode));
            Assert.True(scope.ServiceProvider.GetRequiredService<PartnerAccessCodeHasher>().Verify(code, issuedCode!));

            Assert.False(code.TryRecordFailure(DateTimeOffset.UtcNow));
            await dbContext.SaveChangesAsync(cancellationToken);
            Assert.Equal(1, code.FailedAttempts);
            Assert.NotNull(code.LastFailedAt);
            lastFailedAt = code.LastFailedAt.Value;
        }

        var concurrentResponses = await Task.WhenAll(
            PostJsonAsync(client, "/api/v1/auth/partner-code/request", csrf, new { email }, cancellationToken),
            PostJsonAsync(client, "/api/v1/auth/partner-code/request", csrf, new { email }, cancellationToken));
        try
        {
            Assert.All(concurrentResponses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        }
        finally
        {
            foreach (var response in concurrentResponses)
            {
                response.Dispose();
            }
        }

        Guid latestCodeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var latestCode = await dbContext.PartnerAccessCodes
                .Where(item => item.NormalizedEmail == email.ToUpperInvariant())
                .OrderByDescending(item => item.IssuedAt)
                .FirstAsync(cancellationToken);
            Assert.Equal(1, latestCode.FailedAttempts);
            Assert.NotNull(latestCode.LastFailedAt);
            Assert.InRange(latestCode.LastFailedAt.Value, lastFailedAt.AddTicks(-10), lastFailedAt.AddTicks(10));
            latestCodeId = latestCode.Id;

            // Backdate the persisted failure to the exact cooldown boundary so the next
            // reissue exercises the database-loaded reset path without waiting 15 minutes.
            var cooldownBoundary = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(15);
            await dbContext.Database.ExecuteSqlAsync(
                $"UPDATE justina.partner_access_codes SET last_failed_at = {cooldownBoundary} WHERE id = {latestCodeId}",
                cancellationToken);
        }

        using var cooledDownResponse = await PostJsonAsync(client,
            "/api/v1/auth/partner-code/request",
            csrf,
            new { email },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, cooledDownResponse.StatusCode);
        string latestIssuedCode;
        Guid expectedAdminUserId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var latestCode = await dbContext.PartnerAccessCodes
                .Where(item => item.NormalizedEmail == email.ToUpperInvariant())
                .OrderByDescending(item => item.IssuedAt)
                .FirstAsync(cancellationToken);
            Assert.Equal(0, latestCode.FailedAttempts);
            Assert.Null(latestCode.LastFailedAt);

            var identityUser = await dbContext.Users.SingleAsync(item => item.Id == latestCode.UserId, cancellationToken);
            expectedAdminUserId = identityUser.AdminUserId;
            var delivery = await dbContext.IdentityMessageDeliveries.SingleAsync(
                item => item.UserId == identityUser.Id
                    && item.Purpose == IdentityMessagePurposes.PartnerAccessCode
                    && item.CancelledAt == null
                    && item.AcceptedAt == null
                    && item.ExpiredAt == null,
                cancellationToken);
            Assert.NotNull(delivery.ProtectedEnvelope);
            var protector = scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>();
            using var messageDocument = JsonDocument.Parse(protector.Unprotect(delivery.ProtectedEnvelope));
            latestIssuedCode = messageDocument.RootElement.GetProperty("Code").GetString()!;
            Assert.True(scope.ServiceProvider.GetRequiredService<PartnerAccessCodeHasher>().Verify(latestCode, latestIssuedCode));
        }

        using var verifyResponse = await PostJsonAsync(client,
            "/api/v1/auth/partner-code/verify",
            csrf,
            new { email, code = latestIssuedCode },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
        var partnerLogin = await verifyResponse.Content.ReadFromJsonAsync<PartnerLoginResponse>(cancellationToken);
        Assert.Equal(expectedAdminUserId, partnerLogin?.User.Id);
        Assert.NotNull(partnerLogin?.CsrfToken);

        using var partnerSessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, partnerSessionResponse.StatusCode);
        Assert.True(partnerSessionResponse.Headers.CacheControl?.NoStore);
        var partnerSession = await partnerSessionResponse.Content.ReadFromJsonAsync<SessionResponse>(cancellationToken);
        Assert.NotNull(partnerSession?.PermissionsVersion);
        Assert.Equal(
            new[] { JustinaAdministrationCatalog.MenuKeys.Leads },
            partnerSession?.VisibleMenus);
    }

    [Fact]
    public async Task Internal_session_and_actor_status_reject_a_blocked_admin_identity()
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
            var csrf = await GetCsrfAsync(client, cancellationToken);
            using var loginResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/login",
                csrf,
                new { email = user.Email, password = "Correct-password-1!" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

            using var activeSessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, activeSessionResponse.StatusCode);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                const string blockedState = "blocked";
                await dbContext.Database.ExecuteSqlAsync(
                    $"UPDATE justina.admin_users SET state = {blockedState} WHERE id = {user.AdminUserId}",
                    cancellationToken);
                var actorStatus = scope.ServiceProvider.GetRequiredService<IInternalActorStatusReader>();
                Assert.False(await actorStatus.IsActiveInternalActorAsync(
                    user.Id,
                    DateTimeOffset.UtcNow,
                    cancellationToken));
            }

            using var blockedSessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, blockedSessionResponse.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Theory]
    [InlineData("/api/v1/auth/internal/activate")]
    [InlineData("/api/v1/auth/internal/password-recovery")]
    [InlineData("/api/v1/auth/internal/password-reset")]
    public async Task Internal_lifecycle_commands_validate_csrf_before_reading_json(string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateAudienceClient(PublicAudience.Internal);
        var csrf = await GetCsrfAsync(client, cancellationToken);

        using var missingCsrfRequest = CreateMalformedRequest(path);
        using var missingCsrfResponse = await client.SendAsync(missingCsrfRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrfResponse.StatusCode);
        Assert.Equal("A valid CSRF token is required.",
            await ReadTitleAsync(missingCsrfResponse, cancellationToken));

        using var malformedRequest = CreateMalformedRequest(path);
        malformedRequest.Headers.Add("X-CSRF-Token", csrf);
        using var malformedResponse = await client.SendAsync(malformedRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, malformedResponse.StatusCode);
        using var malformedBody = JsonDocument.Parse(
            await malformedResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.True(malformedBody.RootElement.TryGetProperty("errors", out _));
    }

    [Theory]
    [InlineData("/api/v1/auth/internal/password-recovery")]
    [InlineData("/api/v1/auth/internal/password-reset")]
    public async Task Internal_password_recovery_routes_reject_the_partner_audience(string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateAudienceClient(PublicAudience.Partner);
        var csrf = await GetCsrfAsync(client, cancellationToken);

        using var response = await PostJsonAsync(client,
            path,
            csrf,
            new { email = $"partner-{Guid.NewGuid():N}@example.test", token = "invalid", newPassword = "Reset-password-2!" },
            cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("/api/v1/auth/partner-code/request")]
    [InlineData("/api/v1/auth/partner-code/verify")]
    public async Task Partner_code_commands_validate_csrf_before_reading_json(string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateAudienceClient(PublicAudience.Partner);
        var csrf = await GetCsrfAsync(client, cancellationToken);

        using var missingCsrfRequest = CreateMalformedRequest(path);
        using var missingCsrfResponse = await client.SendAsync(missingCsrfRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrfResponse.StatusCode);
        Assert.Equal("A valid CSRF token is required.",
            await ReadTitleAsync(missingCsrfResponse, cancellationToken));

        using var malformedRequest = CreateMalformedRequest(path);
        malformedRequest.Headers.Add("X-CSRF-Token", csrf);
        using var malformedResponse = await client.SendAsync(malformedRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, malformedResponse.StatusCode);
        using var malformedBody = JsonDocument.Parse(
            await malformedResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.True(malformedBody.RootElement.TryGetProperty("errors", out _));
    }

    [Fact]
    public async Task Internal_activation_consumes_a_valid_invitation_once_without_signing_in()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var (user, token) = await CreateInvitedUserAsync(factory, cancellationToken);
        const string newPassword = "Activated-password-2!";

        try
        {
            using var client = factory.CreateAudienceClient(PublicAudience.Internal);
            var csrf = await GetCsrfAsync(client, cancellationToken);
            using var activationResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/activate",
                csrf,
                new { token, newPassword },
                cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, activationResponse.StatusCode);
            Assert.False(activationResponse.Headers.Contains("Set-Cookie"));

            using var sessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, sessionResponse.StatusCode);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
                var activatedUser = await userManager.FindByIdAsync(user.Id.ToString("D"));
                Assert.NotNull(activatedUser);
                Assert.True(activatedUser.EmailConfirmed);
                Assert.True(await userManager.CheckPasswordAsync(activatedUser, newPassword));

                var invitation = await dbContext.AccountInvitations.SingleAsync(
                    item => item.UserId == user.Id
                        && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation,
                    cancellationToken);
                Assert.NotNull(invitation.ConsumedAt);
                Assert.Null(invitation.RevokedAt);
            }

            using var replayResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/activate",
                csrf,
                new { token, newPassword },
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, replayResponse.StatusCode);

            using var unknownTokenResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/activate",
                csrf,
                new { token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)), newPassword },
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, unknownTokenResponse.StatusCode);
            Assert.Equal(
                NormalizeResponseBody(await replayResponse.Content.ReadAsStringAsync(cancellationToken)),
                NormalizeResponseBody(await unknownTokenResponse.Content.ReadAsStringAsync(cancellationToken)));
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_recovery_is_neutral_for_normalized_known_and_unknown_emails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var unknownEmail = $"missing-{Guid.NewGuid():N}@example.test";

        try
        {
            using var client = factory.CreateAudienceClient(PublicAudience.Internal);
            var csrf = await GetCsrfAsync(client, cancellationToken);
            using var knownResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/password-recovery",
                csrf,
                new { email = $"  {user.Email!.ToUpperInvariant()}  " },
                cancellationToken);
            using var unknownResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/password-recovery",
                csrf,
                new { email = unknownEmail },
                cancellationToken);

            Assert.Equal(HttpStatusCode.Accepted, knownResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, unknownResponse.StatusCode);
            Assert.True(knownResponse.Headers.CacheControl?.NoStore);
            Assert.True(unknownResponse.Headers.CacheControl?.NoStore);
            Assert.Equal(
                NormalizeResponseBody(await knownResponse.Content.ReadAsStringAsync(cancellationToken)),
                NormalizeResponseBody(await unknownResponse.Content.ReadAsStringAsync(cancellationToken)));

            for (var requestNumber = 1; requestNumber < 5; requestNumber++)
            {
                using var repeatedResponse = await PostJsonAsync(client,
                    "/api/v1/auth/internal/password-recovery",
                    csrf,
                    new { email = unknownEmail },
                    cancellationToken);
                Assert.Equal(HttpStatusCode.Accepted, repeatedResponse.StatusCode);
            }

            using var limitedResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/password-recovery",
                csrf,
                new { email = unknownEmail },
                cancellationToken);
            Assert.Equal(HttpStatusCode.TooManyRequests, limitedResponse.StatusCode);
            Assert.True(limitedResponse.Headers.RetryAfter is not null);

            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
            Assert.Null(await userManager.FindByEmailAsync(unknownEmail));
            Assert.Single(await dbContext.IdentityMessageDeliveries
                .Where(delivery => delivery.UserId == user.Id
                    && delivery.Purpose == IdentityMessagePurposes.InternalPasswordRecovery)
                .ToListAsync(cancellationToken));
            Assert.Empty(await dbContext.IdentityMessageDeliveries
                .Where(delivery => delivery.RecipientEmail == unknownEmail
                    && delivery.Purpose == IdentityMessagePurposes.InternalPasswordRecovery)
                .ToListAsync(cancellationToken));
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_recovery_serializes_concurrent_requests_for_the_same_user()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var firstClient = factory.CreateAudienceClient(PublicAudience.Internal);
            using var secondClient = factory.CreateAudienceClient(PublicAudience.Internal);
            var firstCsrf = await GetCsrfAsync(firstClient, cancellationToken);
            var secondCsrf = await GetCsrfAsync(secondClient, cancellationToken);

            var firstRequest = PostJsonAsync(firstClient,
                "/api/v1/auth/internal/password-recovery",
                firstCsrf,
                new { email = user.Email },
                cancellationToken);
            var secondRequest = PostJsonAsync(secondClient,
                "/api/v1/auth/internal/password-recovery",
                secondCsrf,
                new { email = user.Email },
                cancellationToken);
            using var firstResponse = await firstRequest;
            using var secondResponse = await secondRequest;

            Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, secondResponse.StatusCode);

            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var deliveries = await dbContext.IdentityMessageDeliveries
                .Where(delivery => delivery.UserId == user.Id
                    && delivery.Purpose == IdentityMessagePurposes.InternalPasswordRecovery)
                .ToListAsync(cancellationToken);
            Assert.Equal(2, deliveries.Count);
            Assert.Single(deliveries, delivery => delivery.CancelledAt is null
                && delivery.AcceptedAt is null
                && delivery.ExpiredAt is null);
            Assert.Single(deliveries, delivery => delivery.CancelledAt is not null);
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_password_reset_changes_password_and_invalidates_the_existing_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        const string newPassword = "Reset-password-2!";

        try
        {
            using var client = factory.CreateAudienceClient(PublicAudience.Internal);
            var csrf = await GetCsrfAsync(client, cancellationToken);
            using var loginResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/login",
                csrf,
                new { email = user.Email, password = "Correct-password-1!" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
            var login = await loginResponse.Content.ReadFromJsonAsync<InternalLoginResponse>(cancellationToken);
            Assert.NotNull(login?.CsrfToken);

            string resetToken;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
                var storedUser = await userManager.FindByIdAsync(user.Id.ToString("D"));
                Assert.NotNull(storedUser);
                resetToken = await userManager.GeneratePasswordResetTokenAsync(storedUser);
            }

            using var resetResponse = await PostJsonAsync(client,
                "/api/v1/auth/internal/password-reset",
                login!.CsrfToken,
                new { email = user.Email, token = resetToken, newPassword },
                cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, resetResponse.StatusCode);
            Assert.False(resetResponse.Headers.Contains("Set-Cookie"));

            using var sessionResponse = await client.GetAsync("/api/v1/auth/session", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, sessionResponse.StatusCode);

            using var replayClient = factory.CreateAudienceClient(PublicAudience.Internal);
            var replayCsrf = await GetCsrfAsync(replayClient, cancellationToken);
            using var replayResponse = await PostJsonAsync(replayClient,
                "/api/v1/auth/internal/password-reset",
                replayCsrf,
                new { email = user.Email, token = resetToken, newPassword },
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, replayResponse.StatusCode);
            Assert.Equal("Password reset is invalid or expired.",
                await ReadTitleAsync(replayResponse, cancellationToken));

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
                var resetUser = await userManager.FindByIdAsync(user.Id.ToString("D"));
                Assert.NotNull(resetUser);
                Assert.False(await userManager.CheckPasswordAsync(resetUser, "Correct-password-1!"));
                Assert.True(await userManager.CheckPasswordAsync(resetUser, newPassword));

                var sessions = await dbContext.AuthSessions
                    .Where(session => session.UserId == user.Id)
                    .ToListAsync(cancellationToken);
                Assert.NotEmpty(sessions);
                Assert.All(sessions, session => Assert.NotNull(session.RevokedAt));
            }
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Internal_password_login_normalizes_email_and_rejects_the_partner_audience()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);

        try
        {
            using var internalClient = factory.CreateAudienceClient(PublicAudience.Internal);
            var internalCsrf = await GetCsrfAsync(internalClient, cancellationToken);
            using var loginResponse = await PostJsonAsync(internalClient,
                "/api/v1/auth/internal/login",
                internalCsrf,
                new { email = $"  {user.Email!.ToUpperInvariant()}  ", password = "Correct-password-1!" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

            using var partnerClient = factory.CreateAudienceClient(PublicAudience.Partner);
            var partnerCsrf = await GetCsrfAsync(partnerClient, cancellationToken);
            using var partnerLoginResponse = await PostJsonAsync(partnerClient,
                "/api/v1/auth/internal/login",
                partnerCsrf,
                new { email = user.Email, password = "Correct-password-1!" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, partnerLoginResponse.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Theory]
    [InlineData("/register")]
    [InlineData("/api/v1/register")]
    [InlineData("/api/v1/auth/register")]
    public async Task Public_registration_routes_are_not_exposed(string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateAudienceClient(PublicAudience.Internal);
        var csrf = await GetCsrfAsync(client, cancellationToken);

        using var response = await PostJsonAsync(client,
            path,
            csrf,
            new { email = $"public-{Guid.NewGuid():N}@example.test", password = "Public-password-1!" },
            cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<(AppIdentityUser User, string Token)> CreateInvitedUserAsync(
        AuthApiFactory factory,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
        var email = $"invited-{Guid.NewGuid():N}@example.test";
        var adminUserId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        dbContext.AdminUsers.Add(new AdminUserEntity(
            adminUserId,
            AdministrativeAudiences.Internal,
            "invited",
            partnerContactId: null,
            revision: 1,
            createdAt: now,
            updatedAt: now));
        await dbContext.SaveChangesAsync(cancellationToken);

        var user = new AppIdentityUser
        {
            Id = Guid.NewGuid(),
            AdminUserId = adminUserId,
            UserName = email,
            Email = email,
            EmailConfirmed = false,
            LockoutEnabled = true
        };
        var createUser = await userManager.CreateAsync(user);
        Assert.True(createUser.Succeeded, string.Join(", ", createUser.Errors.Select(error => error.Code)));

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var tokenDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
        dbContext.AccountInvitations.Add(new InternalAccountInvitation(
            Guid.NewGuid(),
            user.Id,
            revision: 1,
            tokenDigest,
            now,
            now.AddHours(24)));
        await dbContext.SaveChangesAsync(cancellationToken);
        return (user, token);
    }

    private static string NewValidCpf()
    {
        var firstNineDigits = Random.Shared.Next(100_000_000, 1_000_000_000)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var firstCheckDigit = CheckDigit(firstNineDigits, [10, 9, 8, 7, 6, 5, 4, 3, 2]);
        var firstTenDigits = $"{firstNineDigits}{firstCheckDigit}";
        var secondCheckDigit = CheckDigit(firstTenDigits, [11, 10, 9, 8, 7, 6, 5, 4, 3, 2]);
        return $"{firstTenDigits}{secondCheckDigit}";
    }

    private static int CheckDigit(string digits, IReadOnlyList<int> weights)
    {
        var remainder = digits.Select((digit, index) => (digit - '0') * weights[index]).Sum() % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("/api/v1/auth/csrf", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csrf = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>(cancellationToken);
        Assert.NotNull(csrf?.Token);
        return csrf.Token;
    }

    private static async Task CreatePartnerSessionAsync(
        HttpClient client,
        string email,
        AuthApiFactory factory,
        CancellationToken cancellationToken)
    {
        var csrf = await GetCsrfAsync(client, cancellationToken);
        using var requestCode = await PostJsonAsync(client, "/api/v1/auth/partner-code/request", csrf,
            new { email }, cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, requestCode.StatusCode);

        string code;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var latest = await db.PartnerAccessCodes.Where(item => item.NormalizedEmail == email.ToUpperInvariant())
                .OrderByDescending(item => item.IssuedAt).FirstAsync(cancellationToken);
            var delivery = await db.IdentityMessageDeliveries.SingleAsync(item => item.UserId == latest.UserId
                && item.Purpose == IdentityMessagePurposes.PartnerAccessCode && item.CancelledAt == null
                && item.AcceptedAt == null && item.ExpiredAt == null, cancellationToken);
            using var message = JsonDocument.Parse(scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>()
                .Unprotect(delivery.ProtectedEnvelope!));
            code = message.RootElement.GetProperty("Code").GetString()!;
        }

        using var verify = await PostJsonAsync(client, "/api/v1/auth/partner-code/verify", csrf,
            new { email, code }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
    }

    private static HttpRequestMessage CreateMalformedRequest(string path) => new(HttpMethod.Post, path)
    {
        Content = new StringContent("{", Encoding.UTF8, "application/json")
    };

    private static async Task<HttpResponseMessage> PostJsonAsync(
        HttpClient client,
        string path,
        string csrf,
        object body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request, cancellationToken);
    }

    private static string NormalizeResponseBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        using var document = JsonDocument.Parse(body);
        var stableProperties = document.RootElement
            .EnumerateObject()
            .Where(property => !property.NameEquals("traceId"))
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToDictionary(property => property.Name, property => property.Value.Clone());
        return JsonSerializer.Serialize(stableProperties);
    }

    private static async Task<string?> ReadTitleAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null;
    }
}
