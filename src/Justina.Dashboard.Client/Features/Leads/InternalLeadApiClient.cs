using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace Justina.Dashboard.Client.Features.Leads;

internal sealed class InternalLeadApiClient(HttpClient http)
{
    private const string Api = "/api/v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public Task<LeadApiResponse<PagedLeadResponse<LeadPartnerOption>>> GetActivePartnersAsync(CancellationToken cancellationToken) =>
        SendAsync<PagedLeadResponse<LeadPartnerOption>>(
            $"{Api}/partners?state=active&page=1&pageSize=100",
            cancellationToken);

    public Task<LeadApiResponse<RegisterLeadResponse>> RegisterAsync(
        RegisterLeadRequest requestBody,
        CancellationToken cancellationToken) =>
        SendJsonAsync<RegisterLeadRequest, RegisterLeadResponse>(
            HttpMethod.Post,
            $"{Api}/leads",
            requestBody,
            idempotencyKey: null,
            cancellationToken);

    public Task<LeadApiResponse<AttendanceQueueResponse>> GetQueueAsync(
        string? stage,
        string? status,
        string? temperature,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(stage))
        {
            query.Add($"stage={Uri.EscapeDataString(stage.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query.Add($"status={Uri.EscapeDataString(status.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(temperature))
        {
            query.Add($"temperature={Uri.EscapeDataString(temperature.Trim())}");
        }

        return SendAsync<AttendanceQueueResponse>($"{Api}/attendances?{string.Join('&', query)}", cancellationToken);
    }

    public Task<LeadApiResponse<AttendanceDetailResponse>> GetAttendanceAsync(
        Guid attendanceId,
        CancellationToken cancellationToken) =>
        SendAsync<AttendanceDetailResponse>($"{Api}/attendances/{attendanceId:D}", cancellationToken);

    public Task<LeadApiResponse<IReadOnlyList<MeetingRequestSummary>>> GetMeetingRequestsAsync(CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MeetingRequestSummary>>($"{Api}/meeting-requests", cancellationToken);

    public Task<LeadApiResponse<IReadOnlyList<MeetingRequestParticipantSummary>>> GetMeetingRequestParticipantsAsync(CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<MeetingRequestParticipantSummary>>($"{Api}/meeting-request-participants", cancellationToken);

    public Task<LeadApiResponse<MeetingRequestAvailabilitySummary>> GetMeetingRequestAvailabilityAsync(
        Guid attendanceId,
        Guid participantUserId,
        CancellationToken cancellationToken) =>
        SendAsync<MeetingRequestAvailabilitySummary>(
            $"{Api}/attendances/{attendanceId:D}/meeting-request/availability?participantUserId={participantUserId:D}", cancellationToken);

    public Task<LeadApiResponse<LeadEditResponse>> ForwardMeetingRequestAsync(
        Guid attendanceId,
        Guid participantUserId,
        long expectedVersion,
        CancellationToken cancellationToken) =>
        SendJsonAsync<MeetingRequestForwardRequest, LeadEditResponse>(HttpMethod.Put,
            $"{Api}/attendances/{attendanceId:D}/meeting-request/forward",
            new(participantUserId, expectedVersion), null, cancellationToken);

    public Task<LeadApiResponse<LeadEditResponse>> RequestMoreMeetingOptionsAsync(Guid attendanceId, long expectedVersion, CancellationToken cancellationToken) =>
        SendJsonAsync<MeetingRequestVersionRequest, LeadEditResponse>(HttpMethod.Put,
            $"{Api}/attendances/{attendanceId:D}/meeting-request/more-options", new(expectedVersion), null, cancellationToken);

    public Task<LeadApiResponse<LeadEditResponse>> ScheduleMeetingRequestAsync(Guid attendanceId, MeetingRequestScheduleRequest request, CancellationToken cancellationToken) =>
        SendJsonAsync<MeetingRequestScheduleRequest, LeadEditResponse>(HttpMethod.Put,
            $"{Api}/attendances/{attendanceId:D}/meeting-request/schedule", request, null, cancellationToken);

    public Task<LeadApiResponse<CommercialFollowUpResponse>> UpdateCommercialFollowUpAsync(
        Guid attendanceId,
        CommercialFollowUpRequest requestBody,
        CancellationToken cancellationToken) =>
        SendJsonAsync<CommercialFollowUpRequest, CommercialFollowUpResponse>(
            HttpMethod.Put,
            $"{Api}/attendances/{attendanceId:D}/commercial-follow-up",
            requestBody,
            idempotencyKey: null,
            cancellationToken);

    public Task<LeadApiResponse<IReadOnlyList<AttendanceDocument>>> GetDocumentsAsync(
        Guid attendanceId,
        CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<AttendanceDocument>>($"{Api}/attendances/{attendanceId:D}/documents", cancellationToken);

    public async Task<LeadApiResponse<AttendanceDocument>> UploadInitialPdfAsync(
        Guid attendanceId,
        IBrowserFile file,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var csrfToken = await GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
        using var fileContent = new StreamContent(file.OpenReadStream(int.MaxValue, cancellationToken));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var multipart = new MultipartFormDataContent();
        multipart.Add(fileContent, "file", file.Name);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/attendances/{attendanceId:D}/documents")
        {
            Content = multipart
        };
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrfToken);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        PrepareBrowserRequest(request);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        return await ReadResponseAsync<AttendanceDocument>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LeadApiResponse<T>> SendJsonAsync<TRequest, T>(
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
        return await ReadResponseAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LeadApiResponse<T>> SendAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        PrepareBrowserRequest(request);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await ReadResponseAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetCsrfTokenAsync(CancellationToken cancellationToken)
    {
        var result = await SendAsync<CsrfTokenResponse>($"{Api}/auth/csrf", cancellationToken).ConfigureAwait(false);
        if (result.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(result.Value?.Token))
        {
            throw new HttpRequestException("Não foi possível obter o token de segurança da sessão.");
        }

        return result.Value.Token;
    }

    private static async Task<LeadApiResponse<T>> ReadResponseAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var value = response.Content.Headers.ContentLength == 0
                ? default
                : await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken).ConfigureAwait(false);
            return new LeadApiResponse<T>(response.StatusCode, value, Array.Empty<string>());
        }

        var errors = new List<string>();
        string? errorCode = null;
        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (document.RootElement.TryGetProperty("errors", out var fieldErrors)
                && fieldErrors.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in fieldErrors.EnumerateObject())
                {
                    if (field.Value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var error in field.Value.EnumerateArray())
                    {
                        if (error.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(error.GetString()))
                        {
                            errors.Add($"{field.Name}: {error.GetString()}");
                        }
                    }
                }
            }
            if (document.RootElement.TryGetProperty("code", out var codeElement)
                && codeElement.ValueKind == JsonValueKind.String)
            {
                errorCode = codeElement.GetString();
            }
        }
        catch (JsonException)
        {
            // Status-specific guidance remains useful when the API returns no JSON body.
        }

        return new LeadApiResponse<T>(response.StatusCode, default, errors.AsReadOnly(), errorCode);
    }

    private static void PrepareBrowserRequest(HttpRequestMessage request)
    {
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        request.SetBrowserRequestCredentials(BrowserRequestCredentials.SameOrigin);
        request.SetBrowserRequestMode(BrowserRequestMode.SameOrigin);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
    }
}

internal sealed record LeadApiResponse<T>(HttpStatusCode StatusCode, T? Value, IReadOnlyList<string> ValidationErrors, string? ErrorCode = null)
{
    public bool IsSuccess => (int)StatusCode is >= 200 and < 300;

