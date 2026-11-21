using System.Net;
using System.Net.Http.Json;
using System.Data.Common;
using Justina.Api.Features.Notifications;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.Features.Leads;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Justina.AdminCore.Administration;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Notifications;

public sealed class NotificationEndpointsTests
{
    [Fact]
    public async Task Notification_resolution_returns_only_the_authorized_attendance_path()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new AuthorizedNotificationWebApplicationFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run notification route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var partnerId = Guid.NewGuid();
        var leadId = Guid.NewGuid();
        var attendanceId = Guid.NewGuid();
        var notificationId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            using var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
            {
                Content = JsonContent.Create(new InternalLoginRequest(user.Email, "Correct-password-1!"))
            };
            login.Headers.Add("X-CSRF-Token", csrf!.Token);
            using var loginResponse = await client.SendAsync(login, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

            Guid sessionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var administration = scope.ServiceProvider.GetRequiredService<AdministrationService>();
                var readLead = new PermissionGrant(JustinaAdministrationCatalog.ModuleKeys.Leads,
                    JustinaAdministrationCatalog.ResourceKeys.Lead, JustinaAdministrationCatalog.ActionKeys.ReadLead);
                await administration.RegisterIndividualPartnerAsync(partnerId, "Notification resolver test",
                    "52998224725", new PartnerAddress("Rua Teste, 100", "São Paulo", "SP"),
                    PartnerScope.Create([readLead]), cancellationToken);
                sessionId = await db.AuthSessions.Where(item => item.UserId == user.Id && item.RevokedAt == null)
                    .Select(item => item.Id).SingleAsync(cancellationToken);
                db.Leads.Add(new LeadEntity(leadId, partnerId, user.AdminUserId, "Cliente teste", "11999999999",
                    "client@example.test", "Solicitação teste", "internal", now));
                db.Attendances.Add(new AttendanceEntity(attendanceId, leadId, partnerId, user.AdminUserId, null, now));
                var businessEvent = new AttendanceEvent(attendanceId, user.AdminUserId, "attendance.assigned", "lead", leadId, 1, now);
                db.AttendanceEvents.Add(businessEvent);
                db.PushSubscriptions.Add(new PushSubscription(subscriptionId, user.Id, IdentityAudiences.Internal,
                    "https://dashboard.justina.test", new string('b', 64), "encrypted", "p256dh", "encrypted",
                    "test-key", sessionId, null, now));
                var notification = new Notification(notificationId, businessEvent.Id, user.Id, subscriptionId, user.Id,
                    IdentityAudiences.Internal, "https://dashboard.justina.test", NotificationChannels.Push, now,
                    now.AddHours(1));
                var attempt = notification.BeginAttempt(now);
                notification.CompleteAttempt(attempt, DeliveryAttemptStates.Accepted, now);
                db.Notifications.Add(notification);
                db.DeliveryAttempts.Add(attempt);
                await db.SaveChangesAsync(cancellationToken);
            }

