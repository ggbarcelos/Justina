using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using System.Net.Http.Json;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class LeadQueue : ComponentBase, IAsyncDisposable
{
    private static readonly (string Status, string Title, string Hint)[] PipelineLanes =
    [
        ("none", "Novos leads", "Cadastros aguardando a solicitação do parceiro."),
        ("needs_options", "Aguardando novas opções", "Pedidos antigos sem alternativas de horário."),
        ("requested", "Reunião solicitada", "Pedidos novos na caixa de alertas."),
        ("forwarded", "Encaminhados", "Pedidos encaminhados para agendamento."),
        ("scheduled", "Agendados", "Reuniões registradas para acompanhamento.")
    ];

    [Inject] private HttpClient Http { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private const int PageSize = 25;
    private InternalLeadApiClient _api = default!;
    private AttendanceQueueResponse? _queue;
    private string _stageFilter = string.Empty;
    private string _statusFilter = string.Empty;
    private string _temperatureFilter = string.Empty;
    private string? _loadError;
    private bool _isLoading = true;
    private bool _moving;
    private Guid? _draggingAttendanceId;
    private Guid? _scheduleAttendanceId;
    private string? _actionMessage;
    private bool _actionIsError;
    private readonly Dictionary<Guid, MeetingScheduleInput> _scheduleInputs = [];
    private IReadOnlyList<MeetingRequestParticipantSummary> _meetingParticipants = [];
    private IReadOnlyDictionary<Guid, MeetingRequestSummary> _meetingRequestsByAttendanceId = new Dictionary<Guid, MeetingRequestSummary>();
    private readonly Dictionary<Guid, MeetingRequestAvailabilitySummary> _availabilityByAttendance = [];
    private readonly Dictionary<Guid, long> _availabilityRequestVersions = [];
    private long _availabilityRequestVersion;
    private HubConnection? _hubConnection;
    private readonly CancellationTokenSource _hubLifetime = new();
    private Task? _hubConnectTask;

    private int PageCount => _queue is null ? 1 : Math.Max(1, (int)Math.Ceiling(_queue.TotalCount / (double)PageSize));

    private bool CanMove(AttendanceQueueItem item) => item.MeetingRequestStatus is "requested" or "forwarded";

    private bool CanDropOn(string status) => _draggingAttendanceId is Guid attendanceId
        && _queue?.Items.FirstOrDefault(item => item.Id == attendanceId) is { } item
        && NextStatus(item.MeetingRequestStatus) == status;

    private static string? NextStatus(string status) => status switch
    {
        "requested" => "forwarded",
        "forwarded" => "scheduled",
        _ => null
    };

    protected override async Task OnInitializedAsync()
    {
        _api = new InternalLeadApiClient(Http);
        await LoadQueueAsync(page: 1);
        _hubConnectTask = ConnectRealtimeAsync(_hubLifetime.Token);
    }

    private Task ReloadAsync() => LoadQueueAsync(_queue?.Page ?? 1);

    private Task ApplyFiltersAsync() => LoadQueueAsync(page: 1);

    private async Task ClearFiltersAsync()
    {
        _stageFilter = string.Empty;
        _statusFilter = string.Empty;
        _temperatureFilter = string.Empty;
        await LoadQueueAsync(page: 1);
    }

    private Task PreviousPageAsync() => LoadQueueAsync(Math.Max(1, (_queue?.Page ?? 1) - 1));

    private Task NextPageAsync() => LoadQueueAsync(Math.Min(PageCount, (_queue?.Page ?? 1) + 1));

    private void StartDrag(Guid attendanceId) => _draggingAttendanceId = attendanceId;
    private void EndDrag() => _draggingAttendanceId = null;

    private async Task DropOnLaneAsync(string status)
    {
        var item = _queue?.Items.FirstOrDefault(candidate => candidate.Id == _draggingAttendanceId);
        _draggingAttendanceId = null;
        if (item is null || NextStatus(item.MeetingRequestStatus) != status)
        {
            return;
        }

        if (status == "forwarded")
        {
            await ForwardAsync(item);
        }
        else if (status == "scheduled")
        {
            OpenScheduleForm(item.Id);
        }
    }

    private async Task ForwardAsync(AttendanceQueueItem item)
    {
        if (_moving) return;
        var input = GetScheduleInput(item.Id);
        if (input.ParticipantUserId is not Guid participantUserId)
        {
            _actionMessage = "Escolha o comercial interno que participará desta reunião.";
            _actionIsError = true;
            return;
        }
        _moving = true;
        _actionMessage = null;
        _actionIsError = false;
        try
        {
            var result = await _api.ForwardMeetingRequestAsync(item.Id, participantUserId, item.Version, CancellationToken.None);
            if (!result.IsSuccess)
            {
                _actionMessage = result.UserMessage;
                _actionIsError = true;
                return;
            }

            _actionMessage = $"Pedido de {item.LeadName} encaminhado ao participante escolhido. O responsável do lead continua o mesmo.";
            await LoadQueueAsync(_queue?.Page ?? 1);
            if (_meetingRequestsByAttendanceId.TryGetValue(item.Id, out var refreshed))
                await RefreshAvailabilityAsync(refreshed, participantUserId);
        }
        catch (HttpRequestException)
        {
            _actionMessage = "Não foi possível encaminhar o pedido. Tente novamente.";
            _actionIsError = true;
        }
        finally { _moving = false; }
    }

    private async Task RequestMoreOptionsAsync(AttendanceQueueItem item)
    {
        if (_moving) return;
        _moving = true;
        _actionMessage = null;
        _actionIsError = false;
        try
        {
            var result = await _api.RequestMoreMeetingOptionsAsync(item.Id, item.Version, CancellationToken.None);
            if (!result.IsSuccess)
            {
                _actionMessage = result.UserMessage;
                _actionIsError = true;
                return;
            }

            _scheduleAttendanceId = null;
            _availabilityByAttendance.Remove(item.Id);
            _actionMessage = $"Solicitamos novas opções para a reunião de {item.LeadName}. O parceiro verá o pedido no CRM.";
            await LoadQueueAsync(_queue?.Page ?? 1);
        }
        catch (HttpRequestException)
        {
            _actionMessage = "Não foi possível solicitar novos horários. Tente novamente.";
            _actionIsError = true;
        }
        finally { _moving = false; }
    }

    private void OpenScheduleForm(Guid attendanceId)
    {
        _scheduleAttendanceId = attendanceId;
        _ = GetScheduleInput(attendanceId);
    }

    private void CloseScheduleForm() => _scheduleAttendanceId = null;

    private async Task ScheduleAsync(AttendanceQueueItem item)
    {
        var input = GetScheduleInput(item.Id);
        if (input.SelectedOptionId is not Guid selectedOptionId)
        {
            _actionMessage = "Escolha uma das opções de horário enviadas pelo parceiro.";
            _actionIsError = true;
            return;
        }

        if (!IsMeetingUrlValid(input.MeetingUrl))
        {
            _actionMessage = "O link da reunião deve começar com https://. Deixe o campo vazio se ainda não tiver o link.";
            _actionIsError = true;
            return;
        }

        if (!_meetingRequestsByAttendanceId.TryGetValue(item.Id, out var meetingRequest)
            || meetingRequest.Suggestions.FirstOrDefault(option => option.Id == selectedOptionId) is not { } selectedOption)
        {
            _actionMessage = "Essa opção não está mais disponível. Atualize o pedido antes de confirmar.";
            _actionIsError = true;
            return;
        }

        if (selectedOption.ProposedAt <= DateTimeOffset.UtcNow)
        {
            _actionMessage = "Esse horário já passou. Solicite novas opções ao parceiro.";
            _actionIsError = true;
            return;
        }

        _moving = true;
        _actionMessage = null;
        _actionIsError = false;
        try
        {
            var result = await _api.ScheduleMeetingRequestAsync(item.Id,
                new MeetingRequestScheduleRequest(selectedOptionId,
                    string.IsNullOrWhiteSpace(input.MeetingUrl) ? null : input.MeetingUrl.Trim(), item.Version,
                    input.ConfirmedExternally),
                CancellationToken.None);
            if (!result.IsSuccess)
            {
                _actionMessage = result.UserMessage;
                _actionIsError = true;
                return;
            }

            _actionMessage = $"Uma opção enviada pelo parceiro foi confirmada para {item.LeadName}.";
            _scheduleAttendanceId = null;
            await LoadQueueAsync(_queue?.Page ?? 1);
        }
        catch (HttpRequestException)
        {
            _actionMessage = "Não foi possível salvar o agendamento. Tente novamente.";
            _actionIsError = true;
        }
        finally { _moving = false; }
    }

    private MeetingScheduleInput GetScheduleInput(Guid attendanceId)
    {
        if (!_scheduleInputs.TryGetValue(attendanceId, out var input))
        {
            input = new MeetingScheduleInput();
            _scheduleInputs.Add(attendanceId, input);
        }
        return input;
    }

    private async Task ParticipantChangedAsync(AttendanceQueueItem item, ChangeEventArgs args)
    {
        var input = GetScheduleInput(item.Id);
        input.ParticipantUserId = Guid.TryParse(args.Value?.ToString(), out var participantUserId)
            ? participantUserId
            : null;
        input.ConfirmedExternally = false;
        _availabilityByAttendance.Remove(item.Id);
        _actionMessage = null;
        if (input.ParticipantUserId is Guid selectedParticipant
            && _meetingRequestsByAttendanceId.TryGetValue(item.Id, out var request))
        {
            await RefreshAvailabilityAsync(request, selectedParticipant);
        }
    }

    private async Task CheckAvailabilityAsync(AttendanceQueueItem item)
    {
        var input = GetScheduleInput(item.Id);
        if (input.ParticipantUserId is not Guid participantUserId
            || !_meetingRequestsByAttendanceId.TryGetValue(item.Id, out var request))
        {
            _actionMessage = "Escolha o participante da reunião antes de conferir os horários.";
            _actionIsError = true;
            return;
        }

        await RefreshAvailabilityAsync(request, participantUserId);
    }

    private async Task RefreshAvailabilityAsync(MeetingRequestSummary request, Guid participantUserId)
    {
        var requestVersion = ++_availabilityRequestVersion;
        _availabilityRequestVersions[request.AttendanceId] = requestVersion;
        _availabilityByAttendance.Remove(request.AttendanceId);
        _actionMessage = null;
        try
        {
            var result = await _api.GetMeetingRequestAvailabilityAsync(request.AttendanceId, participantUserId, CancellationToken.None);
            if (!IsCurrentAvailabilityRequest(request.AttendanceId, requestVersion)
                || GetScheduleInput(request.AttendanceId).ParticipantUserId != participantUserId) return;
            if (!result.IsSuccess || result.Value is null)
            {
                _actionMessage = result.UserMessage;
                _actionIsError = true;
                return;
            }

            _availabilityByAttendance[request.AttendanceId] = result.Value;
            GetScheduleInput(request.AttendanceId).ConfirmedExternally = false;
            _actionIsError = false;
            _actionMessage = "Opções comparadas com a agenda do participante. O Justina não recebeu detalhes dos eventos.";
        }
        catch (HttpRequestException)
        {
            if (!IsCurrentAvailabilityRequest(request.AttendanceId, requestVersion)
                || GetScheduleInput(request.AttendanceId).ParticipantUserId != participantUserId) return;
            _availabilityByAttendance.Remove(request.AttendanceId);
            _actionMessage = "Não foi possível consultar a agenda. Nenhum horário foi considerado livre.";
            _actionIsError = true;
        }
    }

    private bool IsCurrentAvailabilityRequest(Guid attendanceId, long requestVersion) =>
        _availabilityRequestVersions.TryGetValue(attendanceId, out var currentVersion)
        && currentVersion == requestVersion;

    private async Task SaveParticipantAsync(AttendanceQueueItem item)
    {
        await ForwardAsync(item);
    }

    private string AvailabilityLabel(Guid attendanceId, Guid optionId)
    {
        if (IsOptionPast(attendanceId, optionId)) return "Horário expirado";
        if (!TryGetCurrentAvailability(attendanceId, out var availability)) return "Agenda ainda não conferida";
        var option = availability.Options.FirstOrDefault(item => item.Id == optionId);
        if (option is null) return "Agenda ainda não conferida";
        return option?.Status switch
        {
            "available" => "Livre",
            "busy" => "Ocupado",
            _ => "Confirmação manual"
        };
    }

    private bool IsOptionBusy(Guid attendanceId, Guid optionId) =>
        TryGetCurrentAvailability(attendanceId, out var availability)
        && availability.Options.FirstOrDefault(item => item.Id == optionId)?.Status == "busy";

    private bool IsOptionPast(Guid attendanceId, Guid optionId) =>
        _meetingRequestsByAttendanceId.TryGetValue(attendanceId, out var request)
        && request.Suggestions.FirstOrDefault(item => item.Id == optionId)?.ProposedAt <= DateTimeOffset.UtcNow;

    private bool IsOptionUnavailable(Guid attendanceId, Guid optionId) =>
        IsOptionBusy(attendanceId, optionId) || IsOptionPast(attendanceId, optionId);

    private bool HasCurrentAvailability(Guid attendanceId) =>
        TryGetCurrentAvailability(attendanceId, out _);

    private bool TryGetCurrentAvailability(Guid attendanceId, out MeetingRequestAvailabilitySummary availability)
    {
        if (_availabilityByAttendance.TryGetValue(attendanceId, out var cached)
            && cached.AttendanceId == attendanceId
            && GetScheduleInput(attendanceId).ParticipantUserId is Guid participantUserId
            && cached.ParticipantUserId == participantUserId)
        {
            availability = cached;
            return true;
        }

        availability = null!;
        return false;
    }

    private bool CanSchedule(AttendanceQueueItem item, MeetingScheduleInput input)
    {
        if (_moving || input.SelectedOptionId is not Guid optionId
            || !IsMeetingUrlValid(input.MeetingUrl)
            || !TryGetCurrentAvailability(item.Id, out var availability)) return false;
        if (!_meetingRequestsByAttendanceId.TryGetValue(item.Id, out var request)
            || request.MeetingParticipantUserId is not Guid assignedParticipantId
            || assignedParticipantId != input.ParticipantUserId
            || availability.AttendanceId != item.Id
            || availability.ParticipantUserId != assignedParticipantId
            || request.Suggestions.FirstOrDefault(option => option.Id == optionId) is not { } selectedOption
            || selectedOption.ProposedAt <= DateTimeOffset.UtcNow) return false;
        var status = availability.Options.FirstOrDefault(option => option.Id == optionId)?.Status;
        return availability.CalendarConnected
            ? status == "available"
            : status == "unverified" && input.ConfirmedExternally;
    }

    private static bool IsMeetingUrlValid(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        return value.Length <= 2048
            && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps;
    }

    private static string MeetingUrlHint(string value) =>
        string.IsNullOrWhiteSpace(value) || IsMeetingUrlValid(value)
            ? ""
            : "Informe um link HTTPS (https://) com até 2048 caracteres, ou deixe vazio.";

    private bool ParticipantHasCalendar(Guid attendanceId, Guid? participantUserId)
    {
        if (participantUserId is Guid selectedParticipant
            && TryGetCurrentAvailability(attendanceId, out var availability)
            && availability.ParticipantUserId == selectedParticipant) return availability.CalendarConnected;
        return participantUserId is Guid id
            && _meetingParticipants.FirstOrDefault(item => item.ParticipantUserId == id)?.CalendarConnected == true;
    }

    private void SetExternalConfirmation(Guid attendanceId, ChangeEventArgs args) =>
        GetScheduleInput(attendanceId).ConfirmedExternally = args.Value is bool confirmed && confirmed;

    private static string FormatSuggestion(MeetingRequestOptionSummary suggestion)
    {
        var local = TimeZoneInfo.ConvertTime(suggestion.ProposedAt, TimeZoneInfo.FindSystemTimeZoneById(suggestion.TimeZoneId));
        return $"{local:dddd, dd/MM/yyyy 'às' HH:mm} ({suggestion.TimeZoneId})";
    }

    private static string FormatSuggestionCompact(MeetingRequestOptionSummary suggestion)
    {
        var local = TimeZoneInfo.ConvertTime(suggestion.ProposedAt, TimeZoneInfo.FindSystemTimeZoneById(suggestion.TimeZoneId));
        return local.ToString("dd/MM '·' HH:mm");
    }

    private static string SuggestionTimeZoneLabel(IReadOnlyList<MeetingRequestOptionSummary> suggestions)
    {
        var zones = suggestions.Select(item => item.TimeZoneId).Distinct(StringComparer.Ordinal).ToArray();
        return zones.Length == 1 ? $"Fuso horário: {zones[0]}" : "O fuso horário completo aparece ao focar cada opção.";
    }

    private void SetSelectedOption(Guid attendanceId, Guid optionId) => GetScheduleInput(attendanceId).SelectedOptionId = optionId;

    private void SetMeetingUrl(Guid attendanceId, ChangeEventArgs args) =>
        GetScheduleInput(attendanceId).MeetingUrl = args.Value?.ToString() ?? string.Empty;

    private sealed class MeetingScheduleInput
    {
        public Guid? ParticipantUserId { get; set; }
        public Guid? SelectedOptionId { get; set; }
        public string MeetingUrl { get; set; } = string.Empty;
        public bool ConfirmedExternally { get; set; }
    }

    private async Task LoadQueueAsync(int page)
    {
        _availabilityRequestVersion++;
        _availabilityRequestVersions.Clear();
        _availabilityByAttendance.Clear();
        _isLoading = true;
        _loadError = null;
        try
        {
            var response = await _api.GetQueueAsync(_stageFilter, _statusFilter, _temperatureFilter, page, PageSize, CancellationToken.None);
            if (!response.IsSuccess || response.Value is null)
            {
                _queue = null;
                _loadError = response.UserMessage;
                return;
            }

            _queue = response.Value;
            var meetingRequests = await _api.GetMeetingRequestsAsync(CancellationToken.None);
            if (!meetingRequests.IsSuccess || meetingRequests.Value is null)
            {
                _queue = null;
                _loadError = meetingRequests.UserMessage;
                return;
            }
            _meetingRequestsByAttendanceId = meetingRequests.Value.ToDictionary(item => item.AttendanceId);
            var participants = await _api.GetMeetingRequestParticipantsAsync(CancellationToken.None);
            if (!participants.IsSuccess || participants.Value is null)
            {
                _queue = null;
                _loadError = participants.UserMessage;
                return;
            }
            _meetingParticipants = participants.Value;
            foreach (var item in meetingRequests.Value)
                GetScheduleInput(item.AttendanceId).ParticipantUserId = item.MeetingParticipantUserId;
        }
        catch (HttpRequestException)
        {
            _queue = null;
            _loadError = "Não foi possível consultar a fila. Verifique a conexão e tente novamente.";
        }
        catch (TaskCanceledException)
        {
            _queue = null;
            _loadError = "A consulta da fila demorou mais que o esperado. Tente novamente.";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task ConnectRealtimeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HubConnection? connection = null;
            try
            {
                connection = await CreateRealtimeConnectionAsync(cancellationToken);
                _hubConnection = connection;
                await connection.StartAsync(cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                if (connection is not null) await connection.DisposeAsync();
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
        }
    }

    private async Task<HubConnection> CreateRealtimeConnectionAsync(CancellationToken cancellationToken)
    {
        using var csrfResponse = await Http.GetAsync("api/v1/auth/csrf", cancellationToken);
        csrfResponse.EnsureSuccessStatusCode();
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<RealtimeCsrfResponse>(cancellationToken);
        if (string.IsNullOrWhiteSpace(csrf?.Token)) throw new InvalidOperationException("The CRM realtime CSRF token is unavailable.");
        var connection = new HubConnectionBuilder()
            .WithUrl(Navigation.ToAbsoluteUri("/api/v1/hubs/lead-crm"), options =>
            {
                options.Headers.Add("X-CSRF-Token", csrf.Token);
                options.Headers.Add("X-Justina-Client-Version", typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            })
            .WithAutomaticReconnect()
            .Build();
        connection.On("crmChanged", () => InvokeAsync(async () =>
        {
            await LoadQueueAsync(_queue?.Page ?? 1);
            StateHasChanged();
        }));
        connection.Reconnected += _ => InvokeAsync(async () =>
        {
            await LoadQueueAsync(_queue?.Page ?? 1);
            StateHasChanged();
        });
        connection.Closed += _ => ReconnectRealtimeAsync(connection, cancellationToken);
        return connection;
    }

    private async Task ReconnectRealtimeAsync(HubConnection connection, CancellationToken cancellationToken)
    {
        if (_hubConnection == connection) _hubConnection = null;
        await connection.DisposeAsync();
        while (!cancellationToken.IsCancellationRequested)
        {
            HubConnection? replacement = null;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                replacement = await CreateRealtimeConnectionAsync(cancellationToken);
                _hubConnection = replacement;
                await replacement.StartAsync(cancellationToken);
                await LoadQueueAsync(_queue?.Page ?? 1);
                StateHasChanged();
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (replacement is not null) await replacement.DisposeAsync();
                return;
            }
            catch (Exception)
            {
                if (replacement is not null) await replacement.DisposeAsync();
                if (_hubConnection == replacement) _hubConnection = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _hubLifetime.CancelAsync();
        if (_hubConnectTask is not null)
        {
            try { await _hubConnectTask; }
            catch (OperationCanceledException) { }
        }
        if (_hubConnection is not null)
        {
            await _hubConnection.DisposeAsync();
        }
        _hubLifetime.Dispose();
    }

    private sealed record RealtimeCsrfResponse(string Token);
}
