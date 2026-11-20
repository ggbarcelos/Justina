using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using System.Net.Http.Json;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class MeetingRequestAlerts : ComponentBase, IAsyncDisposable
{
    [Inject] private HttpClient Http { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private InternalLeadApiClient _api = default!;
    private IReadOnlyList<MeetingRequestSummary> _requests = [];
    private IReadOnlyList<MeetingRequestParticipantSummary> _participants = [];
    private readonly Dictionary<Guid, MeetingScheduleInput> _scheduleInputs = [];
    private readonly Dictionary<Guid, MeetingRequestAvailabilitySummary> _availabilityByAttendance = [];
    private readonly Dictionary<Guid, long> _availabilityRequestVersions = [];
    private long _availabilityRequestVersion;
    private bool _isLoading = true;
    private bool _busy;
    private Guid? _busyAttendanceId;
    private string? _error;
    private string? _message;
    private HubConnection? _hubConnection;
    private readonly CancellationTokenSource _hubLifetime = new();
    private Task? _hubConnectTask;

    protected override async Task OnInitializedAsync()
    {
        _api = new InternalLeadApiClient(Http);
        await LoadAsync();
        _hubConnectTask = ConnectRealtimeAsync(_hubLifetime.Token);
    }

    private async Task LoadAsync()
    {
        _availabilityRequestVersion++;
        _availabilityRequestVersions.Clear();
        _availabilityByAttendance.Clear();
        _isLoading = true;
        _error = null;
        try
        {
            var result = await _api.GetMeetingRequestsAsync(CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                _requests = [];
                _error = result.UserMessage;
                return;
            }

            _requests = result.Value;
            var participants = await _api.GetMeetingRequestParticipantsAsync(CancellationToken.None);
            if (!participants.IsSuccess || participants.Value is null)
            {
                _participants = [];
                _error = participants.UserMessage;
                return;
            }

            _participants = participants.Value;
            foreach (var item in _requests.Where(item => item.MeetingRequestStatus is "requested" or "forwarded"))
                GetScheduleInput(item.AttendanceId).ParticipantUserId = item.MeetingParticipantUserId;
        }
        catch (HttpRequestException) { _error = "Não foi possível carregar a caixa de solicitações. Verifique a conexão e tente novamente."; }
        catch (TaskCanceledException) { _error = "A consulta demorou mais que o esperado. Tente novamente."; }
        finally { _isLoading = false; }
    }

    private async Task ForwardAsync(MeetingRequestSummary item)
    {
        var input = GetScheduleInput(item.AttendanceId);
        if (input.ParticipantUserId is not Guid participantUserId)
        {
            _error = "Escolha o comercial interno que participará desta reunião.";
            return;
        }

        _busy = true;
        _busyAttendanceId = item.AttendanceId;
        _error = null;
        _message = null;
        try
        {
            var result = await _api.ForwardMeetingRequestAsync(item.AttendanceId, participantUserId, item.Version, CancellationToken.None);
            if (!result.IsSuccess)
            {
                _error = result.UserMessage;
                return;
            }
            _message = $"Pedido de reunião para {item.LeadName} encaminhado ao participante escolhido. O responsável do lead continua o mesmo.";
            await LoadAsync();
            if (_requests.FirstOrDefault(request => request.AttendanceId == item.AttendanceId) is { } refreshed)
                await RefreshAvailabilityAsync(refreshed, participantUserId);
        }
        catch (HttpRequestException) { _error = "Não foi possível encaminhar o pedido. Tente novamente."; }
        finally { _busy = false; _busyAttendanceId = null; }
    }

    private async Task RequestMoreOptionsAsync(MeetingRequestSummary item)
    {
        if (_busy) return;
        _busy = true;
        _busyAttendanceId = item.AttendanceId;
        _error = null;
        _message = null;
        try
        {
            var result = await _api.RequestMoreMeetingOptionsAsync(item.AttendanceId, item.Version, CancellationToken.None);
            if (!result.IsSuccess)
            {
                _error = result.UserMessage;
                return;
            }
            _message = $"Solicitamos novas opções para a reunião de {item.LeadName}. O parceiro verá o pedido no CRM.";
            await LoadAsync();
        }
        catch (HttpRequestException) { _error = "Não foi possível solicitar novos horários. Tente novamente."; }
        finally { _busy = false; _busyAttendanceId = null; }
    }

    private async Task ScheduleAsync(MeetingRequestSummary item)
    {
        var input = GetScheduleInput(item.AttendanceId);
        if (input.SelectedOptionId is not Guid selectedOptionId)
        {
            _error = "Escolha uma das opções enviadas pelo parceiro.";
            return;
        }

        if (!IsMeetingUrlValid(input.MeetingUrl))
        {
            _error = "O link da reunião deve começar com https://. Deixe o campo vazio se ainda não tiver o link.";
            return;
        }

        if (item.Suggestions.FirstOrDefault(option => option.Id == selectedOptionId) is not { } selectedOption)
        {
            _error = "Essa opção não está mais disponível. Atualize o pedido antes de confirmar.";
            return;
        }

        if (selectedOption.ProposedAt <= DateTimeOffset.UtcNow)
        {
            _error = "Esse horário já passou. Solicite novas opções ao parceiro.";
            return;
        }

        _busy = true;
        _busyAttendanceId = item.AttendanceId;
        _error = null;
        _message = null;
        try
        {
            var result = await _api.ScheduleMeetingRequestAsync(item.AttendanceId,
                new MeetingRequestScheduleRequest(selectedOptionId,
                    string.IsNullOrWhiteSpace(input.MeetingUrl) ? null : input.MeetingUrl.Trim(), item.Version, input.ConfirmedExternally), CancellationToken.None);
            if (!result.IsSuccess)
            {
                _error = result.UserMessage;
                return;
            }
            _message = $"Uma opção enviada pelo parceiro foi confirmada para {item.LeadName}.";
            await LoadAsync();
        }
        catch (HttpRequestException) { _error = "Não foi possível salvar o agendamento. Tente novamente."; }
        finally { _busy = false; _busyAttendanceId = null; }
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

    private async Task ParticipantChangedAsync(MeetingRequestSummary item, ChangeEventArgs args)
    {
        var input = GetScheduleInput(item.AttendanceId);
        input.ParticipantUserId = Guid.TryParse(args.Value?.ToString(), out var participantUserId)
            ? participantUserId
            : null;
        input.ConfirmedExternally = false;
        _availabilityByAttendance.Remove(item.AttendanceId);
        _error = null;
        if (input.ParticipantUserId is Guid selectedParticipant)
            await RefreshAvailabilityAsync(item, selectedParticipant);
    }

    private async Task CheckAvailabilityAsync(MeetingRequestSummary item)
    {
        if (GetScheduleInput(item.AttendanceId).ParticipantUserId is not Guid participantUserId)
        {
            _error = "Escolha o comercial que participará desta reunião antes de conferir os horários.";
            return;
        }

        await RefreshAvailabilityAsync(item, participantUserId);
    }

    private async Task RefreshAvailabilityAsync(MeetingRequestSummary item, Guid participantUserId)
    {
        var requestVersion = ++_availabilityRequestVersion;
        _availabilityRequestVersions[item.AttendanceId] = requestVersion;
        _availabilityByAttendance.Remove(item.AttendanceId);
        _error = null;
        try
        {
            var result = await _api.GetMeetingRequestAvailabilityAsync(item.AttendanceId, participantUserId, CancellationToken.None);
            if (!IsCurrentAvailabilityRequest(item.AttendanceId, requestVersion)
                || GetScheduleInput(item.AttendanceId).ParticipantUserId != participantUserId) return;
            if (!result.IsSuccess || result.Value is null)
            {
                _error = result.UserMessage;
                return;
            }

            _availabilityByAttendance[item.AttendanceId] = result.Value;
            GetScheduleInput(item.AttendanceId).ConfirmedExternally = false;
        }
        catch (HttpRequestException)
        {
            if (!IsCurrentAvailabilityRequest(item.AttendanceId, requestVersion)
                || GetScheduleInput(item.AttendanceId).ParticipantUserId != participantUserId) return;
            _availabilityByAttendance.Remove(item.AttendanceId);
            _error = "Não foi possível consultar a agenda do participante. Nenhum horário foi considerado livre.";
        }
    }

    private bool IsCurrentAvailabilityRequest(Guid attendanceId, long requestVersion) =>
        _availabilityRequestVersions.TryGetValue(attendanceId, out var currentVersion)
        && currentVersion == requestVersion;

    private async Task SaveParticipantAsync(MeetingRequestSummary item)
    {
        if (GetScheduleInput(item.AttendanceId).ParticipantUserId is not Guid participantUserId)
        {
            _error = "Escolha o comercial interno que participará desta reunião.";
            return;
        }

        await ForwardAsync(item);
    }

    private string AvailabilityLabel(Guid attendanceId, Guid optionId)
    {
        if (_requests.FirstOrDefault(item => item.AttendanceId == attendanceId) is { } request
            && IsOptionPast(request, optionId)) return "Horário expirado";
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

    private bool IsOptionPast(MeetingRequestSummary request, Guid optionId) =>
        request.Suggestions.FirstOrDefault(item => item.Id == optionId)?.ProposedAt <= DateTimeOffset.UtcNow;

    private bool IsOptionUnavailable(MeetingRequestSummary request, Guid optionId) =>
        IsOptionBusy(request.AttendanceId, optionId) || IsOptionPast(request, optionId);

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

    private bool CanSchedule(MeetingRequestSummary item, MeetingScheduleInput input)
    {
        if (_busy || item.MeetingParticipantUserId is not Guid assignedParticipantId
            || assignedParticipantId != input.ParticipantUserId
            || input.SelectedOptionId is not Guid optionId
            || !IsMeetingUrlValid(input.MeetingUrl)
            || !TryGetCurrentAvailability(item.AttendanceId, out var availability)
            || availability.AttendanceId != item.AttendanceId
            || availability.ParticipantUserId != assignedParticipantId
            || item.Suggestions.FirstOrDefault(option => option.Id == optionId) is not { } selectedOption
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

    private bool ParticipantHasCalendar(Guid attendanceId, IReadOnlyList<MeetingRequestParticipantSummary> participants, Guid? participantUserId) =>
        participantUserId is Guid id && TryGetCurrentAvailability(attendanceId, out var availability)
            && availability.ParticipantUserId == id
            ? availability.CalendarConnected
            : ParticipantHasCalendar(participants, participantUserId);

    private static bool ParticipantHasCalendar(IReadOnlyList<MeetingRequestParticipantSummary> participants, Guid? participantUserId) =>
        participantUserId is Guid id && participants.FirstOrDefault(item => item.ParticipantUserId == id)?.CalendarConnected == true;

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

    private static string MeetingRequestStatusLabel(string status) => status switch
    {
        "requested" => "Novo pedido",
        "forwarded" => "Encaminhado",
        "needs_options" => "Aguardando novas opções",
        _ => "Pedido de reunião"
    };

    private void SetSelectedOption(Guid attendanceId, Guid optionId) => GetScheduleInput(attendanceId).SelectedOptionId = optionId;

    private void SetMeetingUrl(Guid attendanceId, ChangeEventArgs args) => GetScheduleInput(attendanceId).MeetingUrl = args.Value?.ToString() ?? string.Empty;

    private void SetExternalConfirmation(Guid attendanceId, ChangeEventArgs args) =>
        GetScheduleInput(attendanceId).ConfirmedExternally = args.Value is bool confirmed && confirmed;

    private sealed class MeetingScheduleInput
    {
        public Guid? ParticipantUserId { get; set; }
        public Guid? SelectedOptionId { get; set; }
        public string MeetingUrl { get; set; } = string.Empty;
        public bool ConfirmedExternally { get; set; }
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
            await LoadAsync();
            StateHasChanged();
        }));
        connection.Reconnected += _ => InvokeAsync(async () =>
        {
            await LoadAsync();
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
                await LoadAsync();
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
