using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class InternalLeadPage : ComponentBase
{
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private HttpClient Http { get; set; } = default!;

    private InternalLeadApiClient _api = default!;
    private IReadOnlyList<LeadPartnerOption>? _partners;
    private IReadOnlyList<string> _serverErrors = Array.Empty<string>();
    private Guid? _attendanceId;
    private RegisterLeadResponse? _createdLead;
    private IBrowserFile? _initialPdf;
    private string _partnerIdInput = string.Empty;
    private string _selectedPartnerId = string.Empty;
    private string _name = string.Empty;
    private string _contact = string.Empty;
    private string _email = string.Empty;
    private string _source = "unspecified";
    private string _partyKind = string.Empty;
    private string _taxIdentifier = string.Empty;
    private string _legalName = string.Empty;
    private string _reason = string.Empty;
    private string? _partnerLoadMessage;
    private string? _pageError;
    private string? _pageMessage;
    private string? _uploadError;
    private string? _uploadIdempotencyKey;
    private bool _partnersLoading = true;
    private bool _isSubmitting;
    private bool _isUploading;
    private bool _pdfUploaded;
    private bool _canReplacePdf;

    private Guid? SelectedPartnerId => Guid.TryParse(
        string.IsNullOrWhiteSpace(_selectedPartnerId) ? _partnerIdInput : _selectedPartnerId,
        out var partnerId) && partnerId != Guid.Empty
            ? partnerId
            : null;

    protected override async Task OnInitializedAsync()
    {
        _api = new InternalLeadApiClient(Http);
        await LoadPartnersAsync();
    }

    private async Task LoadPartnersAsync()
    {
        _partnersLoading = true;
        _partnerLoadMessage = null;
        try
        {
            var result = await _api.GetActivePartnersAsync(CancellationToken.None);
            if (result.StatusCode == HttpStatusCode.Forbidden)
            {
                _partners = Array.Empty<LeadPartnerOption>();
                _partnerLoadMessage = "A lista de parceiros está disponível para administradores. Informe o ID de um parceiro permitido; o servidor validará o vínculo.";
            }
            else if (result.IsSuccess && result.Value is not null)
            {
                _partners = result.Value.Items;
                _partnerLoadMessage = result.Value.Items.Count == 0
                    ? "Nenhum parceiro ativo foi retornado. Confirme o ID do parceiro antes de registrar."
                    : result.Value.TotalCount > result.Value.Items.Count
                        ? "A lista mostra os primeiros 100 parceiros ativos. Use o ID do parceiro se ele não estiver listado."
                        : null;
            }
            else
            {
                _partners = Array.Empty<LeadPartnerOption>();
                _partnerLoadMessage = result.UserMessage;
            }
        }
        catch (HttpRequestException)
        {
            _partners = Array.Empty<LeadPartnerOption>();
            _partnerLoadMessage = "Não foi possível carregar parceiros. Informe o ID usado no cadastro interno ou tente carregar novamente.";
        }
        catch (TaskCanceledException)
        {
            _partners = Array.Empty<LeadPartnerOption>();
            _partnerLoadMessage = "A consulta de parceiros demorou mais que o esperado. Informe o ID ou tente carregar novamente.";
        }
        finally
        {
            _partnersLoading = false;
        }
    }

    private void SetPartnerId(ChangeEventArgs args)
    {
        _partnerIdInput = args.Value?.ToString() ?? string.Empty;
        _selectedPartnerId = string.Empty;
    }

    private void SetSelectedPartner(ChangeEventArgs args)
    {
        _selectedPartnerId = args.Value?.ToString() ?? string.Empty;
        _partnerIdInput = string.Empty;
    }

    private async Task RegisterAsync()
    {
        _pageError = null;
        _pageMessage = null;
        _serverErrors = Array.Empty<string>();
        var partnerId = SelectedPartnerId;
        if (partnerId is null)
        {
            _pageError = "Informe ou selecione um ID de parceiro válido antes de registrar.";
            return;
        }

        _isSubmitting = true;
        try
        {
            var result = await _api.RegisterAsync(
                new RegisterLeadRequest(partnerId, _name.Trim(), _contact.Trim(), _email.Trim(), _reason.Trim(), _source, _partyKind, _taxIdentifier.Trim(), _partyKind == "company" && !string.IsNullOrWhiteSpace(_legalName) ? _legalName.Trim() : null),
                CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                _pageError = result.UserMessage;
                _serverErrors = result.ValidationErrors;
                return;
            }

            _createdLead = result.Value;
            _attendanceId = result.Value.AttendanceId;
            _pageMessage = "Atendimento registrado. A autoria foi associada pelo servidor à sessão interna.";
            if (_initialPdf is not null)
            {
                await UploadPdfAsync();
            }
            if (_initialPdf is null || _pdfUploaded)
                Navigation.NavigateTo("/attendances");
        }
        catch (HttpRequestException)
        {
            _pageError = "Não foi possível confirmar o registro com o servidor. Recarregue a fila antes de tentar registrar novamente.";
        }
        catch (TaskCanceledException)
        {
            _pageError = "A resposta demorou mais que o esperado. Recarregue a fila para confirmar se o atendimento foi criado.";
        }
        finally
        {
            _isSubmitting = false;
        }
    }

    private async Task UploadPdfAsync()
    {
        if (_attendanceId is not Guid attendanceId || _initialPdf is null || _isUploading)
        {
            return;
        }

        _isUploading = true;
        _uploadError = null;
        _uploadIdempotencyKey ??= Guid.NewGuid().ToString("N");
        try
        {
            var result = await _api.UploadInitialPdfAsync(
                attendanceId,
                _initialPdf,
                _uploadIdempotencyKey,
                CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                _canReplacePdf = result.StatusCode == HttpStatusCode.BadRequest;
                _uploadError = result.ValidationErrors.Count == 0
                    ? result.UserMessage
                    : string.Join(" ", result.ValidationErrors);
                _pageError = "O atendimento foi criado, mas o servidor ainda não confirmou o PDF. Você pode tentar o envio novamente.";
                return;
            }

            _pdfUploaded = true;
            _canReplacePdf = false;
            _uploadError = null;
            _pageError = null;
            _pageMessage = "Atendimento e PDF inicial registrados no servidor.";
            if (!_isSubmitting) Navigation.NavigateTo("/attendances");
        }
        catch (HttpRequestException)
        {
            _uploadError = "O envio não foi confirmado. Tente novamente com o mesmo arquivo para reconciliar a operação.";
            _pageError = "O atendimento foi criado, mas o PDF continua pendente.";
        }
        catch (TaskCanceledException)
        {
            _uploadError = "O envio demorou mais que o esperado. Tente novamente com o mesmo arquivo.";
            _pageError = "O atendimento foi criado, mas o PDF continua pendente.";
        }
        finally
        {
            _isUploading = false;
        }
    }

    private void SelectPdf(InputFileChangeEventArgs args)
    {
        _initialPdf = args.File;
        _pdfUploaded = false;
        _canReplacePdf = false;
        _uploadError = null;
        _uploadIdempotencyKey = null;
    }

    private static string FormatFileSize(long size) => size < 1024 * 1024
        ? $"{size / 1024d:N0} KB"
        : $"{size / 1024d / 1024d:N1} MB";
}