            using var resolved = await client.GetAsync($"/api/v1/notifications/{notificationId:N}/resolve", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
            Assert.True(resolved.Headers.CacheControl?.NoStore);
            var body = await resolved.Content.ReadFromJsonAsync<NotificationResolveResponse>(cancellationToken);
            Assert.Equal($"/attendances/{attendanceId:D}", body?.Path);
            Assert.DoesNotContain("client@example.test", await resolved.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                db.DeliveryAttempts.RemoveRange(await db.DeliveryAttempts.Where(item => item.NotificationId == notificationId).ToArrayAsync(cancellationToken));
                db.Notifications.RemoveRange(await db.Notifications.Where(item => item.Id == notificationId).ToArrayAsync(cancellationToken));
                db.PushSubscriptions.RemoveRange(await db.PushSubscriptions.Where(item => item.Id == subscriptionId).ToArrayAsync(cancellationToken));
                // Attendance events are append-only history. Retain the event and its
                // attendance/lead/actor rows; DeleteUserAsync already retains actors
                // referenced by leads.
                await db.SaveChangesAsync(cancellationToken);
            }
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Notification_resolution_requires_a_current_session_and_hides_unknown_references()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new JustinaWebApplicationFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run notification route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        try
        {
            using var client = factory.CreateInternalClient();
            using var anonymous = await client.GetAsync($"/api/v1/notifications/{Guid.NewGuid():N}/resolve", cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            using var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
            {
                Content = JsonContent.Create(new InternalLoginRequest(user.Email, "Correct-password-1!"))
            };
            login.Headers.Add("X-CSRF-Token", csrf!.Token);
            using var loginResponse = await client.SendAsync(login, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

            using var unknown = await client.GetAsync($"/api/v1/notifications/{Guid.NewGuid():N}/resolve", cancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.Contains("não está disponível", await unknown.Content.ReadAsStringAsync(cancellationToken), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Theory]
    [InlineData(HttpMethodType.Get, "/api/v1/notifications/preferences")]
    [InlineData(HttpMethodType.Put, "/api/v1/notifications/preferences/attendance.assigned/push")]
    public async Task PreferencesRequireAnAuthenticatedSession(HttpMethodType method, string path)
    {
        await using var factory = new JustinaWebApplicationFactory();
        using var client = factory.CreateInternalClient();
        using var request = method == HttpMethodType.Get
            ? new HttpRequestMessage(HttpMethod.Get, path)
            : new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new { isEnabled = true, expectedVersion = (long?)null }) };
        if (method == HttpMethodType.Put)
        {
            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>(
                "/api/v1/auth/csrf", TestContext.Current.CancellationToken);
            Assert.NotNull(csrf?.Token);
            request.Headers.Add("X-CSRF-Token", csrf.Token);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PreferencesAreSessionScopedAndUseOptimisticVersions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new PreferenceRaceWebApplicationFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run preference persistence tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
            Assert.NotNull(csrf?.Token);
            using (var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
            {
                Content = JsonContent.Create(new InternalLoginRequest(user.Email, "Correct-password-1!"))
            })
            {
                login.Headers.Add("X-CSRF-Token", csrf!.Token);
                using var response = await client.SendAsync(login, cancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            using var initial = await client.GetAsync("/api/v1/notifications/preferences", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
            var initialPreferences = await initial.Content.ReadFromJsonAsync<NotificationPreferenceResponse[]>(cancellationToken) ?? [];
            Assert.Equal(
                new[] { "lead.registered", "meeting.forwarded", "meeting.participant.assigned", "meeting.requested", "meeting.scheduled" },
                initialPreferences.Select(item => item.EventType));
            Assert.All(initialPreferences.Where(item => !item.IsRequired), item =>
            {
                Assert.Equal("push", item.Channel);
                Assert.False(item.IsEnabled);
                Assert.Null(item.Version);
            });
            var mandatoryMeetingPush = Assert.Single(initialPreferences, item => item.EventType == "meeting.forwarded");
            Assert.True(mandatoryMeetingPush.IsEnabled);
            Assert.True(mandatoryMeetingPush.IsRequired);
            Assert.True(Assert.Single(initialPreferences, item => item.EventType == "meeting.participant.assigned").IsRequired);

            using (var mandatoryPreferenceUpdate = new HttpRequestMessage(HttpMethod.Put,
                "/api/v1/notifications/preferences/meeting.forwarded/push")
            {
                Content = JsonContent.Create(new UpdateNotificationPreferenceRequest(false, null))
            })
            {
                mandatoryPreferenceUpdate.Headers.Add("X-CSRF-Token", preferenceToken(await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken)));
                using var rejected = await client.SendAsync(mandatoryPreferenceUpdate, cancellationToken);
                Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            }

            var concurrentCsrf = preferenceToken(await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken));
            var concurrentRequests = Enumerable.Range(0, 2).Select(_ =>
            {
                var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/notifications/preferences/attendance.assigned/push")
                {
                    Content = JsonContent.Create(new UpdateNotificationPreferenceRequest(true, null))
                };
                request.Headers.Add("X-CSRF-Token", concurrentCsrf);
                return request;
            }).ToArray();
            using var firstConcurrent = concurrentRequests[0];
            using var secondConcurrent = concurrentRequests[1];
            factory.Services.GetRequiredService<PreferenceSelectBarrier>().ArmForTwoReads();
            var concurrentResponses = await Task.WhenAll(
                client.SendAsync(firstConcurrent, cancellationToken),
                client.SendAsync(secondConcurrent, cancellationToken));
            using var firstResponse = concurrentResponses[0];
            using var secondResponse = concurrentResponses[1];
            Assert.Contains(new[] { firstResponse.StatusCode, secondResponse.StatusCode }, status => status == HttpStatusCode.OK);
            Assert.Contains(new[] { firstResponse.StatusCode, secondResponse.StatusCode }, status => status == HttpStatusCode.Conflict);

            using var afterRace = await client.GetAsync("/api/v1/notifications/preferences", cancellationToken);
            var preferences = await afterRace.Content.ReadFromJsonAsync<NotificationPreferenceResponse[]>(cancellationToken);
            var preference = Assert.Single(preferences!, item =>
                item.EventType == "attendance.assigned" && item.Channel == "push");
            Assert.NotNull(preference);
            Assert.True(preference.IsEnabled);
            Assert.Equal(1, preference.Version);

            using var update = new HttpRequestMessage(HttpMethod.Put, "/api/v1/notifications/preferences/attendance.assigned/push")
            {
                Content = JsonContent.Create(new UpdateNotificationPreferenceRequest(false, 1))
            };
            update.Headers.Add("X-CSRF-Token", preferenceToken(await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken)));
            using var updated = await client.SendAsync(update, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            var changed = await updated.Content.ReadFromJsonAsync<NotificationPreferenceResponse>(cancellationToken);
            Assert.NotNull(changed);
            Assert.False(changed.IsEnabled);
            Assert.Equal(2, changed.Version);

            using var stale = new HttpRequestMessage(HttpMethod.Put, "/api/v1/notifications/preferences/attendance.assigned/push")
            {
                Content = JsonContent.Create(new UpdateNotificationPreferenceRequest(true, 1))
            };
            stale.Headers.Add("X-CSRF-Token", preferenceToken(await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken)));
            using var conflict = await client.SendAsync(stale, cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            db.NotificationPreferences.RemoveRange(await db.NotificationPreferences.Where(x => x.UserId == user.Id).ToArrayAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    private static string preferenceToken(CsrfTokenResponse? response)
    {
        Assert.NotNull(response?.Token);
        return response.Token;
    }

    public enum HttpMethodType { Get, Put }
}

internal sealed class PreferenceRaceWebApplicationFactory : JustinaWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<PreferenceSelectBarrier>();
            services.AddDbContext<JustinaDbContext>((provider, options) =>
                options.AddInterceptors(provider.GetRequiredService<PreferenceSelectBarrier>()));
        });
    }
}

internal sealed class AuthorizedNotificationWebApplicationFactory : JustinaWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton<IResourceAccessPolicy, AllowResourceAccessForNotificationTest>();
        });
    }
}

internal sealed class AllowResourceAccessForNotificationTest : IResourceAccessPolicy
{
    public ValueTask<ResourceAccessDecision> EvaluateAsync(ResourceAccessRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ResourceAccessDecision.Allowed);
}

/// <summary>
/// Test-only barrier that returns two empty preference SELECT results before allowing either
/// concurrent request to continue to its INSERT. This deterministically exercises the unique-key race.
/// </summary>
internal sealed class PreferenceSelectBarrier : DbCommandInterceptor
{
    private TaskCompletionSource<bool> release = NewSignal();
    private int armed;
    private int matchingReads;

    public void ArmForTwoReads()
    {
        Interlocked.Exchange(ref matchingReads, 0);
        release = NewSignal();
        Volatile.Write(ref armed, 1);
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref armed) == 0
            || command.CommandText.IndexOf("notification_preferences", StringComparison.OrdinalIgnoreCase) < 0)
            return result;

        var ordinal = Interlocked.Increment(ref matchingReads);
        if (ordinal <= 2)
        {
            if (ordinal == 2) release.TrySetResult(true);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }

        return result;
    }

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
