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

    private readonly LeadInput _model = new();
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
                new PartnerLeadRequest(_model.Name.Trim(), _model.Contact.Trim(), _model.Email.Trim(), _model.Reason.Trim()),
                CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                ShowApiError(result.StatusCode, result.Errors, "Não foi possível registrar o atendimento. Confira os dados e tente novamente.");
                return;
            }

            _createdLead = result.Value;
            _leadCreated = true;
            _message = $"Atendimento {_createdLead.AttendanceId:D} registrado. A autoria foi associada à sua sessão da área parceira.";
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
            _message = "Atendimento registrado e PDF inicial enviado com segurança.";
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

    private string? FieldError(string field) =>
        _serverErrors.TryGetValue(field, out var errors) ? string.Join(" ", errors) : null;

    private string NoticeClass => _messageIsError
        ? "partner-lead__notice partner-lead__notice--error"
        : "partner-lead__notice partner-lead__notice--success";

    private string NoticeRole => _messageIsError ? "alert" : "status";

    private sealed class LeadInput
    {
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