    public string UserMessage
    {
        get
        {
            if (ErrorCode == "meeting_option_passed")
                return "Esse horário já passou. Solicite novas opções ao parceiro.";

            if (StatusCode == HttpStatusCode.BadRequest && ValidationErrors.Count > 0)
            {
                if (ValidationErrors.Any(error => error.Contains("HTTPS", StringComparison.OrdinalIgnoreCase)))
                    return "O link da reunião deve começar com https://. Deixe o campo vazio se ainda não tiver o link.";

                if (ValidationErrors.Any(error => error.Contains("selectedOptionId", StringComparison.OrdinalIgnoreCase)))
                    return "Essa opção não está mais disponível. Atualize o pedido e escolha outro horário.";

                return "Revise os dados do agendamento: " + string.Join(" ", ValidationErrors);
            }

            return ErrorCode switch
            {
                "meeting_participant_required" => "Escolha o comercial que participará desta reunião.",
                "meeting_participant_ineligible" => "O participante não é mais um comercial ativo. Escolha outro participante.",
                "external_confirmation_required" => "Confirme que o horário foi combinado externamente antes de registrar a reunião.",
                "meeting_option_unavailable" => "Esse horário está ocupado na agenda do participante. Escolha outra opção ou peça novos horários.",
                "outlook_calendar_unavailable" => "Não foi possível conferir a agenda do participante. A reunião não foi registrada; tente novamente.",
                _ => StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Sua sessão interna expirou. Entre novamente para continuar.",
                    HttpStatusCode.Forbidden => "Sua conta não tem permissão para esta operação.",
                    HttpStatusCode.NotFound => "O registro não está disponível nesta área.",
                    HttpStatusCode.Conflict => "O registro mudou no servidor. Recarregue os dados antes de tentar novamente.",
                    HttpStatusCode.ServiceUnavailable => "O serviço está temporariamente indisponível. Tente novamente mais tarde.",
                    HttpStatusCode.BadRequest => "O servidor recusou os dados. Revise os campos indicados.",
                    _ => "A solicitação não foi concluída. Verifique a conexão e tente novamente."
                }
            };
        }
    }
}

