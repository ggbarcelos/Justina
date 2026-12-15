using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.SignalR.Client;
using Justina.Ui.Shared.Leads;

namespace Justina.Partner.Client.Features.Leads;

public partial class PartnerLeadPage : ComponentBase, IAsyncDisposable
{
    internal const long MaximumPdfBytes = 10 * 1024 * 1024;
    internal const long MaximumBankContractBytes = 25 * 1024 * 1024;
    private const long MaximumTotalBytes = 47 * 1024 * 1024;
    private IReadOnlyList<IBrowserFile> _statements = [];
    private IReadOnlyList<IBrowserFile> _otherDocuments = [];
    private readonly Dictionary<Guid, IReadOnlyList<PartnerDocument>> _documents = [];
    private int _statementsInputVersion;
    private int _otherInputVersion;
    private bool _tooManyStatements;
    private bool _tooManyOtherDocuments;
    private string _registrationKey = Guid.NewGuid().ToString("N");

    [Inject] private HttpClient Http { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    private PartnerLeadApiClient Api => _api ??= new PartnerLeadApiClient(Http);
    private PartnerLeadApiClient? _api;

    private LeadInput _model = new();
    private EditContext _editContext = null!;
    private IReadOnlyList<IBrowserFile> _contracts = [];
    private int _contractVersion;
    private bool _tooManyContracts;
    private PartnerLeadCreated? _createdLead;
    private bool _busy;
    private bool _leadCreated;
    private bool _validationFailed;

    private bool _messageIsError;
    private string? _message;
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
    private long _editingVersion;
    private bool _loadingList = true;
    private bool _hasLoadedList;
    private string? _listError;
    private string _search = string.Empty;
    private int _page = 1;
    private int _totalCount;
    private long _listLoadGeneration;
    private const int PageSize = 10;
    private IReadOnlyList<PartnerAttendanceDetail> _leads = [];
    private int TotalPages => Math.Max(1, (int)Math.Ceiling((double)_totalCount / PageSize));
    private HubConnection? _crmHubConnection;
    private Task? _crmHubConnectTask;
    private Task? _diagnosisRefreshTask;
    private Task? _crmHubReconnectTask;
    private readonly CancellationTokenSource _crmHubLifetime = new();
    private static string PartnerLaneFor(string? status)
    {
        var lane = DiagnosisBoard.LaneFor(status);
        return lane == "awaiting_contract" ? "failed" : lane;
    }

    private IEnumerable<PartnerAttendanceDetail> FilteredLeads => _leads.Where(lead =>
        string.IsNullOrWhiteSpace(_search) || lead.Lead.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
        || lead.Lead.Contact.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
        || lead.Lead.Email.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase));
    protected override async Task OnInitializedAsync()
    {
        await LoadListAsync();
        _crmHubConnectTask = ConnectRealtimeAsync(_crmHubLifetime.Token);
        _diagnosisRefreshTask = RefreshProcessingLeadsAsync(_crmHubLifetime.Token);
    }

    private async Task RefreshProcessingLeadsAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            if (!_showForm && !_loadingList && _leads.Any(lead => DiagnosisBoard.LaneFor(lead.DiagnosisStatus) == "pending"))
                await HandleRealtimeChangeAsync();
        }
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
        if (_diagnosisRefreshTask is not null)
        {
            try { await _diagnosisRefreshTask; }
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
        ClearContracts();
        _createdLead = null;
        _leadCreated = _messageIsError = _validationFailed = false;
        _statements = _otherDocuments = [];
        _tooManyStatements = _tooManyOtherDocuments = false;
        _message = null;
        _registrationKey = Guid.NewGuid().ToString("N");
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
        ClearContracts();
        _createdLead = null;
        _leadCreated = _messageIsError = false;
        _statements = _otherDocuments = [];
        _tooManyStatements = _tooManyOtherDocuments = false;
        _message = null;
        _serverErrors = new Dictionary<string, string[]>();
        _showForm = true;
    }

    private async Task ShowDocumentsAsync(Guid attendanceId)
    {
        try
        {
            var documents = await Api.ListDocumentsAsync(attendanceId, _crmHubLifetime.Token);
            if (documents is not null)
            {
                _documents[attendanceId] = documents;
                return;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
        }
        _message = "Não foi possível consultar os documentos deste lead.";
        _messageIsError = true;
    }

    private async Task SendContractAsync(Guid attendanceId, InputFileChangeEventArgs args)
    {
        _busy = true;
        _message = null;
        try
        {
            if (args.FileCount > 10 || args.GetMultipleFiles(10).Any(file => !IsPdf(file, MaximumBankContractBytes)))
            {
                _message = "Selecione até dez PDFs de até 25 MB cada.";
                _messageIsError = true;
                return;
            }
            var failed = new List<string>();
            foreach (var file in args.GetMultipleFiles(10))
            {
                try
                {
                    var result = await Api.UploadInitialPdfAsync(attendanceId, file, Guid.NewGuid().ToString("N"),
                        isBankContract: true, _crmHubLifetime.Token);
                    if (!result.IsSuccess) failed.Add(file.Name);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
                {
                    _crmHubLifetime.Token.ThrowIfCancellationRequested();
                    failed.Add(file.Name);
                }
            }
            _messageIsError = failed.Count > 0;
            _message = _messageIsError ? $"Confira os envios e tente novamente os arquivos com erro: {string.Join(", ", failed)}"
                : $"{args.FileCount} contrato(s) enviado(s) para extração.";
            await LoadListAsync(showLoading: false);
            if (_documents.ContainsKey(attendanceId))
                await ShowDocumentsAsync(attendanceId);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            _message = "Não foi possível enviar o contrato. Confira o arquivo e tente novamente.";
            _messageIsError = true;
        }
        finally
        {
            _busy = false;
        }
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
        if (_busy) return;
        _message = null;
        _serverErrors = new Dictionary<string, string[]>();
        _validationFailed = false;
        if (!await editContext.ValidateAsync())
        {
            _validationFailed = true;
            return;
        }

        if (!_model.IsEditing && !ValidateDocuments())
            return;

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
                _contracts, _statements, _otherDocuments, _registrationKey, _crmHubLifetime.Token);
            if (!result.IsSuccess || result.Value is null)
            {
                ShowApiError(result.StatusCode, result.Errors, "Não foi possível cadastrar o lead. Confira os dados e tente novamente.");
                return;
            }

            _createdLead = result.Value;
            _leadCreated = true;
            _message = "Lead cadastrado. Contrato bancário enviado para extração.";
            _messageIsError = false;
            await ReturnToListAsync();

        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            _message = "Não foi possível enviar o cadastro. Verifique sua conexão e tente novamente.";
            _messageIsError = true;
        }
        catch (TaskCanceledException)
        {
            _message = "A solicitação demorou mais que o esperado. Tente enviar novamente com os mesmos dados e arquivos.";
            _messageIsError = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private static string PdfSize(long bytes) =>
        (bytes < 1048576 ? Math.Max(1, bytes / 1024d).ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) + " KB"
            : (bytes / 1048576d).ToString("N1", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) + " MB");

    private void SelectContract(InputFileChangeEventArgs args)
    {
        _tooManyContracts = args.FileCount > 10;
        _contracts = _tooManyContracts ? [] : args.GetMultipleFiles(10);
        ValidateDocuments();
    }

    private void ClearContracts()
    {
        _contracts = [];
        _tooManyContracts = false;
        _contractVersion++;
    }

    private void SelectStatements(InputFileChangeEventArgs args)
    {
        _tooManyStatements = args.FileCount > 9;
        _statements = _tooManyStatements ? [] : args.GetMultipleFiles(9);
        if (_tooManyStatements) ValidateDocuments();
    }

    private void SelectOtherDocuments(InputFileChangeEventArgs args)
    {
        _tooManyOtherDocuments = args.FileCount > 9;
        _otherDocuments = _tooManyOtherDocuments ? [] : args.GetMultipleFiles(9);
        if (_tooManyOtherDocuments) ValidateDocuments();
    }

    private void ClearStatements()
    {
        _statements = [];
        _tooManyStatements = false;
        _statementsInputVersion++;
    }

    private void ClearOtherDocuments()
    {
        _otherDocuments = [];
        _tooManyOtherDocuments = false;
        _otherInputVersion++;
    }

    private bool ValidateDocuments()
    {
        var errors = new Dictionary<string, string[]>();
        if (_tooManyContracts)
            errors["contract"] = ["Selecione até dez contratos."];
        else if (_contracts.Count == 0)
            errors["contract"] = ["Anexe o contrato bancário em PDF para cadastrar o lead."];
        else if (_contracts.Any(file => !IsPdf(file, MaximumBankContractBytes)))
            errors["contract"] = ["Selecione um contrato em PDF de até 25 MB."];

        if (_tooManyStatements)
            errors["statement"] = ["Selecione até nove anexos complementares."];
        else if (_statements.Any(file => !IsPdf(file, MaximumPdfBytes)))
            errors["statement"] = ["Selecione extratos em PDF de até 10 MB cada."];
        if (_tooManyOtherDocuments)
            errors["other"] = ["Selecione até nove anexos complementares."];
        else if (_otherDocuments.Any(file => !IsPdf(file, MaximumPdfBytes)))
            errors["other"] = ["Selecione documentos em PDF de até 10 MB cada."];
        if (_contracts.Count + _statements.Count + _otherDocuments.Count > 10 ||
            _contracts.Sum(file => file.Size) + _statements.Sum(file => file.Size) + _otherDocuments.Sum(file => file.Size) > MaximumTotalBytes)
            errors["other"] = ["Envie até dez arquivos, com até 47 MB no total."];

        _serverErrors = errors;
        return errors.Count == 0;
    }

    private static bool IsPdf(IBrowserFile file, long maximum) =>
        file.Size > 0 && file.Size <= maximum &&
        (string.Equals(file.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
          || Path.GetExtension(file.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase));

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
