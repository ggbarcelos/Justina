using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.SignalR.Client;

namespace Justina.Partner.Client.Features.Leads;

public partial class PartnerLeadPage : ComponentBase, IAsyncDisposable
{
    internal const long MaximumPdfBytes = 10 * 1024 * 1024;
    internal const long MaximumBankContractBytes = 25 * 1024 * 1024;
    private long SelectedPdfMaximum => _isBankContract ? MaximumBankContractBytes : MaximumPdfBytes;

    [Inject] private HttpClient Http { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    private PartnerLeadApiClient Api => _api ??= new PartnerLeadApiClient(Http);
    private PartnerLeadApiClient? _api;

    private LeadInput _model = new();
    private EditContext _editContext = null!;
    private IBrowserFile? _selectedPdf;
    private PartnerLeadCreated? _createdLead;
    private bool _busy;
    private bool _leadCreated;
    private bool _pdfUploaded;
    private bool _isBankContract;
    private bool _messageIsError;
    private string? _message;
    private string? _uploadIdempotencyKey;
    private bool _canReplacePdf;
    private IReadOnlyDictionary<string, string[]> _serverErrors = new Dictionary<string, string[]>();

    protected override void OnInitialized()
    {
        _editContext = new EditContext(_model);
    }

    private bool _showClients;
    private void ShowLeads() => _showClients = false;
    private void ShowClients() => _showClients = true;
    private bool _showForm;
    private Guid? _editingAttendanceId;
    private Guid? _leadIdPendingDeletion;
    private Guid? _draggingLeadId;
    private long _editingVersion;
    private bool _loadingList = true;
    private bool _hasLoadedList;
    private string? _listError;
    private string _search = string.Empty;
    private int _page = 1;
    private int _totalCount;
    private long _listLoadGeneration;
    private const int PageSize = 10;
    private const int MaximumMeetingSuggestions = 12;
    private const int InitialMeetingSuggestions = 3;
    private IReadOnlyList<PartnerAttendanceDetail> _leads = [];
    private int TotalPages => Math.Max(1, (int)Math.Ceiling((double)_totalCount / PageSize));
    private HubConnection? _crmHubConnection;
    private Task? _crmHubConnectTask;
    private Task? _crmHubReconnectTask;
    private readonly CancellationTokenSource _crmHubLifetime = new();
    private IEnumerable<PartnerAttendanceDetail> FilteredLeads => _leads.Where(lead =>
        string.IsNullOrWhiteSpace(_search) || lead.Lead.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
        || lead.Lead.Contact.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
        || lead.Lead.Email.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase));
    private static bool CanRequestMeeting(PartnerAttendanceDetail lead) =>
        !lead.IsDeleted && lead.MeetingRequestStatus is "none" or "needs_options";

    protected override async Task OnInitializedAsync()
    {
        await LoadListAsync();
        _crmHubConnectTask = ConnectRealtimeAsync(_crmHubLifetime.Token);
    }

