using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Documents;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.IntegrationTests.External;

[Collection(AuthApiTestCollection.Name)]
public sealed class PrivateStorageTests
{
    private static readonly byte[] PdfPayload = Encoding.ASCII.GetBytes(
        "%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");

    [Fact]
    public async Task Delete_uses_the_storage_remove_endpoint_with_a_validated_object_prefix()
    {
        using var transport = new DeterministicExternalTransport();
        using var httpClient = new HttpClient(transport, disposeHandler: false);
        var storageClient = new PrivateStorageClient(
            httpClient,
            new Uri("https://storage.example.test/storage/v1"),
            "test-service-key",
            "private-documents");

        await storageClient.DeleteAsync("folder/my document.pdf", TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal(
            new Uri("https://storage.example.test/storage/v1/object/private-documents"),
            request.Uri);
        Assert.Equal("test-service-key", Assert.Single(request.Headers["apikey"]));
        using var body = JsonDocument.Parse(request.Content);
        Assert.Equal(
            "folder/my document.pdf",
            Assert.Single(body.RootElement.GetProperty("prefixes").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Private_bucket_round_trip_preserves_bytes_and_metadata_and_denies_public_access()
    {
        var settings = ReadLocalStorageSettings();
        Assert.SkipWhen(settings is null, LocalStorageSettings.SkipReason);
        var localSettings = settings!;
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storageHttpClient = CreateHttpClient();
        var storageClient = new PrivateStorageClient(
            storageHttpClient,
            localSettings.ServiceUrl,
            localSettings.ServiceKey,
            localSettings.Bucket);
        using var anonymousHttpClient = CreateHttpClient();
        var objectKey = $"t053/{Guid.NewGuid():N}/private-document.pdf";

        try
        {
            using var uploadContent = new MemoryStream(PdfPayload, writable: false);
            await storageClient.UploadAsync(objectKey, uploadContent, "application/pdf", cancellationToken);

            await using var download = await storageClient.DownloadAsync(objectKey, cancellationToken);
            using var receivedContent = new MemoryStream();
            await download.Content.CopyToAsync(receivedContent, cancellationToken);

            Assert.Equal(PdfPayload, receivedContent.ToArray());
            Assert.Equal("application/pdf", download.ContentType?.Split(';')[0].Trim());
            Assert.Equal((long?)PdfPayload.Length, download.ContentLength);

            using var publicResponse = await anonymousHttpClient.GetAsync(
                localSettings.GetPublicObjectUri(objectKey),
                cancellationToken);
            var publicStatusCode = (int)publicResponse.StatusCode;
            Assert.True(
                publicStatusCode >= (int)HttpStatusCode.BadRequest
                    && publicStatusCode < (int)HttpStatusCode.InternalServerError,
                $"An object in the configured private bucket must not be retrievable through the unauthenticated public endpoint; received HTTP {publicStatusCode}.");
        }
        finally
        {
            await storageClient.DeleteAsync(objectKey, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Metadata_failure_after_real_storage_upload_reconciles_the_orphaned_object()
    {
        var settings = ReadLocalStorageSettings();
        Assert.SkipWhen(settings is null, LocalStorageSettings.SkipReason);

        var cancellationToken = TestContext.Current.CancellationToken;
        var localSettings = settings!;
        using var factory = new RealStoragePartialFailureTestFactory(localSettings);
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);

        AppIdentityUser? user = null;
        Guid? attendanceId = null;
        Guid? partnerId = null;
        string? objectKey = null;

        try
        {
            user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);

            using var response = await UploadInitialPdfAsync(client, csrf, attendanceId.Value, cancellationToken);
            Assert.False(
                response.IsSuccessStatusCode,
                "A private object without committed document metadata must not be acknowledged as a successful upload.");
            Assert.True(factory.StorageState.UploadSucceeded, "The local Storage API must accept the upload before the metadata failure is injected.");
            Assert.True(factory.StorageState.DeleteSucceeded, "The durable cleanup intent must reconcile the orphaned object.");
            objectKey = factory.StorageState.ObjectKey;
            Assert.False(string.IsNullOrWhiteSpace(objectKey));
            var uploadedObjectKey = objectKey!;

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var cleanupIntent = await dbContext.DocumentObjectCleanupIntents
                    .SingleAsync(item => item.ObjectKey == uploadedObjectKey, cancellationToken);

                Assert.Equal(DocumentObjectCleanupEntity.CompletedState, cleanupIntent.State);
                Assert.Equal(1, cleanupIntent.AttemptCount);
                Assert.False(await dbContext.Documents.AnyAsync(item => item.ObjectKey == uploadedObjectKey, cancellationToken));
            }

            var missingObject = await Assert.ThrowsAsync<HttpRequestException>(() =>
                factory.StorageClient.DownloadAsync(uploadedObjectKey, cancellationToken));
            Assert.Equal((HttpStatusCode?)HttpStatusCode.BadRequest, missingObject.StatusCode);

            using var missingObjectRequest = new HttpRequestMessage(
                HttpMethod.Get,
                localSettings.GetPrivateObjectUri(uploadedObjectKey));
            missingObjectRequest.Headers.Add("apikey", localSettings.ServiceKey);
            missingObjectRequest.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                localSettings.ServiceKey);
            using var missingObjectHttpClient = CreateHttpClient();
            using var missingObjectResponse = await missingObjectHttpClient.SendAsync(
                missingObjectRequest,
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, missingObjectResponse.StatusCode);
            using var missingObjectError = await missingObjectResponse.Content.ReadFromJsonAsync<JsonDocument>(
                cancellationToken: cancellationToken);
            Assert.NotNull(missingObjectError);
            Assert.Equal("404", missingObjectError.RootElement.GetProperty("statusCode").GetString());
            Assert.Equal("not_found", missingObjectError.RootElement.GetProperty("error").GetString());
            Assert.Equal("NoSuchKey", missingObjectError.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            try
            {
                var cleanupObjectKey = objectKey ?? factory.StorageState.ObjectKey;
                if (!string.IsNullOrWhiteSpace(cleanupObjectKey))
                {
                    await factory.StorageClient.DeleteAsync(cleanupObjectKey, CancellationToken.None);
                }
            }
            finally
            {
                try
                {
                    if (attendanceId is not null)
                    {
                        await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, CancellationToken.None);
                    }
                }
                finally
                {
                    try
                    {
                        if (partnerId is not null)
                        {
                            await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, CancellationToken.None);
                        }
                    }
                    finally
                    {
                        if (user is not null)
                        {
                            await factory.DeleteUserAsync(user.Id, CancellationToken.None);
                        }
                    }
                }
            }
        }
    }

    private static LocalStorageSettings? ReadLocalStorageSettings()
    {
        var baseUrl = FirstEnvironmentValue("JUSTINA_TEST_SUPABASE_URL", "Storage__BaseUrl");
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var serviceUrl)
            || (serviceUrl.Scheme != Uri.UriSchemeHttp && serviceUrl.Scheme != Uri.UriSchemeHttps)
            || !(serviceUrl.IsLoopback
                || string.Equals(serviceUrl.Host, "storage", StringComparison.OrdinalIgnoreCase)
                || serviceUrl.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var serviceKey = FirstEnvironmentValue("JUSTINA_TEST_STORAGE_SERVICE_KEY", "Storage__ServiceKey");
        var bucket = FirstEnvironmentValue("JUSTINA_TEST_STORAGE_BUCKET", "Storage__DocumentsBucket");
        if (string.IsNullOrWhiteSpace(serviceKey) || string.IsNullOrWhiteSpace(bucket))
        {
            return null;
        }

        return new LocalStorageSettings(serviceUrl, serviceKey, bucket);
    }

    private static string? FirstEnvironmentValue(params string[] names) => names
        .Select(Environment.GetEnvironmentVariable)
        .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static HttpClient CreateHttpClient() => new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static async Task<Guid> RegisterLeadAsync(
        HttpClient client,
        string csrf,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            client,
            HttpMethod.Post,
            "/api/v1/leads",
            csrf,
            new
            {
                partnerId,
                name = "Cliente de teste",
                contact = "+5511999999999",
                email = $"lead-{Guid.NewGuid():N}@example.test",
                reason = "Consulta jurídica inicial",
                partyKind = "individual",
                taxIdentifier = "52998224725"
            },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.GetProperty("attendanceId").GetGuid();
    }

    private static async Task<HttpResponseMessage> UploadInitialPdfAsync(
        HttpClient client,
        string csrf,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(PdfPayload);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        content.Add(file, "file", "metadata-failure.pdf");

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/attendances/{attendanceId:D}/documents")
        {
            Content = content
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return await client.SendAsync(request, cancellationToken);
    }

    private sealed record LocalStorageSettings(Uri ServiceUrl, string ServiceKey, string Bucket)
    {
        public static string SkipReason =>
            "Set JUSTINA_TEST_SUPABASE_URL, JUSTINA_TEST_STORAGE_SERVICE_KEY, and JUSTINA_TEST_STORAGE_BUCKET (or their Storage__ equivalents) to a local Supabase Storage service. Remote URLs are not used by this test.";

        public Uri GetPublicObjectUri(string objectKey)
        {
            var baseUrl = new Uri(ServiceUrl.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
            var encodedKey = string.Join('/', objectKey.Split('/').Select(Uri.EscapeDataString));
            var encodedBucket = Uri.EscapeDataString(Bucket);
            return new Uri(baseUrl, $"object/public/{encodedBucket}/{encodedKey}");
        }

        public Uri GetPrivateObjectUri(string objectKey)
        {
            var baseUrl = new Uri(ServiceUrl.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
            var encodedKey = string.Join('/', objectKey.Split('/').Select(Uri.EscapeDataString));
            var encodedBucket = Uri.EscapeDataString(Bucket);
            return new Uri(baseUrl, $"object/{encodedBucket}/{encodedKey}");
        }
    }

    private sealed class RealStoragePartialFailureTestFactory : JustinaWebApplicationFactory
    {
        private readonly HttpClient storageHttpClient = CreateHttpClient();
        private readonly LocalStorageSettings storageSettings;
        private readonly IPrivateStorageClient storageClient;

        public RealStoragePartialFailureTestFactory(LocalStorageSettings settings)
        {
            storageSettings = settings;
            StorageState = new RealStorageTestState();
            storageClient = new TrackingRealStorageClient(
                new PrivateStorageClient(
                    storageHttpClient,
                    settings.ServiceUrl,
                    settings.ServiceKey,
                    settings.Bucket),
                StorageState);
        }

        public RealStorageTestState StorageState { get; }

        public IPrivateStorageClient StorageClient => storageClient;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:BaseUrl"] = storageSettings.ServiceUrl.AbsoluteUri,
                    ["Storage:ServiceKey"] = storageSettings.ServiceKey,
                    ["Storage:DocumentsBucket"] = storageSettings.Bucket
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPrivateStorageClient>();
                services.AddSingleton(storageClient);
                services.AddSingleton(StorageState);
                services.AddSingleton<ISaveChangesInterceptor>(new FailDocumentMetadataSaveInterceptor(StorageState));
                services.AddDbContext<JustinaDbContext>((serviceProvider, options) =>
                    options.AddInterceptors(serviceProvider.GetServices<ISaveChangesInterceptor>()));
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                storageHttpClient.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class RealStorageTestState
    {
        public bool UploadSucceeded { get; set; }

        public bool DeleteSucceeded { get; set; }

        public string? ObjectKey { get; set; }
    }

    private sealed class TrackingRealStorageClient(
        IPrivateStorageClient inner,
        RealStorageTestState state) : IPrivateStorageClient
    {
        public async Task UploadAsync(
            string objectKey,
            Stream content,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            await inner.UploadAsync(objectKey, content, contentType, cancellationToken);
            state.ObjectKey = objectKey;
            state.UploadSucceeded = true;
        }

        public Task<PrivateStorageDownload> DownloadAsync(
            string objectKey,
            CancellationToken cancellationToken = default) =>
            inner.DownloadAsync(objectKey, cancellationToken);

        public async Task DeleteAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            await inner.DeleteAsync(objectKey, cancellationToken);
            state.DeleteSucceeded = true;
        }
    }

    private sealed class FailDocumentMetadataSaveInterceptor(RealStorageTestState state) : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
        {
            ThrowIfDocumentMetadataIsBeingSaved(eventData.Context);
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDocumentMetadataIsBeingSaved(eventData.Context);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        private void ThrowIfDocumentMetadataIsBeingSaved(DbContext? context)
        {
            if (!state.UploadSucceeded)
            {
                return;
            }

            if (context?.ChangeTracker.Entries().Any(entry =>
                    entry.Metadata.ClrType == typeof(DocumentObjectCleanupEntity)
                    && entry.State == EntityState.Added) == true)
            {
                throw new InvalidOperationException("Cleanup intent must be persisted before private Storage upload.");
            }

            if (context?.ChangeTracker.Entries().Any(entry =>
                    entry.Metadata.ClrType == typeof(DocumentEntity)
                    && entry.State is EntityState.Added or EntityState.Modified) == true)
            {
                throw new InvalidOperationException("Simulated document metadata persistence failure after Storage upload.");
            }
        }
    }
}
