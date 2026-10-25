using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Justina.Api.Infrastructure.Storage;

public interface IPrivateStorageClient
{
    Task UploadAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default);

    Task<PrivateStorageDownload> DownloadAsync(string objectKey, CancellationToken cancellationToken = default);

    Task DeleteAsync(string objectKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// Server-side byte transport for the private Supabase Storage bucket.
/// Authorization is deliberately left to the calling feature handler, which
/// must authorize the document and its attendance before calling this client.
/// </summary>
public sealed class PrivateStorageClient : IPrivateStorageClient
{
    private readonly HttpClient _httpClient;
    private readonly Uri _storageServiceUrl;
    private readonly string _serviceKey;
    private readonly string _bucketName;

    public PrivateStorageClient(
        HttpClient httpClient,
        Uri storageServiceUrl,
        string serviceKey,
        string bucketName)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(storageServiceUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);

        if (!storageServiceUrl.IsAbsoluteUri
            || (storageServiceUrl.Scheme != Uri.UriSchemeHttp && storageServiceUrl.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(storageServiceUrl.Query)
            || !string.IsNullOrEmpty(storageServiceUrl.Fragment))
        {
            throw new ArgumentException("Storage service URL must be an absolute HTTP(S) base URL.", nameof(storageServiceUrl));
        }

        _httpClient = httpClient;
        _storageServiceUrl = new Uri(storageServiceUrl.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        _serviceKey = serviceKey;
        _bucketName = bucketName;
    }

    /// <summary>Uploads bytes without creating a public or signed URL.</summary>
    public async Task UploadAsync(
        string objectKey,
        Stream content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);

        using var request = CreateRequest(HttpMethod.Post, GetObjectUri(objectKey));
        request.Headers.TryAddWithoutValidation("x-upsert", "false");
        request.Content = new StreamContent(content);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        EnsureSuccess(response, "upload");
    }

    /// <summary>Streams bytes from Storage while keeping the HTTP response alive.</summary>
    public async Task<PrivateStorageDownload> DownloadAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, GetObjectUri(objectKey));
        var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var statusCode = response.StatusCode;
            response.Dispose();
            throw CreateStorageException(statusCode, "download");
        }

        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new PrivateStorageDownload(
                stream,
                response.Content.Headers.ContentType?.ToString(),
                response.Content.Headers.ContentLength,
                response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Deletes an object; a missing object is treated as already cleaned up.</summary>
    public async Task DeleteAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        _ = ValidateObjectKey(objectKey);
        using var request = CreateRequest(HttpMethod.Delete, GetBucketObjectUri());
        request.Content = JsonContent.Create(new { prefixes = new[] { objectKey } });
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        EnsureSuccess(response, "delete");
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri requestUri)
    {
        var request = new HttpRequestMessage(method, requestUri);
        request.Headers.TryAddWithoutValidation("apikey", _serviceKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _serviceKey);
        return request;
    }

    private Uri GetObjectUri(string objectKey)
    {
        var segments = ValidateObjectKey(objectKey);
        var encodedKey = string.Join('/', segments.Select(Uri.EscapeDataString));
        var encodedBucket = Uri.EscapeDataString(_bucketName);
        return new Uri(_storageServiceUrl, $"object/{encodedBucket}/{encodedKey}");
    }

    private Uri GetBucketObjectUri()
    {
        var encodedBucket = Uri.EscapeDataString(_bucketName);
        return new Uri(_storageServiceUrl, $"object/{encodedBucket}");
    }

    private static string[] ValidateObjectKey(string objectKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);

        var segments = objectKey.Split('/');
        if (segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".."))
        {
            throw new ArgumentException("Storage object key must contain non-empty path segments.", nameof(objectKey));
        }

        return segments;
    }

    private static void EnsureSuccess(HttpResponseMessage response, string operation)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw CreateStorageException(response.StatusCode, operation);
        }
    }

    private static HttpRequestException CreateStorageException(HttpStatusCode statusCode, string operation) =>
        new($"Private Storage {operation} failed with HTTP {(int)statusCode}.", null, statusCode);
}

/// <summary>A streamed download whose lifetime owns the underlying HTTP response.</summary>
public sealed class PrivateStorageDownload : IAsyncDisposable, IDisposable
{
    private readonly HttpResponseMessage _response;

    internal PrivateStorageDownload(
        Stream content,
        string? contentType,
        long? contentLength,
        HttpResponseMessage response)
    {
        Content = content;
        ContentType = contentType;
        ContentLength = contentLength;
        _response = response;
    }

    public Stream Content { get; }

    public string? ContentType { get; }

    public long? ContentLength { get; }

    public void Dispose()
    {
        Content.Dispose();
        _response.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync();
        _response.Dispose();
    }
}
