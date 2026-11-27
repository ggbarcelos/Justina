using System.Collections.Concurrent;
using System.Net;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Shared HTTP host configuration for integration tests. PostgreSQL is supplied
/// by the isolated test runner through JUSTINA_TEST_POSTGRES. No partner records
/// or partner session fixtures are provisioned here.
/// </summary>
internal class JustinaWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string? connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
    private readonly string keyRingPath = Path.Combine(Path.GetTempPath(), $"justina-api-tests-{Guid.NewGuid():N}");
    private readonly string certificatePath;
    private const string CertificatePassword = "justina-test-only";
    private readonly string? storageServiceUrl = FirstEnvironmentValue(
        "JUSTINA_TEST_SUPABASE_URL", "Storage__BaseUrl");
    private readonly string? storageServiceKey = FirstEnvironmentValue(
        "JUSTINA_TEST_STORAGE_SERVICE_KEY", "Storage__ServiceKey", "STORAGE_SERVICE_KEY");
    private readonly string? storageBucketName = FirstEnvironmentValue(
        "JUSTINA_TEST_STORAGE_BUCKET", "Storage__DocumentsBucket", "PRIVATE_STORAGE_BUCKET");
    private readonly string? mailpitHost = FirstEnvironmentValue(
        "JUSTINA_TEST_MAILPIT_HOST", "Mail__Host");
    private readonly int? mailpitPort = ParsePort(FirstEnvironmentValue(
        "JUSTINA_TEST_MAILPIT_PORT", "Mail__Port", "MAILPIT_SMTP_PORT"));
    private Dictionary<string, string?>? originalApplicationConfiguration;

    public JustinaWebApplicationFactory(bool useHistoricalCrmFixtures = true)
    {
        certificatePath = Path.Combine(Path.GetTempPath(), $"justina-api-tests-{Guid.NewGuid():N}.pfx");
        ExternalTransport = new DeterministicExternalTransport();
        UseHistoricalCrmFixtures = useHistoricalCrmFixtures;
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            CreateCertificate();
            SetEarlyApplicationConfiguration();
        }
    }

    private bool UseHistoricalCrmFixtures { get; }

    public bool HasDatabase => !string.IsNullOrWhiteSpace(connectionString);
    public bool HasSupabaseStorage => Uri.TryCreate(storageServiceUrl, UriKind.Absolute, out _)
        && !string.IsNullOrWhiteSpace(storageServiceKey)
        && !string.IsNullOrWhiteSpace(storageBucketName);
    public bool HasMailpit => !string.IsNullOrWhiteSpace(mailpitHost) && mailpitPort is not null;
    public string? MailpitHost => mailpitHost;
    public int? MailpitPort => mailpitPort;

    /// <summary>HTTP transport for storage and other external HTTP adapters in tests.</summary>
    public DeterministicExternalTransport ExternalTransport { get; }

    public HttpClient CreateExternalHttpClient() => new(ExternalTransport, disposeHandler: false);

    public IPrivateStorageClient CreateConfiguredPrivateStorageClient(HttpClient httpClient)
    {
        if (!HasSupabaseStorage)
        {
            throw new InvalidOperationException(
                "Configure JUSTINA_TEST_SUPABASE_URL, JUSTINA_TEST_STORAGE_SERVICE_KEY, and JUSTINA_TEST_STORAGE_BUCKET to use local Supabase Storage.");
        }

        return new PrivateStorageClient(
            httpClient,
            new Uri(storageServiceUrl!, UriKind.Absolute),
            storageServiceKey!,
            storageBucketName!);
    }

    public HttpClient CreateInternalClient(WebApplicationFactory<Program>? host = null) =>
        CreateAudienceClient(PublicAudience.Internal, host);

    public HttpClient CreateAudienceClient(PublicAudience audience, WebApplicationFactory<Program>? host = null)
    {
        var hostName = audience == PublicAudience.Internal ? "dashboard.justina.test" : "partner.justina.test";
        var client = (host ?? this).CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri($"https://{hostName}")
        });
        client.DefaultRequestHeaders.Add(ClientVersionFilter.HeaderName, "1.0.0");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        client.DefaultRequestHeaders.Add("X-Forwarded-Host", hostName);
        client.DefaultRequestHeaders.Add("Origin", $"https://{hostName}");
        return client;
    }

    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
    }

    public async Task<AppIdentityUser> CreateUserAsync(
        bool emailConfirmed,
        CancellationToken cancellationToken,
        bool administrator = true)
    {
        await using var scope = Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var email = $"integration-{Guid.NewGuid():N}@example.test";
        var adminUserId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        dbContext.AdminUsers.Add(new AdminUserEntity(
            adminUserId,
            AdministrativeAudiences.Internal,
            "active",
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
            EmailConfirmed = emailConfirmed,
            LockoutEnabled = true
        };
        var result = await userManager.CreateAsync(user, "Correct-password-1!");
        Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(error => error.Code)));

        if (administrator)
        {
            if (!await roleManager.RoleExistsAsync("administrator"))
            {
                var roleResult = await roleManager.CreateAsync(new IdentityRole<Guid>("administrator"));
                Assert.True(roleResult.Succeeded, string.Join(", ", roleResult.Errors.Select(error => error.Code)));
            }

            var roleAssignment = await userManager.AddToRoleAsync(user, "administrator");
            Assert.True(roleAssignment.Succeeded, string.Join(", ", roleAssignment.Errors.Select(error => error.Code)));
        }

        return user;
    }

    public async Task DeleteUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var sessions = await dbContext.AuthSessions.Where(item => item.UserId == userId).ToListAsync(cancellationToken);
        dbContext.AuthSessions.RemoveRange(sessions);
        var user = await dbContext.Users.SingleOrDefaultAsync(item => item.Id == userId, cancellationToken);
        var adminUserId = user?.AdminUserId;
        if (user is not null)
        {
            dbContext.Users.Remove(user);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        if (adminUserId is not null)
        {
            var hasAccessAuditReferences = await dbContext.PartnerContactStateRevisions.AnyAsync(
                    item => item.ChangedByUserId == adminUserId,
                    cancellationToken)
                || await dbContext.AccessLevelVersions.AnyAsync(
                    item => item.CreatedByUserId == adminUserId,
                    cancellationToken)
                || await dbContext.ContactAccessRevisions.AnyAsync(
                    item => item.ChangedByUserId == adminUserId,
                    cancellationToken)
                || await dbContext.TemplateVersions.AnyAsync(
                    item => item.CreatedByUserId == adminUserId || item.ApprovedByUserId == adminUserId,
                    cancellationToken)
                || await dbContext.AssignmentPolicies.AnyAsync(
                    item => item.UpdatedByUserId == adminUserId || item.CursorUserId == adminUserId,
                    cancellationToken)
                || await dbContext.AssignmentEvents.AnyAsync(
                    item => item.ActorUserId == adminUserId
                        || item.PreviousUserId == adminUserId
                        || item.AssignedUserId == adminUserId,
                    cancellationToken)
                || await dbContext.Leads.AnyAsync(
                    item => item.CreatedByUserId == adminUserId,
                    cancellationToken);
            var adminUser = hasAccessAuditReferences
                ? null
                : await dbContext.AdminUsers.SingleOrDefaultAsync(item => item.Id == adminUserId, cancellationToken);
            // Keep the actor row while restrictive access-history FKs still refer to it.
            if (adminUser is not null)
            {
                dbContext.AdminUsers.Remove(adminUser);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }
    }

    public async Task LockUserAsync(
        Guid userId,
        DateTimeOffset lockoutEnd,
        CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
        var user = await userManager.FindByIdAsync(userId.ToString("D"));
        Assert.NotNull(user);
        var result = await userManager.SetLockoutEndDateAsync(user, lockoutEnd);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(error => error.Code)));
    }

    public async Task SetAccessFailedCountAsync(
        Guid userId,
        int accessFailedCount,
        CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppIdentityUser>>();
        var user = await userManager.FindByIdAsync(userId.ToString("D"));
        Assert.NotNull(user);
        for (var index = 0; index < accessFailedCount; index++)
        {
            var result = await userManager.AccessFailedAsync(user);
            Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(error => error.Code)));
        }
    }

    public async Task<bool> HasRevokedSessionAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.AuthSessions.AnyAsync(
            item => item.UserId == userId && item.RevokedAt != null,
            cancellationToken);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var values = new Dictionary<string, string?>
            {
                ["Scheduling:TenantId"] = "integration-tenant",
                ["Scheduling:OrganizerMailbox"] = "organizer@example.test",
                ["Mail:From"] = "controladoria@advgoulart.com.br",
                ["TrustedProxy:DashboardOrigin"] = "https://dashboard.justina.test",
                ["TrustedProxy:PartnerOrigin"] = "https://partner.justina.test",
                ["TrustedProxy:KnownProxies:0"] = "127.0.0.1",
                ["TrustedProxy:KnownProxies:1"] = "::1",
                ["Identity:PartnerAccessCode:HmacKey"] = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
            };
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                values["ConnectionStrings:Justina"] = connectionString;
                values["DataProtection:KeyRingPath"] = keyRingPath;
                values["DataProtection:CertificatePath"] = certificatePath;
                values["DataProtection:CertificatePassword"] = CertificatePassword;
            }

            AddOptionalExternalServiceSettings(values);
            configuration.AddInMemoryCollection(values);
        });
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new TestProxyPeerFilter());
            if (UseHistoricalCrmFixtures)
                services.AddSingleton<Justina.Api.Features.Leads.HistoricalCrmFixtures>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        try
        {
            base.Dispose(disposing);
        }
        finally
        {
            if (disposing)
            {
                try
                {
                    if (Directory.Exists(keyRingPath))
                    {
                        Directory.Delete(keyRingPath, recursive: true);
                    }

                    if (File.Exists(certificatePath))
                    {
                        File.Delete(certificatePath);
                    }
                }
                finally
                {
                    RestoreEarlyApplicationConfiguration();
                }
            }
        }
    }

    private void AddOptionalExternalServiceSettings(IDictionary<string, string?> values)
    {
        if (!string.IsNullOrWhiteSpace(storageServiceUrl))
        {
            values["Storage:BaseUrl"] = storageServiceUrl;
        }

        if (!string.IsNullOrWhiteSpace(storageServiceKey))
        {
            values["Storage:ServiceKey"] = storageServiceKey;
        }

        if (!string.IsNullOrWhiteSpace(storageBucketName))
        {
            values["Storage:DocumentsBucket"] = storageBucketName;
        }

        if (!string.IsNullOrWhiteSpace(mailpitHost))
        {
            values["Mail:Host"] = mailpitHost;
        }

        if (mailpitPort is { } parsedMailpitPort)
        {
            values["Mail:Port"] = parsedMailpitPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
            values["Mail:UseSsl"] = "false";
        }
    }

    private static string? FirstEnvironmentValue(params string[] names) => names
        .Select(Environment.GetEnvironmentVariable)
        .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static int? ParsePort(string? value) =>
        int.TryParse(value, out var parsedPort) && parsedPort is > 0 and <= 65535
            ? parsedPort
            : null;

    private void SetEarlyApplicationConfiguration()
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings__Justina"] = connectionString,
            ["DataProtection__KeyRingPath"] = keyRingPath,
            ["DataProtection__CertificatePath"] = certificatePath,
            ["DataProtection__CertificatePassword"] = CertificatePassword,
            ["Identity__PartnerAccessCode__HmacKey"] = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
        };
        originalApplicationConfiguration = values.Keys.ToDictionary(
            key => key,
            Environment.GetEnvironmentVariable,
            StringComparer.Ordinal);

        foreach (var (key, value) in values)
        {
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    private void RestoreEarlyApplicationConfiguration()
    {
        if (originalApplicationConfiguration is null)
        {
            return;
        }

        foreach (var (key, value) in originalApplicationConfiguration)
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        originalApplicationConfiguration = null;
    }

    private void CreateCertificate()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "TestCertificates", "JustinaDataProtectionTest.pfx");
        File.Copy(source, certificatePath);
    }

    private sealed class TestProxyPeerFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuePipeline) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                await continuePipeline(context);
            });
            next(app);
        };
    }
}

internal sealed class DeterministicExternalTransport : HttpMessageHandler
{
    private readonly ConcurrentQueue<HttpResponseMessage> responses = new();
    private readonly ConcurrentQueue<ExternalHttpRequest> requests = new();

    public IReadOnlyCollection<ExternalHttpRequest> Requests => requests.ToArray();

    public void EnqueueResponse(HttpResponseMessage response) => responses.Enqueue(response);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var content = request.Content is null
            ? Array.Empty<byte>()
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var headers = request.Headers
            .Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(item => item.Key, item => item.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
        requests.Enqueue(new ExternalHttpRequest(
            request.Method,
            request.RequestUri,
            headers,
            content));

        return responses.TryDequeue(out var response)
            ? response
            : new HttpResponseMessage(HttpStatusCode.OK);
    }
}

internal sealed record ExternalHttpRequest(
    HttpMethod Method,
    Uri? Uri,
    IReadOnlyDictionary<string, string[]> Headers,
    byte[] Content);
