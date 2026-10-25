using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace Justina.Dashboard.Client.Features.PreContracts;

internal sealed class PreContractApiClient(HttpClient http)
{
    private const string Api = "/api/v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public Task<PreContractApiResponse<PreContractReviewResponse>> GetStatusAsync(
        Guid attendanceId,
        int minuteVersion,
        CancellationToken cancellationToken) =>
        SendAsync<PreContractReviewResponse>(
            HttpMethod.Get,
            $"{Api}/attendances/{attendanceId:D}/pre-contract/{minuteVersion}",
            body: null,
            idempotencyKey: null,
            cancellationToken);

    public Task<PreContractApiResponse<PreContractResumeResponse>> ResumeAsync(
        Guid attendanceId,
        PreContractResumeRequest requestBody,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        SendJsonAsync<PreContractResumeRequest, PreContractResumeResponse>(
            HttpMethod.Post,
            $"{Api}/attendances/{attendanceId:D}/pre-contract",
            requestBody,
            idempotencyKey,
            cancellationToken);

    private async Task<PreContractApiResponse<TResponse>> SendJsonAsync<TRequest, TResponse>(
        HttpMethod method,
        string path,
        TRequest body,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var csrf = await GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body, options: JsonOptions)
        };
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        PrepareBrowserRequest(request);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await ReadResponseAsync<TResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PreContractApiResponse<TResponse>> SendAsync<TResponse>(
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        PrepareBrowserRequest(request);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await ReadResponseAsync<TResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetCsrfTokenAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync<CsrfTokenResponse>(
            HttpMethod.Get,
            $"{Api}/auth/csrf",
            body: null,
            idempotencyKey: null,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(response.Value?.Token))
        {
            throw new HttpRequestException("The security token could not be loaded.");
        }

        return response.Value.Token;
    }

    private static async Task<PreContractApiResponse<T>> ReadResponseAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var value = response.Content.Headers.ContentLength == 0
                ? default
                : await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken).ConfigureAwait(false);
            return new PreContractApiResponse<T>(response.StatusCode, value, null, null);
        }

        string? code = null;
        long? currentRevision = null;
        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (document.RootElement.TryGetProperty("code", out var codeValue)
                && codeValue.ValueKind == JsonValueKind.String)
            {
                code = codeValue.GetString();
            }

            if (document.RootElement.TryGetProperty("operationRevision", out var revisionValue)
                && revisionValue.TryGetInt64(out var revision))
            {
                currentRevision = revision;
            }
        }
        catch (JsonException)
        {
            // Keep the status code when the host returns an empty or non-JSON failure.
        }

        return new PreContractApiResponse<T>(response.StatusCode, default, code, currentRevision);
    }

    private static void PrepareBrowserRequest(HttpRequestMessage request)
    {
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        request.SetBrowserRequestCredentials(BrowserRequestCredentials.SameOrigin);
    }
}

internal sealed record PreContractApiResponse<T>(HttpStatusCode StatusCode, T? Value, string? Code, long? CurrentRevision)
{
    public string? UserMessage => StatusCode switch
    {
        HttpStatusCode.Unauthorized => "Sua sessão interna expirou. Entre novamente para continuar.",
        HttpStatusCode.Forbidden => "Sua conta não tem acesso a esta operação.",
        HttpStatusCode.NotFound => "O atendimento ou a versão da ata não está disponível nesta área.",
        HttpStatusCode.Conflict => "A operação mudou no servidor. Recarregue o estado antes de continuar.",
        _ => "A solicitação não foi concluída pelo servidor. Tente novamente mais tarde."
    };
}

internal sealed record PreContractReviewResponse(
    Guid AttendanceId,
    int Version,
    string State,
    Guid? OperationId,
    string? OperationState,
    long? OperationRevision,
    string? PendingReasonCode,
    int? GeneratedVersion,
    DateTimeOffset? GeneratedAt,
    IReadOnlyList<PreContractGap> Gaps,
    IReadOnlyList<PreContractTemplateChoice> Choices);

internal sealed record PreContractGap(string FieldKey, string ReasonCode);

internal sealed record PreContractTemplateChoice(
    Guid TemplateId,
    int TemplateVersion,
    string TemplateName,
    string ServiceKey,
    string TypeKey);

internal sealed record PreContractResumeRequest(
    int Version,
    long ExpectedOperationRevision,
    Guid? SelectedTemplateId,
    int? SelectedTemplateVersion,
    string? SelectionReason);

internal sealed record PreContractResumeResponse(
    Guid? OperationId,
    long? OperationRevision,
    string State,
    int? GeneratedVersion);

internal sealed record CsrfTokenResponse(string Token);
