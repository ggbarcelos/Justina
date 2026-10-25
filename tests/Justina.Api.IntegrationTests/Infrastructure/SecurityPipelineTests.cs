using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Storage;
using Justina.Api.IntegrationTests.Features.Access;

namespace Justina.Api.IntegrationTests.Infrastructure;

[Collection(AuthApiTestCollection.Name)]
public sealed class SecurityPipelineTests
{
    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Upload_mutations_require_csrf_before_route_dispatch(string method)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new JustinaWebApplicationFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(
            new HttpMethod(method),
            "/api/v1/attendances/00000000-0000-0000-0000-000000000001/documents")
        {
            Content = new ByteArrayContent([0x25, 0x50, 0x44, 0x46])
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A valid CSRF token is required.", await ReadTitleAsync(response, cancellationToken));
    }

    [Fact]
    public async Task Internal_identity_cookie_is_not_accepted_by_a_separate_test_host()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var firstFactory = new JustinaWebApplicationFactory();
        Assert.SkipWhen(!firstFactory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run Identity route tests.");

        await firstFactory.MigrateAsync(cancellationToken);
        var user = await firstFactory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        try
        {
            using var firstClient = firstFactory.CreateInternalClient();
            var csrf = await firstClient.GetFromJsonAsync<CsrfTokenResponse>(
                "/api/v1/auth/csrf", cancellationToken);
            Assert.NotNull(csrf?.Token);

            using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/internal/login")
            {
                Content = JsonContent.Create(new InternalLoginRequest(user.Email, "Correct-password-1!"))
            };
            loginRequest.Headers.Add("X-CSRF-Token", csrf!.Token);
            using var loginResponse = await firstClient.SendAsync(loginRequest, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
            Assert.True(loginResponse.Headers.TryGetValues("Set-Cookie", out var setCookieHeaders));
            var cookie = setCookieHeaders!.Single(value =>
                value.StartsWith("__Host-Justina.Dashboard=", StringComparison.Ordinal));
            var cookiePair = cookie.Split(';')[0];

            using var secondFactory = new JustinaWebApplicationFactory();
            await secondFactory.MigrateAsync(cancellationToken);
            using var secondClient = secondFactory.CreateInternalClient();
            secondClient.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookiePair);

            using var sessionResponse = await secondClient.GetAsync("/api/v1/auth/session", cancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, sessionResponse.StatusCode);
        }
        finally
        {
            await firstFactory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Private_storage_adapter_uses_a_deterministic_private_transport()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new JustinaWebApplicationFactory();
        factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
        using var httpClient = factory.CreateExternalHttpClient();
        var storage = new PrivateStorageClient(
            httpClient,
            new Uri("https://storage.justina.test/storage/v1"),
            "test-service-role-key",
            "private-legal");
        var bytes = new byte[] { 0x25, 0x50, 0x44, 0x46 };

        await storage.UploadAsync("attendances/case-1/document.pdf", new MemoryStream(bytes), "application/pdf", cancellationToken);

        var request = Assert.Single(factory.ExternalTransport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "/storage/v1/object/private-legal/attendances/case-1/document.pdf",
            request.Uri?.AbsolutePath);
        Assert.Equal("test-service-role-key", Assert.Single(request.Headers["apikey"]));
        Assert.Equal("Bearer test-service-role-key", Assert.Single(request.Headers["Authorization"]));
        Assert.Equal("false", Assert.Single(request.Headers["x-upsert"]));
        Assert.Equal(bytes, request.Content);
    }

    [Fact]
    public async Task Private_storage_failure_preserves_the_external_status_code()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new JustinaWebApplicationFactory();
        factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var httpClient = factory.CreateExternalHttpClient();
        var storage = new PrivateStorageClient(
            httpClient,
            new Uri("https://storage.justina.test/storage/v1"),
            "test-service-role-key",
            "private-legal");

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            storage.UploadAsync("attendances/case-1/document.pdf", Stream.Null, "application/pdf", cancellationToken));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    private static async Task<string?> ReadTitleAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null;
    }
}
