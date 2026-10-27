using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Justina.Partner.Client.Features.Leads;

public partial class PartnerLeadPage : ComponentBase
{
    internal const long MaximumPdfBytes = 10 * 1024 * 1024;

    [Inject] private HttpClient Http { get; set; } = null!;
    private PartnerLeadApiClient Api => _api ??= new PartnerLeadApiClient(Http);
    private PartnerLeadApiClient? _api;

    private LeadInput _model = new();
    private EditContext _editContext = null!;
    private IBrowserFile? _selectedPdf;
    private PartnerLeadCreated? _createdLead;
    private bool _busy;
    private bool _leadCreated;
    private bool _pdfUploaded;
    private bool _messageIsError;
    private string? _message;
    private string? _uploadIdempotencyKey;
    private bool _canReplacePdf;
    private IReadOnlyDictionary<string, string[]> _serverErrors = new Dictionary<string, string[]>();

    protected override void OnInitialized()
    {
        _editContext = new EditContext(_model);
    }

    private static readonly string[] FutureStages = ["Reunião solicitada", "Reunião agendada", "Reunião concluída", "Contrato fechado"];
    private bool _showClients;
    private void ShowLeads() => _showClients = false;
    private void ShowClients() => _showClients = true;
    private bool _showForm;
    private bool _loadingList = true;
    private string? _listError;
    private string _search = string.Empty;
    private int _page = 1;
    private int _totalCount;
    private const int PageSize = 10;
    private IReadOnlyList<PartnerAttendanceDetail> _leads = [];
    private int TotalPages => Math.Max(1, (int)Math.Ceiling((double)_totalCount / PageSize));
    private IEnumerable<PartnerAttendanceDetail> FilteredLeads => _leads.Where(lead =>
        string.IsNullOrWhiteSpace(_search) || lead.Lead.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
        || lead.Lead.Contact.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
        || lead.Lead.Email.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase));

    protected override async Task OnInitializedAsync() => await LoadListAsync();

    private async Task LoadListAsync()
    {
        _loadingList = true;
        _listError = null;
        try
        {
            var page = await Api.ListAsync(_page, PageSize, CancellationToken.None);
            if (!page.IsSuccess || page.Value is null)
            {
                _listError = page.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                    ? "Sua sessão não tem autorização para consultar leads. Fale com o administrador."
                    : "Não foi possível carregar os leads. Tente novamente.";
                return;
            }
            _totalCount = page.Value.TotalCount;
            var details = await Task.WhenAll(page.Value.Items.Select(item => Api.GetAsync(item.Id, CancellationToken.None)));
            if (details.Any(item => !item.IsSuccess || item.Value is null))
            {
                _listError = "Não foi possível carregar os dados dos contatos. Tente novamente.";
                return;
            }
            _leads = details.Select(item => item.Value!).ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _listError = "Não foi possível carregar os leads. Verifique sua conexão e tente novamente.";
        }
        finally { _loadingList = false; }
    }

    private Task ReloadListAsync() => LoadListAsync();
    private async Task PreviousPageAsync() { if (_page > 1) { _page--; _search = string.Empty; await LoadListAsync(); } }
    private async Task NextPageAsync() { if (_page < TotalPages) { _page++; _search = string.Empty; await LoadListAsync(); } }
    private void OpenForm()
    {
        _model = new LeadInput();
        _editContext = new EditContext(_model);
        _selectedPdf = null;
        _createdLead = null;
        _leadCreated = _pdfUploaded = _canReplacePdf = _messageIsError = false;
        _message = _uploadIdempotencyKey = null;
        _serverErrors = new Dictionary<string, string[]>();
        _showForm = true;
    }
    private async Task ReturnToListAsync()
    {
        _showForm = false;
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

        _busy = true;
        try
        {
            var result = await Api.CreateAsync(
                new PartnerLeadRequest(_model.Name.Trim(), _model.Contact.Trim(), _model.Email.Trim(), _model.Reason.Trim(), _model.Source, _model.PartyKind),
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
        if (_selectedPdf.Size <= 0 || _selectedPdf.Size > MaximumPdfBytes)
        {
            _selectedPdf = null;
            _canReplacePdf = _leadCreated;
            _serverErrors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["file"] = [$"Selecione um PDF de até {MaximumPdfBytes / 1024 / 1024} MB."]
            };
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
            CancellationToken.None);
        if (result.IsSuccess)
        {
            _pdfUploaded = true;
            _canReplacePdf = false;
            _uploadIdempotencyKey = null;
            _message = "Lead cadastrado e PDF inicial enviado com segurança.";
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

    private string? FieldError(string field) =>
        _serverErrors.TryGetValue(field, out var errors) ? string.Join(" ", errors) : null;

    private string NoticeClass => _messageIsError
        ? "partner-lead__notice partner-lead__notice--error"
        : "partner-lead__notice partner-lead__notice--success";

    private string NoticeRole => _messageIsError ? "alert" : "status";

    private sealed class LeadInput
    {
        public string Source { get; set; } = "unspecified";
        public string PartyKind { get; set; } = "unknown";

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
    }
}