    private async Task LoadListAsync(bool showLoading = true)
    {
        var generation = ++_listLoadGeneration;
        if (showLoading || !_hasLoadedList) _loadingList = true;
        _listError = null;
        try
        {
            var page = await Api.ListAsync(_page, PageSize, CancellationToken.None);
            if (generation != _listLoadGeneration) return;
            if (!page.IsSuccess || page.Value is null)
            {
                _listError = page.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                    ? "Sua sessão não tem autorização para consultar leads. Fale com o administrador."
                    : "Não foi possível carregar os leads. Tente novamente.";
                return;
            }
            _totalCount = page.Value.TotalCount;
            var details = await Task.WhenAll(page.Value.Items.Select(item => Api.GetAsync(item.Id, CancellationToken.None)));
            if (generation != _listLoadGeneration) return;
            if (details.Any(item => !item.IsSuccess || item.Value is null))
            {
                _listError = "Não foi possível carregar os dados dos contatos. Tente novamente.";
                return;
            }
            _leads = details.Select(item => item.Value!).ToArray();
            _hasLoadedList = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (generation == _listLoadGeneration)
                _listError = "Não foi possível carregar os leads. Verifique sua conexão e tente novamente.";
        }
        finally
        {
            if (generation == _listLoadGeneration) _loadingList = false;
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
                _crmHubConnection = connection;
                await connection.StartAsync(cancellationToken);
                await HandleRealtimeChangeAsync();
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (connection is not null) await connection.DisposeAsync();
                return;
            }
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
        if (string.IsNullOrWhiteSpace(csrf?.Token))
            throw new InvalidOperationException("The partner CRM realtime CSRF token is unavailable.");

        var connection = new HubConnectionBuilder()
            .WithUrl(Navigation.ToAbsoluteUri("/api/v1/hubs/lead-crm"), options =>
            {
                options.Headers.Add("X-CSRF-Token", csrf.Token);
                options.Headers.Add("X-Justina-Client-Version", typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            })
            .WithAutomaticReconnect()
            .Build();
        connection.On("crmChanged", HandleRealtimeChangeAsync);
        connection.Reconnected += _ => HandleRealtimeChangeAsync();
        connection.Closed += _ =>
        {
            if (!cancellationToken.IsCancellationRequested)
                _crmHubReconnectTask = ReconnectRealtimeAsync(connection, cancellationToken);
            return Task.CompletedTask;
        };
        return connection;
    }

    private Task HandleRealtimeChangeAsync() => InvokeAsync(async () =>
    {
        await LoadListAsync(showLoading: false);
        StateHasChanged();
    });

    private async Task ReconnectRealtimeAsync(HubConnection connection, CancellationToken cancellationToken)
    {
        if (_crmHubConnection == connection) _crmHubConnection = null;
        await connection.DisposeAsync();
        while (!cancellationToken.IsCancellationRequested)
        {
            HubConnection? replacement = null;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                replacement = await CreateRealtimeConnectionAsync(cancellationToken);
                _crmHubConnection = replacement;
                await replacement.StartAsync(cancellationToken);
                await HandleRealtimeChangeAsync();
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
                if (_crmHubConnection == replacement) _crmHubConnection = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _crmHubLifetime.CancelAsync();
        if (_crmHubConnectTask is not null)
        {
            try { await _crmHubConnectTask; }
            catch (OperationCanceledException) { }
        }
        if (_crmHubReconnectTask is not null)
        {
            try { await _crmHubReconnectTask; }
            catch (OperationCanceledException) { }
        }
        if (_crmHubConnection is not null)
            await _crmHubConnection.DisposeAsync();
        _crmHubLifetime.Dispose();
    }

    private Task ReloadListAsync() => LoadListAsync(showLoading: false);
    private async Task PreviousPageAsync() { if (_page > 1) { _page--; _search = string.Empty; await LoadListAsync(); } }
    private async Task NextPageAsync() { if (_page < TotalPages) { _page++; _search = string.Empty; await LoadListAsync(); } }
    private void OpenForm()
    {
        _editingAttendanceId = null;
        _model = new LeadInput();
        _editContext = new EditContext(_model);
        _selectedPdf = null;
        _createdLead = null;
        _leadCreated = _pdfUploaded = _canReplacePdf = _messageIsError = _isBankContract = false;
        _message = _uploadIdempotencyKey = null;
        _serverErrors = new Dictionary<string, string[]>();
        _showForm = true;
    }

    private void OpenEditForm(PartnerAttendanceDetail attendance)
    {
        _editingAttendanceId = attendance.Id;
        _editingVersion = attendance.Version;
        _model = new LeadInput
        {
            IsEditing = true,
            Name = attendance.Lead.Name,
            Contact = attendance.Lead.Contact,
            Email = attendance.Lead.Email,
            Reason = attendance.Lead.Reason,
            Source = attendance.Lead.Source,
            PartyKind = attendance.Lead.PartyKind,
            Temperature = attendance.Temperature
        };
        _editContext = new EditContext(_model);
        _selectedPdf = null;
        _createdLead = null;
        _leadCreated = _pdfUploaded = _canReplacePdf = _messageIsError = _isBankContract = false;
        _message = null;
        _serverErrors = new Dictionary<string, string[]>();
        _showForm = true;
    }

    private Guid? _meetingRequestAttendanceId;
    private long _meetingRequestExpectedVersion;
    private readonly List<MeetingSuggestionDraft> _meetingSuggestionValues = [];
    private string? _meetingRequestError;
    private static readonly CultureInfo MeetingCulture = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] MeetingWeekDays = ["seg", "ter", "qua", "qui", "sex", "sáb", "dom"];

    private string LocalTimeZoneLabel => TimeZoneInfo.Local.Id;

    private void OpenMeetingRequestForm(PartnerAttendanceDetail attendance)
    {
        _meetingRequestAttendanceId = attendance.Id;
        _meetingRequestExpectedVersion = attendance.Version;
        _meetingSuggestionValues.Clear();
        _meetingSuggestionValues.AddRange(Enumerable.Range(0, InitialMeetingSuggestions).Select(_ => new MeetingSuggestionDraft()));
        _meetingRequestError = null;
        _message = null;
    }

    private void CloseMeetingRequestForm()
    {
        _meetingRequestAttendanceId = null;
        _meetingRequestError = null;
    }

    private void AddMeetingSuggestion()
    {
        if (_meetingSuggestionValues.Count < MaximumMeetingSuggestions)
            _meetingSuggestionValues.Add(new MeetingSuggestionDraft());
    }

    private void RemoveMeetingSuggestion(int index)
    {
        if (_meetingSuggestionValues.Count > 1 && index >= 0 && index < _meetingSuggestionValues.Count)
            _meetingSuggestionValues.RemoveAt(index);
    }

    private void OpenMeetingPicker(MeetingSuggestionDraft draft)
    {
        var selectedDate = TryParseMeetingSuggestionDate(draft.Date, out var parsedDate) ? parsedDate : DateTime.Today;
        draft.CalendarMonth = new DateTime(selectedDate.Year, selectedDate.Month, 1);
    }

    private string MeetingCalendarMonthLabel(MeetingSuggestionDraft draft)
    {
        var month = draft.CalendarMonth.ToString("MMMM", MeetingCulture);
        return $"{char.ToUpper(month[0], MeetingCulture)}{month[1..]} de {draft.CalendarMonth.ToString("yyyy", MeetingCulture)}";
    }

    private bool IsFirstMeetingCalendarMonth(MeetingSuggestionDraft draft) =>
        draft.CalendarMonth <= new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

    private IReadOnlyList<DateTime> GetMeetingCalendarDays(MeetingSuggestionDraft draft)
    {
        var firstDay = draft.CalendarMonth.AddDays(-(((int)draft.CalendarMonth.DayOfWeek + 6) % 7));
        return Enumerable.Range(0, 42).Select(offset => firstDay.AddDays(offset)).ToArray();
    }

    private void ChangeMeetingCalendarMonth(MeetingSuggestionDraft draft, int offset)
    {
        var nextMonth = draft.CalendarMonth.AddMonths(offset);
        var firstAllowedMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        if (nextMonth >= firstAllowedMonth)
            draft.CalendarMonth = nextMonth;
    }

    private void SelectMeetingSuggestionDate(MeetingSuggestionDraft draft, DateTime date)
    {
        if (date.Date < DateTime.Today)
            return;

        draft.Date = date.ToString("dd/MM/yyyy", MeetingCulture);
        draft.CalendarMonth = new DateTime(date.Year, date.Month, 1);
    }

    private bool IsMeetingSuggestionDateSelected(MeetingSuggestionDraft draft, DateTime date) =>
        TryParseMeetingSuggestionDate(draft.Date, out var selectedDate)
        && selectedDate.Date == date.Date;

    private bool IsMeetingCalendarOutsideMonth(MeetingSuggestionDraft draft, DateTime date) =>
        date.Month != draft.CalendarMonth.Month || date.Year != draft.CalendarMonth.Year;

    private string MeetingSuggestionSummary(MeetingSuggestionDraft draft)
    {
        var hasDate = TryParseMeetingSuggestionDate(draft.Date, out var date);
        var hasTime = TryParseMeetingSuggestionTime(draft, out var selectedTime);
        var time = hasTime ? selectedTime.ToString("HH:mm", CultureInfo.InvariantCulture) : string.Empty;
        if (hasDate && hasTime)
            return $"{date.ToString("dd/MM/yyyy", MeetingCulture)} · {time}";
        if (hasDate)
            return $"{date.ToString("dd/MM/yyyy", MeetingCulture)} · {(string.IsNullOrEmpty(draft.Hour) ? "Escolha o horário" : "Escolha os minutos")}";
        if (hasTime)
            return $"Escolha uma data · {time}";
        if (!string.IsNullOrEmpty(draft.Hour) || !string.IsNullOrEmpty(draft.Minute))
            return $"Escolha a { (string.IsNullOrEmpty(draft.Hour) ? "hora" : "data e os minutos")}";
        return "Escolher data e horário";
    }

    private static bool TryParseMeetingSuggestionDate(string value, out DateTime date) =>
        DateTime.TryParseExact(value.Trim(), "dd/MM/yyyy", MeetingCulture, DateTimeStyles.None, out date);

    private static bool TryParseMeetingSuggestionTime(MeetingSuggestionDraft draft, out TimeOnly time)
    {
        if (int.TryParse(draft.Hour, NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            && int.TryParse(draft.Minute, NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
            && hour is >= 0 and <= 23
            && minute is >= 0 and <= 59)
        {
            time = new TimeOnly(hour, minute);
            return true;
        }

        time = default;
        return false;
    }

    private sealed class MeetingSuggestionDraft
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Date { get; set; } = string.Empty;
        public string Hour { get; set; } = string.Empty;
        public string Minute { get; set; } = string.Empty;
        public DateTime CalendarMonth { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    }

    private async Task SubmitMeetingRequestAsync(PartnerAttendanceDetail attendance)
    {
        var enteredValues = _meetingSuggestionValues.Select((draft, index) => (Draft: draft, Index: index))
            .Where(item => !string.IsNullOrWhiteSpace(item.Draft.Date)
                || !string.IsNullOrEmpty(item.Draft.Hour)
                || !string.IsNullOrEmpty(item.Draft.Minute)).ToArray();
        if (_meetingRequestAttendanceId != attendance.Id || enteredValues.Length is < 1 or > MaximumMeetingSuggestions)
        {
            _meetingRequestError = "Informe pelo menos um horário futuro (até 12 opções).";
            return;
        }

        var timeZone = TimeZoneInfo.Local;
        var suggestions = new List<PartnerMeetingSuggestion>(enteredValues.Length);
        var instants = new HashSet<DateTimeOffset>();
        foreach (var (draft, index) in enteredValues)
        {
            if (string.IsNullOrWhiteSpace(draft.Date) || !TryParseMeetingSuggestionTime(draft, out var selectedTime))
            {
                _meetingRequestError = $"Informe a data e o horário completos da opção {index + 1}.";
                return;
            }

            if (!TryParseMeetingSuggestionDate(draft.Date, out var selectedDate))
            {
                _meetingRequestError = $"Revise a opção {index + 1}. Use o formato dd/mm/aaaa e horário HH:mm.";
                return;
            }

            var localDateTime = selectedDate.Date.Add(selectedTime.ToTimeSpan());
            var localTime = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
            if (timeZone.IsInvalidTime(localTime))
            {
                _meetingRequestError = $"A opção {index + 1} não existe devido à mudança de fuso horário.";
                return;
            }

            var proposedAt = new DateTimeOffset(DateTime.SpecifyKind(localDateTime, DateTimeKind.Local));
            if (proposedAt <= DateTimeOffset.UtcNow)
            {
                _meetingRequestError = $"A opção {index + 1} precisa estar no futuro.";
                return;
            }
            if (!instants.Add(proposedAt.ToUniversalTime()))
            {
                _meetingRequestError = "As opções precisam ter datas e horários diferentes.";
                return;
            }
            suggestions.Add(new PartnerMeetingSuggestion(proposedAt));
        }

        _busy = true;
        _meetingRequestError = null;
        try
        {
            var request = new PartnerMeetingRequest(suggestions, timeZone.Id, _meetingRequestExpectedVersion);
            var result = await Api.RequestMeetingAsync(attendance.Id, request, CancellationToken.None);
            if (!result.IsSuccess)
            {
                _meetingRequestError = result.StatusCode == HttpStatusCode.Conflict
                    ? "Este lead mudou desde que você abriu o formulário. Atualize o CRM e tente novamente."
                    : "Não foi possível solicitar a reunião. Revise os horários e tente novamente.";
                return;
            }
            _message = $"Solicitação de reunião enviada para {attendance.Lead.Name}. A equipe comercial entrará em contato para agendar.";
            _messageIsError = false;
            CloseMeetingRequestForm();
            await LoadListAsync();
        }
        catch (HttpRequestException) { _meetingRequestError = "Não foi possível conectar à Justina. Tente novamente."; }
        finally { _busy = false; }
    }

    private void BeginLeadDrag(Guid attendanceId) => _draggingLeadId = attendanceId;
    private void EndLeadDrag() => _draggingLeadId = null;

    private async Task DropLeadIntoMeetingRequestAsync()
    {
        var attendance = _leads.FirstOrDefault(item => item.Id == _draggingLeadId && CanRequestMeeting(item));
        _draggingLeadId = null;
        if (attendance is not null)
        {
            OpenMeetingRequestForm(attendance);
        }
    }

    private long _deleteExpectedVersion;
    private void AskToDeleteLead(PartnerAttendanceDetail attendance)
    {
        _leadIdPendingDeletion = attendance.Id;
        _deleteExpectedVersion = attendance.Version;
    }
    private void CancelDeleteLead() => _leadIdPendingDeletion = null;

    private async Task ConfirmDeleteLeadAsync(PartnerAttendanceDetail attendance)
    {
        _busy = true;
        try
        {
            var result = await Api.DeleteAsync(attendance.Id, _deleteExpectedVersion, CancellationToken.None);
            if (!result.IsSuccess)
            {
                ShowApiError(result.StatusCode, result.Errors, "Não foi possível excluir o lead. Atualize o CRM e tente novamente.");
                return;
            }
            _leadIdPendingDeletion = null;
            _message = $"Lead de {attendance.Lead.Name} removido do CRM.";
            _messageIsError = false;
            await LoadListAsync();
        }
        catch (HttpRequestException) { _message = "Não foi possível conectar à Justina. Tente novamente."; _messageIsError = true; }
        finally { _busy = false; }
    }
    private async Task ReturnToListAsync()
    {
        _showForm = false;
        _editingAttendanceId = null;
        _showClients = false;
        _page = 1;
        _search = string.Empty;
        await LoadListAsync();
    }

    private async Task HandleSubmitAsync(EditContext editContext)
    {
        _message = null;
        _serverErrors = new Dictionary<string, string[]>();
        if (!await editContext.ValidateAsync())
        {
            return;
        }

        if (_isBankContract && _selectedPdf is null || _selectedPdf is not null && _selectedPdf.Size > SelectedPdfMaximum)
        {
            ShowPdfSizeError();
            return;
        }

        _busy = true;
        try
        {
            if (_editingAttendanceId is Guid editingId)
            {
                var update = await Api.UpdateAsync(editingId, new PartnerLeadEditRequest(
                    _model.Name.Trim(), _model.Contact.Trim(), _model.Email.Trim(), _model.Reason.Trim(), _model.Source, _editingVersion), CancellationToken.None);
                if (!update.IsSuccess)
                {
                    ShowApiError(update.StatusCode, update.Errors, "Não foi possível salvar as alterações. Atualize o CRM e tente novamente.");
                    return;
                }
                _message = "Alterações salvas.";
                _messageIsError = false;
                await ReturnToListAsync();
                return;
            }

            var result = await Api.CreateAsync(
                new PartnerLeadRequest(_model.Name.Trim(), _model.Contact.Trim(), _model.Email.Trim(), _model.Reason.Trim(), _model.Source, _model.PartyKind, _model.TaxIdentifier.Trim(), _model.PartyKind == "company" && !string.IsNullOrWhiteSpace(_model.LegalName) ? _model.LegalName.Trim() : null, _model.Temperature),
                CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                ShowApiError(result.StatusCode, result.Errors, "Não foi possível cadastrar o lead. Confira os dados e tente novamente.");
                return;
            }

            _createdLead = result.Value;
            _leadCreated = true;
            _message = $"Lead cadastrado e encaminhado à fila comercial.";
            _messageIsError = false;

            if (_selectedPdf is not null)
            {
                await UploadSelectedPdfAsync();
            }
        }
        catch (HttpRequestException)
        {
            _message = "Não foi possível conectar à Justina. Verifique sua conexão e tente novamente.";
            _messageIsError = true;
        }
        catch (TaskCanceledException)
        {
            _message = "A solicitação demorou mais que o esperado. Confira a fila antes de tentar novamente.";
            _messageIsError = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private void HandlePdfSelected(InputFileChangeEventArgs args)
    {
        _serverErrors = new Dictionary<string, string[]>();
        _message = null;
        _selectedPdf = args.File;
        _uploadIdempotencyKey = null;
        if (_selectedPdf.Size <= 0 || _selectedPdf.Size > SelectedPdfMaximum)
        {
            _selectedPdf = null;
            _canReplacePdf = _leadCreated;
            ShowPdfSizeError();
        }
        else if (!string.Equals(_selectedPdf.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
                 && !Path.GetExtension(_selectedPdf.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            _selectedPdf = null;
            _canReplacePdf = _leadCreated;
            _serverErrors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["file"] = ["Selecione um arquivo PDF."]
            };
        }
        else
        {
            _canReplacePdf = false;
        }
    }

    private void ShowPdfSizeError()
    {
        _serverErrors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["file"] = [$"Selecione um PDF de até {SelectedPdfMaximum / 1024 / 1024} MB."]
        };
    }

    private async Task RetryPdfUploadAsync()
    {
        if (_selectedPdf is null || _createdLead is null || _busy || _pdfUploaded)
        {
            return;
        }

        _busy = true;
        try
        {
            await UploadSelectedPdfAsync();
        }
        catch (HttpRequestException)
        {
            _message = "Não foi possível conectar para enviar o PDF. O atendimento continua registrado; tente novamente.";
            _messageIsError = true;
        }
        catch (TaskCanceledException)
        {
            _message = "O envio demorou mais que o esperado. O atendimento continua registrado; confira antes de tentar novamente.";
            _messageIsError = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task UploadSelectedPdfAsync()
    {
        if (_selectedPdf is null || _createdLead is null)
        {
            return;
        }

        _uploadIdempotencyKey ??= Guid.NewGuid().ToString("N");
        var result = await Api.UploadInitialPdfAsync(
            _createdLead.AttendanceId,
            _selectedPdf,
            _uploadIdempotencyKey,
            _isBankContract,
            CancellationToken.None);
        if (result.IsSuccess)
        {
            _pdfUploaded = true;
            _canReplacePdf = false;
            _uploadIdempotencyKey = null;
            _message = _isBankContract
                ? "Contrato bancário enviado para extração."
                : "Lead cadastrado e PDF inicial enviado com segurança.";
            _messageIsError = false;
            return;
        }

        _canReplacePdf = result.StatusCode == HttpStatusCode.BadRequest;
        ShowApiError(result.StatusCode, result.Errors,
            "O atendimento foi registrado, mas o PDF não foi enviado. Tente reenviar o arquivo.");
        _message = "O atendimento continua registrado. " + _message;
        _messageIsError = true;
    }

    private void ShowApiError(HttpStatusCode statusCode, IReadOnlyDictionary<string, string[]> errors, string fallback)
    {
        _serverErrors = errors;
        _message = statusCode switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound => "Sua sessão não tem autorização para registrar neste vínculo. Atualize a página ou fale com o administrador.",
            HttpStatusCode.ServiceUnavailable => "O serviço está temporariamente indisponível. Tente novamente em instantes.",
            HttpStatusCode.Conflict => "Os dados entraram em conflito com uma operação já registrada. Atualize a página antes de tentar novamente.",
            _ => fallback
        };
        _messageIsError = true;
    }

    private static string StateLabel(string value) => value switch
    {
        "new" => "Novo",
        "awaiting_assignment" => "Aguardando responsável",
        "assigned" => "Atribuído",
        _ => value
    };

    private static string TemperatureLabel(string value) => value switch
    {
        "hot" => "Quente",
        "warm" => "Morno",
        "cold" => "Frio",
        _ => "Ainda não classificado"
    };

    private static string SourceLabel(string value) => value switch
    {
        "referral" => "Indicação",
        "whatsapp" => "WhatsApp",
        "website" => "Site",
        "social_media" => "Redes sociais",
        "event" => "Evento",
        "other" => "Outro",
        _ => "Não informada"
    };

    private static string PartyKindLabel(string value) => value switch
    {
        "individual" => "Pessoa física",
        "company" => "Pessoa jurídica",
        _ => "Não informado"
    };

    private static string MeetingRequestLabel(string value) => value switch
    {
        "needs_options" => "A equipe precisa de novas opções de horário",
        "requested" => "A equipe recebeu seu pedido",
        "forwarded" => "Em contato para definir o horário",
        "scheduled" => "Reunião agendada",
        _ => "Ainda sem pedido de reunião"
    };

    private string? FieldError(string field) =>
        _serverErrors.TryGetValue(field, out var errors) ? string.Join(" ", errors) : null;

    private string NoticeClass => _messageIsError
        ? "partner-lead__notice partner-lead__notice--error"
        : "partner-lead__notice partner-lead__notice--success";

    private string NoticeRole => _messageIsError ? "alert" : "status";

    private sealed record RealtimeCsrfResponse(string Token);

    private sealed class LeadInput : IValidatableObject
    {
        public string Source { get; set; } = "unspecified";
        public string PartyKind { get; set; } = string.Empty;
        public string Temperature { get; set; } = string.Empty;

        [StringLength(18, ErrorMessage = "Use um CPF ou CNPJ válido.")]
        public string TaxIdentifier { get; set; } = string.Empty;
        public bool IsEditing { get; set; }

        [StringLength(256, ErrorMessage = "Use no máximo 256 caracteres.")]
        public string LegalName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o nome do contato.")]
        [StringLength(256, ErrorMessage = "Use no máximo 256 caracteres.")]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe um telefone ou outro contato.")]
        [StringLength(256, ErrorMessage = "Use no máximo 256 caracteres.")]
        public string Contact { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o e-mail de contato.")]
        [EmailAddress(ErrorMessage = "Informe um endereço de e-mail válido.")]
        [StringLength(320, ErrorMessage = "Use no máximo 320 caracteres.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Descreva brevemente o motivo do atendimento.")]
        [StringLength(4000, ErrorMessage = "Use no máximo 4.000 caracteres.")]
        public string Reason { get; set; } = string.Empty;

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (!IsEditing && Temperature is not ("cold" or "warm" or "hot"))
                yield return new ValidationResult("Selecione frio, morno ou quente.", [nameof(Temperature)]);
            if (IsEditing) yield break;
            if (PartyKind is not ("individual" or "company"))
                yield return new ValidationResult("Selecione pessoa física ou pessoa jurídica.", [nameof(PartyKind)]);
            if (string.IsNullOrWhiteSpace(TaxIdentifier))
                yield return new ValidationResult("Informe o CPF ou CNPJ.", [nameof(TaxIdentifier)]);
            if (PartyKind == "company" && string.IsNullOrWhiteSpace(LegalName))
                yield return new ValidationResult("Informe a razão social.", [nameof(LegalName)]);
        }
    }
}