internal sealed record CsrfTokenResponse(string Token);
internal sealed record RegisterLeadRequest(Guid? PartnerId, string? Name, string? Contact, string? Email, string? Reason, string? Source = null, string? PartyKind = null, string? TaxIdentifier = null, string? LegalName = null, string? Temperature = null);
internal sealed record RegisterLeadResponse(Guid AttendanceId, string Status, string Stage, Guid? AssignedTo, long Version);
internal sealed record CommercialFollowUpRequest(string Temperature, string NextAction, DateTimeOffset? NextActionAt, long ExpectedVersion);
internal sealed record CommercialFollowUpResponse(Guid AttendanceId, string Temperature, string NextAction, DateTimeOffset? NextActionAt, long Version);
internal sealed record MeetingRequestSummary(Guid AttendanceId, string LeadName, string LeadEmail, string PartnerName,
    string? RequesterContactName, string? RequesterContactEmail, string MeetingRequestStatus, DateTimeOffset MeetingRequestedAt,
    Guid? AssignedTo, Guid? MeetingParticipantUserId, string? MeetingParticipantName,
    bool MeetingParticipantCalendarConnected, long Version, IReadOnlyList<MeetingRequestOptionSummary> Suggestions);
internal sealed record MeetingRequestOptionSummary(Guid Id, int Position, DateTimeOffset ProposedAt, string TimeZoneId, bool IsSelected);
internal sealed record MeetingRequestParticipantSummary(Guid ParticipantUserId, string Name, bool CalendarConnected);
internal sealed record MeetingRequestAvailabilityOptionSummary(Guid Id, int Position, DateTimeOffset ProposedAt, string TimeZoneId, string Status);
internal sealed record MeetingRequestAvailabilitySummary(Guid AttendanceId, Guid ParticipantUserId, bool CalendarConnected, IReadOnlyList<MeetingRequestAvailabilityOptionSummary> Options);
internal sealed record MeetingRequestForwardRequest(Guid ParticipantUserId, long ExpectedVersion);
internal sealed record MeetingRequestVersionRequest(long ExpectedVersion);
internal sealed record MeetingRequestScheduleRequest(Guid SelectedOptionId, string? MeetingUrl, long ExpectedVersion, bool ConfirmedExternally);
internal sealed record LeadEditResponse(Guid AttendanceId, long Version);
internal sealed record PagedLeadResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
internal sealed record LeadPartnerOption(Guid Id, string Kind, string Name, string State);
internal sealed record AttendanceQueueResponse(IReadOnlyList<AttendanceQueueItem> Items, int Page, int PageSize, int TotalCount);
internal sealed record AttendanceQueueItem(Guid Id, string Stage, string Status, int PendingCount, Guid? AssignedTo,
    Guid? MeetingParticipantUserId, string? MeetingParticipantName, bool? MeetingParticipantCalendarConnected,
    string Temperature, string LeadName, string PartnerName, string MeetingRequestStatus,
    DateTimeOffset? MeetingRequestedAt, DateTimeOffset? MeetingScheduledAt, string? MeetingUrl,
    DateTimeOffset CreatedAt, long Version);
internal sealed record AttendanceDetailResponse(
    Guid Id,
    string Stage,
    string Status,
    int PendingCount,
    Guid? AssignedTo,
    string Temperature,
    string NextAction,
    DateTimeOffset? NextActionAt,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    AttendanceLeadDetails Lead,
    IReadOnlyList<AttendanceHistoryItem> History,
    string MeetingRequestStatus,
    DateTimeOffset? MeetingRequestedAt,
    DateTimeOffset? MeetingScheduledAt,
    string? MeetingTimeZoneId,
    string? MeetingUrl,
    bool IsDeleted);
internal sealed record AttendanceLeadDetails(
    Guid Id,
    Guid PartnerId,
    Guid CreatedByUserId,
    string Name,
    string Contact,
    string Email,
    string Reason,
    string Origin,
    string Source,
    string PartyKind,
    string? TaxIdentifier,
    string? LegalName,
    DateTimeOffset CreatedAt);
internal sealed record AttendanceHistoryItem(
    Guid Id,
    Guid ActorUserId,
    string Action,
    string ResourceType,
    Guid ResourceId,
    long ResourceVersion,
    DateTimeOffset OccurredAt,
    string? PreviousState,
    string? NewState,
    string? AssignmentMode,
    Guid? PreviousUserId,
    Guid? AssignedUserId);
internal sealed record AttendanceDocument(
    Guid DocumentId,
    Guid AttendanceId,
    Guid? ItemId,
    DateTimeOffset UploadedAt,
    string ContentType,
    long SizeBytes,
    string State);
