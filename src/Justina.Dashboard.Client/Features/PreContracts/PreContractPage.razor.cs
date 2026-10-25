using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.PreContracts;

public partial class PreContractPage : ComponentBase, IAsyncDisposable
{
    [Parameter] public Guid AttendanceId { get; set; }
    [Parameter] public int MinuteVersion { get; set; }
    [Inject] private HttpClient Http { get; set; } = default!;

    private PreContractApiClient _api = default!;
    private CancellationTokenSource? _pollCancellation;
    private PreContractReviewResponse? _review;
    private string _selectedChoice = string.Empty;
    private string _selectionReason = string.Empty;
    private string? _loadError;
    private string? _statusRefreshError;
    private string? _message;
    private string? _choiceError;
    private bool _isLoading = true;
    private bool _isSubmitting;
    private bool _isError;
    private bool _conflict;
    private bool _resumeOutcomeUnknown;

    private bool IsUnknown => _review is not null
        && (string.Equals(_review.OperationState, "unknown", StringComparison.Ordinal)
            || string.Equals(_review.PendingReasonCode, "precontract.transport_outcome_unknown", StringComparison.Ordinal));

    private bool NeedsTemplateChoice => _review?.PendingReasonCode == "precontract.template_ambiguous";
    private bool IsCommandLocked => _isSubmitting || _conflict || _resumeOutcomeUnknown || IsUnknown;
    private bool CanResume => _review is { State: "pending", OperationState: "pending", OperationRevision: > 0 }
        && !NeedsTemplateChoice && !IsUnknown;
    private bool CanSubmitChoice => !IsCommandLocked
        && _review is { State: "pending", OperationState: "pending", OperationRevision: > 0 }
        && _review.Choices.Count > 1
        && TryResolveChoice(_selectedChoice, out _, out _)
        && !string.IsNullOrWhiteSpace(_selectionReason)
        && _selectionReason.Trim().Length <= 256;

    private string MinutesUrl => $"/attendances/{AttendanceId:D}/minutes";

    private string StateLabel => IsUnknown
        ? "Resultado externo incerto"
        : _review?.State switch
        {
            "generated" => "Gerado",
            "processing" => "Em processamento",
            "pending" => "Pendente",
            "not_requested" => "Não solicitado",
            _ => "Estado indisponível"
        };

    private string StateClass => IsUnknown
        ? "pre-contract__summary-state--unknown"
        : _review?.State switch
        {
            "generated" => "pre-contract__summary-state--generated",
            "processing" => "pre-contract__summary-state--processing",
            "pending" => "pre-contract__summary-state--pending",
            _ => "pre-contract__summary-state--neutral"
        };

    private string MessageClass => _isError
        ? "pre-contract__notice--error"
        : "pre-contract__notice--success";

    private string PendingHeading => _review?.OperationState switch
    {
        "processing" => "Geração em andamento",
        _ when NeedsTemplateChoice => "Escolha de modelo necessária",
        _ => "Geração aguardando condições"
    };

    private string PendingDescription => _review?.PendingReasonCode switch
    {
        "precontract.fields_unconfirmed" => "Há campos da ata sem confirmação. A ata continua confirmada, mas a geração espera dados que possam ser usados.",
        "precontract.fields_missing" => "Há informação necessária ausente na ata. Revise a versão confirmada e trate a pendência antes de qualquer nova tentativa.",
        "precontract.fields_ambiguous" => "Há campos com nomes ambíguos. A operação continua pendente até a ata fornecer uma entrada sem duplicidade.",
        "precontract.service_type_unavailable" => "A ata não contém um par único de serviço e tipo que permita verificar os modelos elegíveis.",
        "precontract.service_type_ambiguous" => "Serviço ou tipo aparecem mais de uma vez. A ata permanece confirmada e a operação aguarda revisão.",
        "precontract.compatibility_unapproved" or "precontract.compatibility_unavailable" => "A compatibilidade do modelo não está aprovada ou disponível. A geração permanece bloqueada enquanto essa verificação não passar.",
        "precontract.template_unavailable" => "Não há um modelo ativo e aprovado para os dados confirmados desta ata.",
        "precontract.template_ambiguous" => "A API retornou mais de um modelo ativo e aprovado. Selecione uma das opções e registre o motivo para retomar a mesma operação.",
        "precontract.template_selection_unavailable" => "A seleção anterior não está mais ativa ou aprovada. Atualize o estado para ver se ainda existem opções elegíveis.",
        "precontract.permission_denied" => "A permissão para gerar o pré-contrato não está disponível. A confirmação da ata permanece válida.",
        "precontract.transport_failed" => "O transporte de geração falhou. Consulte a operação antes de tentar retomá-la.",
        "precontract.transport_response_invalid" => "O serviço não retornou um resultado válido. A operação permanece pendente.",
        "precontract.transport_outcome_unknown" => "O resultado do envio ao serviço não foi confirmado. A operação não será reenviada.",
        _ when _review?.OperationState == "processing" => "A solicitação foi encaminhada ao servidor. O estado será atualizado enquanto esta tela estiver aberta.",
        _ => "A solicitação está vinculada à operação durável da ata e aguarda uma condição de processamento."
    };

