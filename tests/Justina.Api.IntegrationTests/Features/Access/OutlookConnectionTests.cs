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
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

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

    [Fact]
    public async Task Internal_user_without_administrator_role_can_start_individual_calendar_consent()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "An isolated PostgreSQL test database is required.");
        await factory.MigrateAsync(ct);
        var user = await factory.CreateUserAsync(emailConfirmed: true, ct, administrator: false);
        using var configuredFactory = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?> {
                ["OutlookConnection:ClientId"] = Guid.NewGuid().ToString(),
                ["OutlookConnection:ClientSecret"] = "test-only",
                ["OutlookConnection:RedirectUri"] = "https://dashboard.justina.test/api/v1/me/outlook/callback" })));
        try
        {
            using var client = configuredFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("https://dashboard.justina.test")
            });
            client.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
            client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
            client.DefaultRequestHeaders.Add("X-Forwarded-Host", "dashboard.justina.test");
            client.DefaultRequestHeaders.Add("Origin", "https://dashboard.justina.test");
            client.DefaultRequestHeaders.Add("X-Justina-Client-Version", "1.0.0");
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/me/outlook/connect");
            request.Headers.Add("X-CSRF-Token", csrf);
            using var response = await client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var authorizationUri = new Uri(document.RootElement.GetProperty("url").GetString()!);
            Assert.Equal("login.microsoftonline.com", authorizationUri.Host);
            Assert.Equal("/common/oauth2/v2.0/authorize", authorizationUri.AbsolutePath);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorizationUri.Query);
            Assert.Equal("select_account", query["prompt"]);
            Assert.Contains("Calendars.ReadWrite", query["scope"].ToString());
            Assert.DoesNotContain("Calendars.ReadBasic", query["scope"].ToString());

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var userId = (await db.Users.SingleAsync(x => x.Id == user.Id, ct)).AdminUserId;
            var connection = await db.Set<OutlookConnection>().SingleAsync(x => x.UserId == userId, ct);
            Assert.NotNull(connection.State);
            Assert.NotNull(connection.ProtectedVerifier);
        }
        finally { await factory.DeleteUserAsync(user.Id, ct); }
    }

    [Theory]
    [InlineData("token", 400, "invalid_grant", 409)]
    [InlineData("calendar", 403, "ErrorAccessDenied", 409)]
    [InlineData("calendar", 401, "InvalidAuthenticationToken", 409)]
    [InlineData("calendar", 503, "ServiceUnavailable", 502)]
    [InlineData("token", 401, "invalid_client", 502)]
    public async Task Availability_distinguishes_missing_consent_from_provider_failure(string operation, int providerStatus, string code, int expectedStatus)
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
            var protection = new EphemeralDataProtectionProvider();
            db.Add(new OutlookConnection { UserId = userId, ProtectedRefreshToken = protection.CreateProtector("Justina.OutlookConnection.v1").Protect("test-refresh") });
            await db.SaveChangesAsync(ct);
            using var client = new HttpClient(new CalendarProviderStub(async request =>
            {
                var isToken = request.RequestUri!.Host == "login.microsoftonline.com";
                if (isToken)
                {
                    var form = await request.Content!.ReadAsStringAsync(ct);
                    Assert.Contains("Calendars.Read", form);
                    Assert.DoesNotContain("ReadWrite", form);
                }
                else Assert.Equal(HttpMethod.Get, request.Method);
                var fail = operation == "token" ? isToken : !isToken;
                return new HttpResponseMessage(fail ? (HttpStatusCode)providerStatus : HttpStatusCode.OK)
                {
                    Content = new StringContent(fail
                        ? isToken ? JsonSerializer.Serialize(new { error = code, error_description = "provider-private-details" })
                            : JsonSerializer.Serialize(new { error = new { code, message = "provider-private-details" } })
                        : "{\"access_token\":\"test-access\",\"refresh_token\":\"rotated\"}", System.Text.Encoding.UTF8, "application/json")
                };
            }));
            var handler = new OutlookConnectionHandler(db, CalendarConfiguration(), protection, new CalendarClientFactory(client), TimeProvider.System);
            var result = Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>(await handler.AvailabilityAsync(userId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), ct));
            Assert.Equal(expectedStatus, result.StatusCode);
            Assert.Equal(expectedStatus == 409, result.ProblemDetails.Extensions.ContainsKey("reconnectRequired"));
            var serialized = JsonSerializer.Serialize(result.ProblemDetails);
            Assert.DoesNotContain("provider-private-details", serialized);
            Assert.DoesNotContain("test-access", serialized);
            Assert.DoesNotContain("test-refresh", serialized);
        }
        finally { await factory.DeleteUserAsync(user.Id, ct); }
    }

    [Fact]
    public async Task Availability_only_reads_busy_intervals_and_rotates_refresh_token()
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
            var protection = new EphemeralDataProtectionProvider();
            var protector = protection.CreateProtector("Justina.OutlookConnection.v1");
            db.Add(new OutlookConnection { UserId = userId, ProtectedRefreshToken = protector.Protect("test-refresh") });
            await db.SaveChangesAsync(ct);
            var calendarCalled = false;
            using var client = new HttpClient(new CalendarProviderStub(request =>
            {
                var isToken = request.RequestUri!.Host == "login.microsoftonline.com";
                if (!isToken)
                {
                    calendarCalled = true;
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal("/v1.0/me/calendar/calendarView", request.RequestUri.AbsolutePath);
                    var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
                    Assert.Equal("start,end,showAs,isCancelled", query["$select"].ToString());
                    Assert.Equal("outlook.timezone=\"UTC\"", request.Headers.GetValues("Prefer").Single());
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(isToken ? "{\"access_token\":\"test-access\",\"refresh_token\":\"rotated\"}"
                        : """
                        {"value":[
                          {"start":{"dateTime":"2026-11-05T10:00:00.0000000"},"end":{"dateTime":"2026-11-05T11:00:00.0000000"},"showAs":"busy","isCancelled":false},
                          {"start":{"dateTime":"2026-11-05T12:00:00"},"end":{"dateTime":"2026-11-05T13:00:00"},"showAs":"free","isCancelled":false},
                          {"start":{"dateTime":"2026-11-05T14:00:00"},"end":{"dateTime":"2026-11-05T15:00:00"},"showAs":"busy","isCancelled":true}
                        ]}
                        """, System.Text.Encoding.UTF8, "application/json")
                });
            }));
            var handler = new OutlookConnectionHandler(db, CalendarConfiguration(), protection, new CalendarClientFactory(client), TimeProvider.System);
            var result = await handler.AvailabilityAsync(userId, new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 6, 0, 0, 0, TimeSpan.Zero), ct);
            Assert.True(calendarCalled);
            Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value));
            var intervals = json.RootElement.GetProperty("busy");
            Assert.Equal(1, intervals.GetArrayLength());
            Assert.Equal(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero), intervals[0].GetProperty("Start").GetDateTimeOffset());
            Assert.Equal("rotated", protector.Unprotect((await db.Set<OutlookConnection>().SingleAsync(x => x.UserId == userId, ct)).ProtectedRefreshToken!));
        }
        finally { await factory.DeleteUserAsync(user.Id, ct); }
    }

    [Fact]
    public async Task CreateTeamsMeetingAsync_adds_all_participants_to_the_internal_users_calendar()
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
            var userId = (await db.Users.SingleAsync(item => item.Id == user.Id, ct)).AdminUserId;
            var protection = new EphemeralDataProtectionProvider();
            var protector = protection.CreateProtector("Justina.OutlookConnection.v1");
            db.Add(new OutlookConnection
            {
                UserId = userId,
                Account = user.Email,
                ProtectedRefreshToken = protector.Protect("test-refresh")
            });
            await db.SaveChangesAsync(ct);

            var attendanceId = Guid.NewGuid();
            var startAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
            var endAt = startAt.AddHours(1);
            var invite = new OutlookMeetingInviteRequest(attendanceId, "Reunião Justina — Cliente",
                startAt, endAt, "UTC", [
                    new OutlookMeetingAttendee("partner@example.test", "Partner"),
                    new OutlookMeetingAttendee("client@example.test", "Client"),
                    new OutlookMeetingAttendee(user.Email!, "Commercial")
                ]);
            string? createBody = null;
            var calendarReads = 0;
            using var client = new HttpClient(new CalendarProviderStub(async request =>
            {
                if (request.RequestUri!.Host == "login.microsoftonline.com")
                {
                    var form = await request.Content!.ReadAsStringAsync(ct);
                    Assert.Contains("Calendars.ReadWrite", form);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                        {"access_token":"test-access","refresh_token":"rotated","scope":"offline_access User.Read Calendars.ReadWrite"}
                        """, System.Text.Encoding.UTF8, "application/json")
                    };
                }

                Assert.StartsWith("/v1.0/me/", request.RequestUri.AbsolutePath);
                if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/v1.0/me/events")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"value\":[]}", System.Text.Encoding.UTF8, "application/json")
                    };
                }
                if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/v1.0/me/calendarView")
                {
                    calendarReads++;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"value\":[]}", System.Text.Encoding.UTF8, "application/json")
                    };
                }
                if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == "/v1.0/me/events")
                {
                    createBody = await request.Content!.ReadAsStringAsync(ct);
                    return new HttpResponseMessage(HttpStatusCode.Created)
                    {
                        Content = new StringContent("{\"id\":\"created-id\"}", System.Text.Encoding.UTF8, "application/json")
                    };
                }
                if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/v1.0/me/events/created-id")
                {
                    var graphAttendees = invite.Attendees.Select(attendee => new
                    {
                        type = "required",
                        emailAddress = new { address = attendee.EmailAddress, name = attendee.Name }
                    });
                    var responseBody = JsonSerializer.Serialize(new
                    {
                        id = "created-id",
                        subject = invite.Subject,
                        start = new { dateTime = startAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"), timeZone = "UTC" },
                        end = new { dateTime = endAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"), timeZone = "UTC" },
                        showAs = "busy",
                        isCancelled = false,
                        isOnlineMeeting = true,
                        onlineMeetingProvider = "teamsForBusiness",
                        onlineMeeting = new { joinUrl = "https://teams.microsoft.com/l/meetup-join/created" },
                        attendees = graphAttendees
                    });
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json")
                    };
                }

                throw new InvalidOperationException($"Unexpected Graph request {request.Method} {request.RequestUri}.");
            }));

            var handler = new OutlookConnectionHandler(db, CalendarConfiguration(), protection,
                new CalendarClientFactory(client), TimeProvider.System);
            var scheduled = await handler.CreateTeamsMeetingAsync(userId, invite, ct);

            Assert.Equal("created-id", scheduled.EventId);
            Assert.Equal("https://teams.microsoft.com/l/meetup-join/created", scheduled.JoinUrl);
            Assert.Equal(1, calendarReads);
            Assert.NotNull(createBody);
            using var createdEvent = JsonDocument.Parse(createBody);
            var eventJson = createdEvent.RootElement;
            Assert.True(eventJson.GetProperty("isOnlineMeeting").GetBoolean());
            Assert.Equal("teamsForBusiness", eventJson.GetProperty("onlineMeetingProvider").GetString());
            Assert.Equal(attendanceId.ToString("N"), eventJson.GetProperty("transactionId").GetString());
            var invitedEmails = eventJson.GetProperty("attendees").EnumerateArray()
                .Select(item => item.GetProperty("emailAddress").GetProperty("address").GetString())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Equal(3, invitedEmails.Count);
            Assert.Contains("partner@example.test", invitedEmails);
            Assert.Contains("client@example.test", invitedEmails);
            Assert.Contains(user.Email!, invitedEmails);
            Assert.Equal("rotated", protector.Unprotect((await db.Set<OutlookConnection>().SingleAsync(item => item.UserId == userId, ct)).ProtectedRefreshToken!));
        }
        finally { await factory.DeleteUserAsync(user.Id, ct); }
    }

    private static IConfiguration CalendarConfiguration() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["OutlookConnection:ClientId"] = Guid.NewGuid().ToString(),
        ["OutlookConnection:ClientSecret"] = "test-only",
        ["OutlookConnection:RedirectUri"] = "https://dashboard.justina.test/api/v1/me/outlook/callback"
    }).Build();
    private sealed class CalendarClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
    private sealed class CalendarProviderStub(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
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
