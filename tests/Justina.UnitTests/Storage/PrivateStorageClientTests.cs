using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Justina.Api.Infrastructure.Storage;

namespace Justina.UnitTests.Storage;

public sealed class PrivateStorageClientTests
{
    private static readonly Uri StorageUrl = new("http://storage.test:5000");
    private const string ServiceKey = "server-only-test-key";
    private const string BucketName = "justina-documents-test";

    [Fact]
    public async Task Upload_streams_bytes_to_private_object_endpoint_with_server_credentials()
    {
        using var payload = new MemoryStream(Encoding.UTF8.GetBytes("pdf-bytes"));
        HttpMethod? method = null;
        Uri? requestUri = null;
        string? apiKey = null;
        string? authorization = null;
        string? upsert = null;
        string? contentType = null;
        string? body = null;

        var client = CreateClient(async (request, cancellationToken) =>
        {
            method = request.Method;
            requestUri = request.RequestUri;
            apiKey = request.Headers.GetValues("apikey").Single();
            authorization = request.Headers.Authorization?.ToString();
            upsert = request.Headers.GetValues("x-upsert").Single();
            contentType = request.Content?.Headers.ContentType?.MediaType;
            body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await client.UploadAsync("attendance-1/document-1.pdf", payload, "application/pdf", TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("object/justina-documents-test/attendance-1/document-1.pdf", EscapedPath(requestUri!));
        Assert.Equal(ServiceKey, apiKey);
        Assert.Equal($"Bearer {ServiceKey}", authorization);
        Assert.Equal("false", upsert);
        Assert.Equal("application/pdf", contentType);
        Assert.Equal("pdf-bytes", body);
        Assert.DoesNotContain("sign", requestUri!.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Download_streams_private_object_and_exposes_only_content_metadata()
    {
        var bytes = Encoding.UTF8.GetBytes("private-pdf");
        HttpMethod? method = null;
        Uri? requestUri = null;
        string? apiKey = null;

        var client = CreateClient((request, _) =>
        {
            method = request.Method;
            requestUri = request.RequestUri;
            apiKey = request.Headers.GetValues("apikey").Single();
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        await using var download = await client.DownloadAsync("attendance-1/report #1.pdf", TestContext.Current.CancellationToken);
        using var received = new MemoryStream();
        await download.Content.CopyToAsync(received, TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, method);
        Assert.Equal("object/justina-documents-test/attendance-1/report%20%231.pdf", EscapedPath(requestUri!));
        Assert.Equal(ServiceKey, apiKey);
        Assert.Equal("application/pdf", download.ContentType);
        Assert.Equal((long?)bytes.Length, download.ContentLength);
        Assert.Equal(bytes, received.ToArray());
    }

    [Fact]
    public async Task Delete_uses_private_object_endpoint_and_treats_missing_object_as_cleaned_up()
    {
        HttpMethod? method = null;
        Uri? requestUri = null;
        string? body = null;
        var client = CreateClient(async (request, cancellationToken) =>
        {
            method = request.Method;
            requestUri = request.RequestUri;
            body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        await client.DeleteAsync("attendance-1/document-1.pdf", TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Delete, method);
        Assert.Equal("object/justina-documents-test", EscapedPath(requestUri!));
        using var payload = JsonDocument.Parse(body!);
        Assert.Equal(new[] { "prefixes" }, payload.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(
            new[] { "attendance-1/document-1.pdf" },
            payload.RootElement.GetProperty("prefixes").EnumerateArray().Select(prefix => prefix.GetString()));
    }

    [Theory]
    [InlineData("attendance/../outside.pdf")]
    [InlineData("attendance/./document.pdf")]
    public async Task Object_keys_reject_dot_segments_before_sending_a_request(string objectKey)
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("No request should be sent for an invalid object key."));
        var client = new PrivateStorageClient(
            new HttpClient(handler),
            StorageUrl,
            ServiceKey,
            BucketName);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.DownloadAsync(objectKey, TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task Storage_errors_preserve_status_without_exposing_response_body()
    {
        const string sensitiveBody = "internal storage credential details";
        var client = CreateClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(sensitiveBody)
        }));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.DownloadAsync("attendance-1/document-1.pdf", TestContext.Current.CancellationToken));

        Assert.Equal((HttpStatusCode?)HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.DoesNotContain(sensitiveBody, exception.Message, StringComparison.Ordinal);
    }

    private static PrivateStorageClient CreateClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    {
        var handler = new FakeHttpMessageHandler(send);
        return new PrivateStorageClient(new HttpClient(handler), StorageUrl, ServiceKey, BucketName);
    }

    private static string EscapedPath(Uri requestUri) =>
        requestUri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);

    private sealed class FakeHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return send(request, cancellationToken);
        }
    }
}
