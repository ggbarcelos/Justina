using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace Justina.Dashboard.Client.Features.Minutes;

internal sealed class MinutesReviewApiClient(HttpClient http)
{
    private const string Api = "/api/v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public Task<ApiResponse<MinutesReviewResponse>> GetReviewAsync(Guid attendanceId, CancellationToken cancellationToken) =>
        SendAsync<MinutesReviewResponse>(HttpMethod.Get, $"{Api}/attendances/{attendanceId:D}/minutes", body: null, cancellationToken);

    public Task<ApiResponse<MinuteVersionResponse>> SaveAsync(
        Guid attendanceId,
        Guid meetingId,
        int expectedVersion,
        IReadOnlyList<ManualMinuteFieldRequest> fields,
        CancellationToken cancellationToken) =>
        SendJsonAsync<SaveManualMinutesRequest, MinuteVersionResponse>(
            HttpMethod.Put,
            $"{Api}/attendances/{attendanceId:D}/minutes",
            new SaveManualMinutesRequest(meetingId, expectedVersion, fields),
            idempotencyKey: null,
            cancellationToken);

    public Task<ApiResponse<MinuteConfirmationResponse>> ConfirmAsync(
        Guid attendanceId,
        int version,
        bool advanceToProposal,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        SendJsonAsync<ConfirmMinutesRequest, MinuteConfirmationResponse>(
            HttpMethod.Post,
            $"{Api}/attendances/{attendanceId:D}/minutes/confirm",
            new ConfirmMinutesRequest(version, advanceToProposal),
            idempotencyKey,
            cancellationToken);

    private async Task<ApiResponse<TResponse>> SendJsonAsync<TRequest, TResponse>(
        HttpMethod method,
        string path,
        TRequest body,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var csrfToken = await GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body, options: JsonOptions)
        };
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrfToken);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        PrepareBrowserRequest(request);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await ReadResponseAsync<TResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ApiResponse<T>> SendAsync<T>(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        PrepareBrowserRequest(request);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await ReadResponseAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetCsrfTokenAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync<CsrfTokenResponse>(
            HttpMethod.Get,
            $"{Api}/auth/csrf",
            body: null,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(response.Value?.Token))
        {
            throw new HttpRequestException("The security token could not be loaded.");
        }

        return response.Value.Token;
    }

    private static async Task<ApiResponse<T>> ReadResponseAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var value = response.Content.Headers.ContentLength == 0
                ? default
                : await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken).ConfigureAwait(false);
            return new ApiResponse<T>(response.StatusCode, value, null, null);
        }

        string? code = null;
        int? currentVersion = null;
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

            if (document.RootElement.TryGetProperty("currentVersion", out var versionValue)
                && versionValue.TryGetInt32(out var version))
            {
                currentVersion = version;
            }
        }
        catch (JsonException)
        {
            // Keep the status code when the host returns an empty or non-JSON failure.
        }

        return new ApiResponse<T>(response.StatusCode, default, code, currentVersion);
    }

    private static void PrepareBrowserRequest(HttpRequestMessage request)
    {
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        request.SetBrowserRequestCredentials(BrowserRequestCredentials.SameOrigin);
    }
}

internal sealed record ApiResponse<T>(HttpStatusCode StatusCode, T? Value, string? Code, int? CurrentVersion)
{
    public string? UserMessage => StatusCode switch
    {
        HttpStatusCode.Unauthorized => "Sua sessão interna expirou. Entre novamente para continuar.",
        HttpStatusCode.Forbidden => "Sua conta não tem acesso a esta ação.",
        HttpStatusCode.NotFound => "O atendimento ou a reunião não está disponível nesta área.",
        HttpStatusCode.BadRequest => "O servidor recusou os dados enviados. Revise os campos.",
        HttpStatusCode.Conflict => "O servidor identificou um conflito. Recarregue o estado antes de continuar.",
        _ => "A solicitação não foi concluída pelo servidor. Tente novamente mais tarde."
    };
}

internal sealed record CsrfTokenResponse(string Token);
internal sealed record MinutesReviewResponse(
    Guid AttendanceId,
    Guid MeetingId,
    bool HasMinutes,
    int Version,
    string State,
    IReadOnlyList<MinutesReviewFieldResponse> Fields);
internal sealed record MinutesReviewFieldResponse(
    string Name,
    string? Value,
    string State,
    string SourceOrigin,
    Guid? SourceContentId,
    DateTimeOffset AuthoredAt,
    DateTimeOffset? ConfirmedAt);
internal sealed record SaveManualMinutesRequest(Guid MeetingId, int ExpectedVersion, IReadOnlyList<ManualMinuteFieldRequest> Fields);
internal sealed record ManualMinuteFieldRequest(string Name, string? Value);
internal sealed record ConfirmMinutesRequest(int Version, bool AdvanceToProposal);
internal sealed record MinuteVersionResponse(Guid MeetingId, Guid AttendanceId, int Version, string State);
internal sealed record MinuteConfirmationResponse(int MinuteVersion, string MinuteState, string PreContractState, Guid? OperationId, string? ReasonCode);
