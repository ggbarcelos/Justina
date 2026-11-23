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
        if (!item.CanSchedule)
        {
            _error = "Somente o comercial encaminhado pode confirmar este horário.";
            return;
        }
        var input = GetScheduleInput(item.AttendanceId);
        if (input.SelectedOptionId is not Guid selectedOptionId)
        {
            _error = "Escolha uma das opções enviadas pelo parceiro.";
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

        if (!IsValidMeetingUrl(input.MeetingUrl))
        {
            _error = "Cole um link HTTPS válido da reunião no Teams.";
            return;
        }

        _busy = true;
        _busyAttendanceId = item.AttendanceId;
        _error = null;
        _message = null;
        try
        {
            var result = await _api.ScheduleMeetingRequestAsync(item.AttendanceId,
                new MeetingRequestScheduleRequest(selectedOptionId, input.MeetingUrl!.Trim(), item.Version), CancellationToken.None);
            if (!result.IsSuccess)
            {
                _error = result.UserMessage;
                return;
            }
            _message = $"Reunião agendada para {item.LeadName}. Os convites entraram na fila de envio para os participantes.";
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

    private Task ParticipantChangedAsync(MeetingRequestSummary item, ChangeEventArgs args)
    {
        var input = GetScheduleInput(item.AttendanceId);
        input.ParticipantUserId = Guid.TryParse(args.Value?.ToString(), out var participantUserId)
            ? participantUserId
            : null;
        _error = null;
        return Task.CompletedTask;
    }

    private Task MeetingUrlChangedAsync(MeetingRequestSummary item, ChangeEventArgs args)
    {
        GetScheduleInput(item.AttendanceId).MeetingUrl = args.Value?.ToString();
        _error = null;
        _message = null;
        return Task.CompletedTask;
    }

    private async Task SaveParticipantAsync(MeetingRequestSummary item)
    {
        if (GetScheduleInput(item.AttendanceId).ParticipantUserId is not Guid participantUserId)
        {
            _error = "Escolha o comercial interno que participará desta reunião.";
            return;
        }

        await ForwardAsync(item);
    }

    private bool IsOptionUnavailable(MeetingRequestSummary request, Guid optionId) =>
        request.Suggestions.FirstOrDefault(item => item.Id == optionId)?.ProposedAt <= DateTimeOffset.UtcNow;

    private bool CanSchedule(MeetingRequestSummary item, MeetingScheduleInput input)
    {
        if (_busy || !item.CanSchedule || item.MeetingParticipantUserId is not Guid assignedParticipantId
            || assignedParticipantId != input.ParticipantUserId
            || input.SelectedOptionId is not Guid optionId
            || !IsValidMeetingUrl(input.MeetingUrl)
            || item.Suggestions.FirstOrDefault(option => option.Id == optionId) is not { } selectedOption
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

    private static string MeetingRequestStatusLabel(string status) => status switch
    {
        "requested" => "Novo pedido",
        "forwarded" => "Encaminhado",
        "needs_options" => "Aguardando novas opções",
        _ => "Pedido de reunião"
    };

    private Task SelectOptionAsync(MeetingRequestSummary item, Guid optionId)
    {
        var input = GetScheduleInput(item.AttendanceId);
        input.SelectedOptionId = optionId;
        return Task.CompletedTask;
    }

    private sealed class MeetingScheduleInput
    {
        public Guid? ParticipantUserId { get; set; }
        public Guid? SelectedOptionId { get; set; }
        public string? MeetingUrl { get; set; }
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