    protected override async Task OnParametersSetAsync()
    {
        _pollCancellation?.Cancel();
        _pollCancellation?.Dispose();
        _pollCancellation = new CancellationTokenSource();
        var token = _pollCancellation.Token;
        _api = new PreContractApiClient(Http);

        await LoadStatusAsync(token, initial: true);
        if (ShouldPoll)
        {
            _ = PollStatusAsync(token);
        }
    }

    private bool ShouldPoll => _review is not null
        && !IsUnknown
        && _review.State is "pending" or "processing"
        && _review.OperationState is "pending" or "processing";

    private Task ReloadAsync() => LoadStatusAsync(
        _pollCancellation?.Token ?? CancellationToken.None,
        initial: false);

    private async Task LoadStatusAsync(CancellationToken cancellationToken, bool initial)
    {
        if (MinuteVersion <= 0 || AttendanceId == Guid.Empty)
        {
            _loadError = "A rota precisa de um identificador de atendimento e uma versão confirmada da ata.";
            _isLoading = false;
            return;
        }

        if (initial)
        {
            _isLoading = true;
            _loadError = null;
        }

        try
        {
            var result = await _api.GetStatusAsync(AttendanceId, MinuteVersion, cancellationToken);
            if (result.StatusCode != HttpStatusCode.OK || result.Value is null)
            {
                _loadError = result.UserMessage;
                _statusRefreshError = null;
                if (initial)
                {
                    _review = null;
                }

                return;
            }

            _review = result.Value;
            _loadError = null;
            _statusRefreshError = null;
            _conflict = false;
            _resumeOutcomeUnknown = false;
            _selectedChoice = string.Empty;
            _choiceError = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Route changes and disposal cancel the pending status request.
        }
        catch (HttpRequestException)
        {
            const string message = "Não foi possível consultar a operação. O servidor não confirmou uma mudança de estado.";
            if (initial)
            {
                _loadError = message;
            }
            else
            {
                _statusRefreshError = message;
            }
        }
        catch (TaskCanceledException)
        {
            const string message = "A consulta demorou mais que o esperado. O estado da operação ainda não foi confirmado.";
            if (initial)
            {
                _loadError = message;
            }
            else
            {
                _statusRefreshError = message;
            }
        }
        finally
        {
            if (initial)
            {
                _isLoading = false;
            }
        }
    }

