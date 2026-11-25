using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using System.Net.Http.Json;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class LeadQueue : ComponentBase, IAsyncDisposable
{
    private static readonly (string Status, string Title)[] PipelineLanes =
    [
        ("none", "Novos leads"),
        ("needs_options", "Aguardando horários"),
        ("requested", "Reunião solicitada"),
        ("forwarded", "Encaminhados"),
        ("scheduled", "Agendados")
    ];

    [Inject] private HttpClient Http { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private const int PageSize = 25;
    private InternalLeadApiClient _api = default!;
    private AttendanceQueueResponse? _queue;
    private bool _showFilters;
    private string _stageFilter = string.Empty;
    private string _statusFilter = string.Empty;
    private string _temperatureFilter = string.Empty;
    private string? _loadError;
    private bool _isLoading = true;
    private bool _moving;
    private Guid? _draggingAttendanceId;
    private Guid? _scheduleAttendanceId;
    private Guid? _expandedAttendanceId;
    private string? _actionMessage;
    private bool _actionIsError;
    private readonly Dictionary<Guid, MeetingScheduleInput> _scheduleInputs = [];
    private IReadOnlyList<MeetingRequestParticipantSummary> _meetingParticipants = [];
    private IReadOnlyDictionary<Guid, MeetingRequestSummary> _meetingRequestsByAttendanceId = new Dictionary<Guid, MeetingRequestSummary>();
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

    private void ToggleDetails(Guid attendanceId) =>
        _expandedAttendanceId = _expandedAttendanceId == attendanceId ? null : attendanceId;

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
            if (_meetingRequestsByAttendanceId.TryGetValue(item.Id, out var request)
                && request.CanManageParticipant && GetScheduleInput(item.Id).ParticipantUserId is null)
            {
                _expandedAttendanceId = item.Id;
                return;
            }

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

            if (_expandedAttendanceId == item.Id)
                _expandedAttendanceId = null;

            if (item.MeetingRequestStatus == "requested"
                && _meetingRequestsByAttendanceId.GetValueOrDefault(item.Id) is { MeetingRequestStatus: "forwarded", CanSchedule: true })
            {
                OpenScheduleForm(item.Id);
            }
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
        if (!_meetingRequestsByAttendanceId.TryGetValue(item.Id, out var request) || !request.CanSchedule)
        {
            _actionMessage = "Somente o comercial encaminhado pode confirmar este horário.";
            _actionIsError = true;
            return;
        }
        var input = GetScheduleInput(item.Id);
        if (input.SelectedOptionId is not Guid selectedOptionId)
        {
            _actionMessage = "Escolha uma das opções de horário enviadas pelo parceiro.";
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

        if (!IsValidMeetingUrl(input.MeetingUrl))
        {
            _actionMessage = "Cole um link HTTPS válido da reunião no Teams.";
            _actionIsError = true;
            return;
        }

        _moving = true;
        _actionMessage = null;
        _actionIsError = false;
        try
        {
            var result = await _api.ScheduleMeetingRequestAsync(item.Id,
                new MeetingRequestScheduleRequest(selectedOptionId, input.MeetingUrl!.Trim(), item.Version),
                CancellationToken.None);
            if (!result.IsSuccess)
            {
                _actionMessage = result.UserMessage;
                _actionIsError = true;
                return;
            }

            _actionMessage = $"Reunião agendada para {item.LeadName}. Os convites entraram na fila de envio para os participantes.";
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

    private Task ParticipantChangedAsync(AttendanceQueueItem item, ChangeEventArgs args)
    {
        var input = GetScheduleInput(item.Id);
        input.ParticipantUserId = Guid.TryParse(args.Value?.ToString(), out var participantUserId)
            ? participantUserId
            : null;
        _actionMessage = null;
        return Task.CompletedTask;
    }

    private Task MeetingUrlChangedAsync(AttendanceQueueItem item, ChangeEventArgs args)
    {
        GetScheduleInput(item.Id).MeetingUrl = args.Value?.ToString();
        _actionMessage = null;
        _actionIsError = false;
        return Task.CompletedTask;
    }

    private async Task SaveParticipantAsync(AttendanceQueueItem item)
    {
        await ForwardAsync(item);
    }

    private bool IsOptionPast(Guid attendanceId, Guid optionId) =>
        _meetingRequestsByAttendanceId.TryGetValue(attendanceId, out var request)
        && request.Suggestions.FirstOrDefault(item => item.Id == optionId)?.ProposedAt <= DateTimeOffset.UtcNow;

    private bool IsOptionUnavailable(Guid attendanceId, Guid optionId) =>
        IsOptionPast(attendanceId, optionId);

    private bool CanSchedule(AttendanceQueueItem item, MeetingScheduleInput input)
    {
        if (_moving || input.SelectedOptionId is not Guid optionId || !IsValidMeetingUrl(input.MeetingUrl)) return false;
        if (!_meetingRequestsByAttendanceId.TryGetValue(item.Id, out var request)
            || !request.CanSchedule
            || request.MeetingParticipantUserId is not Guid assignedParticipantId
            || assignedParticipantId != input.ParticipantUserId
            || request.Suggestions.FirstOrDefault(option => option.Id == optionId) is not { } selectedOption
            || selectedOption.ProposedAt <= DateTimeOffset.UtcNow) return false;
        return true;
    }

    private static bool IsValidMeetingUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 2048
        && !value.Any(char.IsControl)
        && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var meetingUri)
        && meetingUri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrWhiteSpace(meetingUri.Host)
        && string.IsNullOrEmpty(meetingUri.UserInfo);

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

    private Task SelectOptionAsync(AttendanceQueueItem item, Guid optionId)
    {
        var input = GetScheduleInput(item.Id);
        input.SelectedOptionId = optionId;
        return Task.CompletedTask;
    }

    private sealed class MeetingScheduleInput
    {
        public Guid? ParticipantUserId { get; set; }
        public Guid? SelectedOptionId { get; set; }
        public string? MeetingUrl { get; set; }
    }

    private async Task LoadQueueAsync(int page)
    {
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