    private async Task PollStatusAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!ShouldPoll)
                {
                    return;
                }

                await InvokeAsync(async () =>
                {
                    await LoadStatusAsync(cancellationToken, initial: false);
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        StateHasChanged();
                    }
                });
                if (!ShouldPoll)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Polling belongs to this route instance and stops on navigation or disposal.
        }
        catch (ObjectDisposedException)
        {
            // Navigation may dispose the component while a tick is waking.
        }
    }

    private async Task ResumeSameOperationAsync()
    {
        if (!CanResume || _review?.OperationRevision is not long revision)
        {
            return;
        }

        await SubmitResumeAsync(new PreContractResumeRequest(
            MinuteVersion,
            revision,
            SelectedTemplateId: null,
            SelectedTemplateVersion: null,
            SelectionReason: null));
    }

    private async Task ResumeWithChoiceAsync()
    {
        _choiceError = null;
        if (_review?.OperationRevision is not long revision
            || !TryResolveChoice(_selectedChoice, out var templateId, out var templateVersion)
            || string.IsNullOrWhiteSpace(_selectionReason)
            || _selectionReason.Trim().Length > 256)
        {
            _choiceError = "Selecione uma opção retornada pela API e informe um motivo de até 256 caracteres.";
            return;
        }

        await SubmitResumeAsync(new PreContractResumeRequest(
            MinuteVersion,
            revision,
            templateId,
            templateVersion,
            _selectionReason.Trim()));
    }

    private async Task SubmitResumeAsync(PreContractResumeRequest request)
    {
        if (IsCommandLocked || _review is null)
        {
            return;
        }

        _isSubmitting = true;
        _isError = false;
        _message = null;
        try
        {
            var result = await _api.ResumeAsync(
                AttendanceId,
                request,
                $"t050-precontract-resume-{Guid.NewGuid():N}",
                _pollCancellation?.Token ?? CancellationToken.None);
            if (result.StatusCode == HttpStatusCode.Conflict)
            {
                _conflict = true;
                _isError = true;
                _message = "O servidor respondeu 409: a revisão desta operação mudou ou a escolha deixou de ser elegível. Nenhuma nova operação foi criada; recarregue o estado antes de continuar.";
                return;
            }

            if (result.StatusCode is not (HttpStatusCode.Accepted or HttpStatusCode.OK))
            {
                _isError = true;
                _message = result.UserMessage ?? "A retomada não foi aceita pelo servidor.";
                return;
            }

            _message = result.Value?.State == "generated"
                ? "A operação retornou uma versão gerada."
                : "A mesma operação foi retomada. O estado será atualizado automaticamente.";
            await LoadStatusAsync(_pollCancellation?.Token ?? CancellationToken.None, initial: false);
        }
        catch (OperationCanceledException) when (_pollCancellation?.IsCancellationRequested == true)
        {
            // A route was changed or left while the request was pending.
        }
        catch (HttpRequestException)
        {
            _resumeOutcomeUnknown = true;
            _isError = true;
            _message = "A resposta da retomada não chegou. A operação pode ter recebido o comando; nenhum novo envio será feito. Recarregue o estado antes de continuar.";
        }
        catch (TaskCanceledException)
        {
            _resumeOutcomeUnknown = true;
            _isError = true;
            _message = "O resultado da retomada não foi recebido. Nenhum novo envio será feito. Recarregue o estado do servidor.";
        }
        finally
        {
            _isSubmitting = false;
        }
    }

    private static string ChoiceValue(PreContractTemplateChoice choice) =>
        $"{choice.TemplateId:D}|{choice.TemplateVersion.ToString(CultureInfo.InvariantCulture)}";

    private bool TryResolveChoice(string value, out Guid templateId, out int templateVersion)
    {
        templateId = Guid.Empty;
        templateVersion = 0;
        var parts = value.Split('|', 2);
        if (parts.Length != 2
            || !Guid.TryParse(parts[0], out var parsedTemplateId)
            || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var parsedTemplateVersion))
        {
            return false;
        }

        var isCurrentChoice = _review?.Choices.Any(choice =>
            choice.TemplateId == parsedTemplateId && choice.TemplateVersion == parsedTemplateVersion) == true;
        if (isCurrentChoice)
        {
            templateId = parsedTemplateId;
            templateVersion = parsedTemplateVersion;
        }

        return isCurrentChoice;
    }

    private static string GapReasonLabel(string reasonCode) => reasonCode switch
    {
        "missing" or "field_missing" => "Informação ausente na ata confirmada.",
        "unconfirmed" => "O campo não estava confirmado.",
        "not_applicable" => "O campo não se aplica a esta versão.",
        _ => "A versão gerada registra uma lacuna para este campo."
    };

    public ValueTask DisposeAsync()
    {
        if (_pollCancellation is not null)
        {
            _pollCancellation.Cancel();
            _pollCancellation.Dispose();
            _pollCancellation = null;
        }

        return ValueTask.CompletedTask;
    }
}
