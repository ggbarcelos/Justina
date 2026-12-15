using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class ContractExtractionPage : ComponentBase, IDisposable
{
    [Parameter] public Guid AttendanceId { get; set; }
    [Parameter] public Guid? DocumentId { get; set; }
    [Inject] private HttpClient Http { get; set; } = default!;

    private static readonly FieldGroup[] Groups =
    [
        new("identificacao", "Identificação do contrato",
        [
            new("institution", "Instituição financeira"),
            new("borrower", "Mutuário"),
            new("contract_number", "Número do contrato"),
            new("operation_title", "Título da operação"),
            new("issue_date", "Data de emissão"),
            new("purpose", "Finalidade da operação"),
            new("funding_source", "Origem dos recursos")
        ]),
        new("condicoes", "Condições financeiras",
        [
            new("contract_amount", "Valor contratado"),
            new("current_balance", "Saldo devedor vigente"),
            new("contract_interest", "Taxa de juros contratada"),
            new("contract_interest_period", "Periodicidade da taxa de juros", IsOptional: true),
            new("interest_regime", "Regime dos juros", IsOptional: true),
            new("variable_index", "Indexador variável"),
            new("bacen_interest", "Taxa BACEN informada no contrato"),
            new("payment_term", "Prazo de pagamento")
        ]),
        new("garantias", "Garantias e avalistas",
        [
            new("collateral", "Garantias"),
            new("guarantor", "Avalistas (nome completo, CPF ou CNPJ)")
        ]),
        new("evidencias", "Dados internos para o parecer (fora da planilha)",
        [
            new("default_interest", "Juros moratórios e periodicidade", IsOptional: true),
            new("late_penalty", "Multa por atraso", IsOptional: true),
            new("acceleration", "Vencimento antecipado", IsOptional: true),
            new("security_type", "Tipo de garantia", IsOptional: true),
            new("secured_assets", "Descrição dos bens em garantia", IsOptional: true),
            new("security_value", "Valor dos bens em garantia", IsOptional: true),
            new("rural_credit", "Enquadramento no crédito rural", IsOptional: true),
            new("extension_terms", "Cláusulas de prorrogação e renegociação", IsOptional: true),
            new("prior_restructuring", "Histórico de renegociações", IsOptional: true)
        ]),
        new("encaminhamentos", "Encaminhamentos e observações",
        [
            new("renegotiation", "Renegociação administrativa", true),
            new("mcr_extension", "Alongamento pelo MCR", true),
            new("judicial_defense", "Defesa judicial", true),
            new("revision_action", "Ação revisional", true),
            new("notes", "Observações", true)
        ])
    ];

    [Inject] private NavigationManager Navigation { get; set; } = default!;
    private int CurrentIndex => Array.FindIndex(_contracts, c => c.DocumentId == _document?.DocumentId);
    private int CompletedCount => _contracts.Count(c => c.ReviewCompleted);
    private bool _consolidating;
    private bool _savedWorkbook;
    private string? _workbookError;

    private void NavigateToContract(int index)
    {
        if (_editingKey is null && !_consolidating && !_completing && index >= 0 && index < _contracts.Length)
            Navigation.NavigateTo(Url(AttendanceId, _contracts[index].DocumentId));
    }

    private async Task ConsolidateAsync()
    {
        if (_request is null || _consolidating || CompletedCount != _contracts.Length) return;
        var token = _request.Token;
        _consolidating = true;
        _workbookError = null;
        try
        {
            var result = await _api.ConsolidateAsync(AttendanceId, token);
            if (token.IsCancellationRequested) return;
            _savedWorkbook = result.IsSuccess;
            if (!result.IsSuccess)
                _workbookError = result.StatusCode == HttpStatusCode.Conflict
                    ? "Ainda há revisões ou extratos em processamento. Atualize a conferência."
                    : "Não foi possível salvar a planilha. Tente novamente.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested) _workbookError = "Falha ao consolidar. Tente novamente.";
        }
        finally
        {
            if (!token.IsCancellationRequested) _consolidating = false;
        }
    }

    private InternalLeadApiClient _api = default!;
    private CancellationTokenSource? _request;
    private AttendanceDocument? _document;
    private AttendanceDocument[] _contracts = [];
    private AttendanceContractExtraction? _extraction;
    private IReadOnlyDictionary<string, AttendanceContractField> _originals = new Dictionary<string, AttendanceContractField>();
    private IReadOnlyDictionary<string, ContractReviewField> _corrections = new Dictionary<string, ContractReviewField>();
    private readonly HashSet<AttendanceContractField> _selectedCandidates = [];
    private string? _leadName;
    private string? _error;
    private bool _loading = true;
    private bool _saving;
    private bool _completing;
    private bool _confirmPending;
    private ElementReference _contractNavigation;
    private bool _focusNavigation;

    private static string ReviewHint(string key) => key switch
    {
        "variable_index" => "Informe o índice com fonte ou confirme “Sem indexador” com fonte para taxa fixa. Confira se o regime e o índice são compatíveis.",
        "contract_amount" => "Informe um valor positivo, como R$ 25.000,00, e a fonte.",
        "contract_interest" => "Informe a taxa com o símbolo % e a fonte.",
        "contract_interest_period" => "Informe a periodicidade, como “ao mês” ou “ao ano”, e a fonte.",
        _ => "Confirme o valor e indique a página ou cláusula do contrato."
    };

    private string? _completionError;

    private async Task CompleteReviewAsync()
    {
        if (_completing || _saving || _suggesting || _editingKey is not null ||
            _document is not { } document || _request is null ||
            _extraction is not { CanEdit: true, Review: { Analysis: not null } review } extraction)
            return;
        if (!review.Analysis!.Complete && !_confirmPending) return;
        var token = _request.Token;
        _completing = true;
        _completionError = null;
        try
        {
            var response = await _api.CompleteContractReviewAsync(AttendanceId, document.DocumentId, review.Revision, _confirmPending, token);
            if (token.IsCancellationRequested) return;
            if (!response.IsSuccess || response.Value is null)
            {
                _completionError = "Não foi possível concluir. Atualize a conferência e verifique os campos essenciais.";
                return;
            }

            _extraction = extraction with { Review = response.Value, CanEdit = false };
            _contracts[CurrentIndex] = document with { ReviewCompleted = true, ContractNumber = FieldValue("contract_number") };
            _saveMessage = null;
            await UpdateOpinionAsync(generate: true);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested)
                _completionError = "Não foi possível confirmar a revisão. Tente novamente.";
        }
        finally
        {
            if (!token.IsCancellationRequested) _completing = false;
        }
    }

    private bool _retrying;
    private string? _retryMessage;
    private string? _editingKey;
    private string? _draftValue;
    private string? _draftSource;
    private string? _saveMessage;
    private string? _saveError;
    private string? _suggestionKey;
    private string? _suggestionMessage;
    private bool _suggesting;
    private ElementReference _valueInput;
    private bool _focusEditor;
    private int PendingCount => Groups.SelectMany(group => group.Fields)
        .Count(definition => !definition.IsOptional && !definition.IsHumanDecision && FieldValue(definition.Key) is null);
    private int FilledCount => Groups.SelectMany(group => group.Fields)
        .Count(definition => !definition.IsOptional && !definition.IsHumanDecision && FieldValue(definition.Key) is not null);
    private bool SourceRequired => Groups.First(group => group.Anchor == "evidencias").Fields.Any(definition => definition.Key == _editingKey) || _editingKey is "institution" or "borrower" or "contract_number" or
        "contract_amount" or "contract_interest" or "contract_interest_period" or "variable_index" or "interest_regime";

    private static string FieldLabel(string key) => Groups.SelectMany(group => group.Fields)
        .FirstOrDefault(field => field.Key == key)?.Label ?? key;

    private static string SourcePercentage(int count, int total) => total > 0
        ? $"{(int)Math.Round(100m * count / total, MidpointRounding.AwayFromZero)}%"
        : "—";

    private static string FormatFieldCount(int count) => count == 1 ? "1 campo" : $"{count} campos";

    private static string SourceLabels(IReadOnlyList<string> sources) => string.Join(" · ", sources.Select(source => source switch
    {
        "pdf_text" => "Texto do PDF",
        "ocr" => "OCR",
        "ai" => "proposta da IA aceita",
        _ => null
    }).Where(label => label is not null));

    internal static string Url(Guid attendanceId, Guid? documentId = null) => documentId is Guid id
        ? $"/attendances/{attendanceId:D}/documents/{id:D}/contract-extraction"
        : $"/attendances/{attendanceId:D}/contract-extraction";

    private string PdfUrl(int? page = null) => _document is { } document
        ? $"/api/v1/attendances/{AttendanceId:D}/documents/{document.DocumentId:D}/content" +
            (page is > 0 ? $"#page={page}" : "")
        : string.Empty;

    protected override void OnInitialized() => _api = new InternalLeadApiClient(Http);
    protected override Task OnParametersSetAsync() => LoadAsync();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusNavigation && _document is not null)
        {
            _focusNavigation = false;
            await _contractNavigation.FocusAsync();
        }
        if (!_focusEditor) return;
        _focusEditor = false;
        await _valueInput.FocusAsync();
    }

    private async Task LoadAsync()
    {
        Dispose();
        _request = new CancellationTokenSource();
        var token = _request.Token;
        var attendanceId = AttendanceId;
        var documentId = DocumentId;
        _confirmPending = _focusNavigation = _retrying = _consolidating = _savedWorkbook = false;
        _workbookError = null;
        _document = null;
        _extraction = null;
        _leadName = _error = _saveMessage = _saveError = _editingKey = null;
        _selectedCandidates.Clear();
        _suggestionKey = _suggestionMessage = null;
        _suggesting = false;
        _loading = true;
        _saving = _completing = _opinionBusy = false;
        _opinionMessage = null;
        _opinion = EmptyOpinion();
        _completionError = null;
        try
        {
            var attendanceTask = _api.GetAttendanceAsync(attendanceId, token);
            var documentsTask = _api.GetDocumentsAsync(attendanceId, token, review: true);
            await Task.WhenAll(attendanceTask, documentsTask);
            token.ThrowIfCancellationRequested();
            var attendance = await attendanceTask;
            var documents = await documentsTask;
            if (!attendance.IsSuccess || attendance.Value is null)
            {
                _error = attendance.UserMessage;
                return;
            }
            _leadName = attendance.Value.Lead.Name;
            if (!documents.IsSuccess || documents.Value is null)
            {
                _error = documents.UserMessage;
                return;
            }

            var contract = documents.Value.Where(item => item.IsBankContract &&
                    (documentId is null || item.DocumentId == documentId))
                .OrderByDescending(item => item.UploadedAt).ThenByDescending(item => item.DocumentId).FirstOrDefault();
            if (contract is null)
            {
                if (documentId.HasValue) _error = "Este contrato não está disponível neste atendimento.";
                return;
            }

            var response = await _api.GetContractExtractionAsync(attendanceId, contract.DocumentId, token);
            token.ThrowIfCancellationRequested();
            if (!response.IsSuccess || response.Value is null)
            {
                _error = response.UserMessage;
                return;
            }

            _contracts = documents.Value.Where(item => item.IsBankContract).ToArray();
            _savedWorkbook = contract.WorkbookAvailable;
            _document = contract;
            _extraction = response.Value;
            _originals = response.Value.Fields?.Extracted.ToDictionary(item => item.Key) ?? [];
            ReadCorrections(response.Value.Review);
            var saved = _corrections.GetValueOrDefault("opinion_approved") ?? _corrections.GetValueOrDefault("opinion_draft");
            if (saved?.Value is { } json)
                _opinion = JsonSerializer.Deserialize<Dictionary<string, AnswerItem>>(json) ?? EmptyOpinion();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested) _error = "Não foi possível carregar a extração. Tente novamente.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (!token.IsCancellationRequested) _loading = false;
        }
    }

    private string? FieldValue(string key)
    {
        if (_corrections.TryGetValue(key, out var correction)) return correction.Value;
        var value = _originals.GetValueOrDefault(key)?.Value;
        var period = _corrections.TryGetValue("contract_interest_period", out var reviewedPeriod)
            ? reviewedPeriod.Value : _originals.GetValueOrDefault("contract_interest_period")?.Value;
        return key == "contract_interest" && value is not null && !string.IsNullOrWhiteSpace(period) &&
            !value.Contains(period, StringComparison.OrdinalIgnoreCase) ? $"{value} {period}" : value;
    }

    private string? PendingReason(string key) => _extraction?.Fields?.PendingReasons?.GetValueOrDefault(key) switch
    {
        "absent" => "Não encontrado no texto analisado.",
        "unreadable" => "Trecho ilegível; confira o contrato.",
        "ambiguous" => "Informação ambígua; confira o contrato.",
        "conflicting" => "Há valores divergentes; confira o contrato.",
        "evidence_invalid" => "A evidência apresentada pela IA não pôde ser confirmada no texto da página.",
        _ => null
    };

    private void Edit(FieldDefinition field)
    {
        _saveMessage = _saveError = null;
        _editingKey = field.Key;
        _focusEditor = true;
        _draftValue = FieldValue(field.Key);
        _draftSource = _corrections.GetValueOrDefault(field.Key)?.Source;
    }

    private void SetCandidateSelection(AttendanceContractField candidate, bool selected)
    {
        if (selected)
            _selectedCandidates.Add(candidate);
        else
            _selectedCandidates.Remove(candidate);
        if (_suggestionKey == candidate.Key) _suggestionKey = _suggestionMessage = null;
    }

    private void UseSelectedCandidates(FieldDefinition field, IReadOnlyList<AttendanceContractField> candidates)
    {
        if (_extraction is not { CanEdit: true } || _saving || _suggesting ||
            (_editingKey is not null && _editingKey != field.Key))
            return;

        var selected = candidates.Where(_selectedCandidates.Contains).ToArray();
        if (selected.Length == 0) return;

        Edit(field);
        _suggestionKey = _suggestionMessage = null;
        _draftValue = string.Join("\n", selected.Select(candidate => candidate.Value).Distinct());
        var pages = selected.Select(candidate => candidate.Page).Distinct().Order().ToArray();
        _draftSource = pages.Length == 1
            ? $"Contrato · página {pages[0]}"
            : $"Contrato · páginas {string.Join(", ", pages)}";
    }

    private async Task SuggestAsync(FieldDefinition field, IReadOnlyList<AttendanceContractField> candidates)
    {
        if (_extraction is not { CanEdit: true } extraction || _document is not { } document || _request is null ||
            _saving || _suggesting || (_editingKey is not null && _editingKey != field.Key))
            return;

        var selected = Enumerable.Range(0, candidates.Count)
            .Where(index => _selectedCandidates.Contains(candidates[index])).ToArray();
        if (selected.Length == 0) return;

        var token = _request.Token;
        _suggestionKey = field.Key;
        _suggestionMessage = null;
        _suggesting = true;
        try
        {
            var response = await _api.SuggestContractReviewFieldAsync(AttendanceId, document.DocumentId,
                new(Guid.NewGuid(), extraction.Review?.Revision ?? 0, field.Key, selected), token);
            if (token.IsCancellationRequested) return;

            if (!response.IsSuccess)
            {
                _suggestionMessage = (response.StatusCode, response.ErrorCode) switch
                {
                    (HttpStatusCode.ServiceUnavailable, "review_ai_key_missing") =>
                        "Falta configurar a chave do OpenRouter no servidor. Você pode usar o texto selecionado.",
                    (HttpStatusCode.ServiceUnavailable, "review_ai_model_missing") =>
                        "Falta configurar a revisão de propostas no OpenRouter da Justina. Você pode usar o texto selecionado.",
                    (HttpStatusCode.Conflict, _) => "Atualize a conferência antes de pedir uma nova análise.",
                    (HttpStatusCode.Forbidden, _) => "A análise com IA não está autorizada para este contrato.",
                    (HttpStatusCode.BadRequest, _) => "Selecione menos propostas e tente novamente.",
                    _ => "A análise com IA está indisponível. Você pode usar o texto selecionado."
                };
                return;
            }
            if (response.Value?.Suggestion is not { } suggestion)
            {
                _suggestionMessage = "Os trechos não sustentam uma sugestão segura. Confira as páginas do contrato.";
                return;
            }

            Edit(field);
            _draftValue = suggestion.Value;
            _draftSource = suggestion.Source;
            _suggestionMessage = "Sugestão da IA carregada. Confira o texto e a fonte antes de salvar.";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested)
                _suggestionMessage = "Não foi possível analisar com IA. Você pode usar o texto selecionado.";
        }
        finally
        {
            if (!token.IsCancellationRequested) _suggesting = false;
        }
    }

    private void CancelEdit()
    {
        _selectedCandidates.RemoveWhere(candidate => candidate.Key == _editingKey);
        _suggestionKey = _suggestionMessage = null;
        _editingKey = _saveError = null;
    }

    private async Task RetryAsync()
    {
        if (_document is null || _request is null || _retrying) return;
        _retrying = true;
        _retryMessage = null;
        try
        {
            var response = await _api.RetryContractExtractionAsync(AttendanceId, _document.DocumentId, _request.Token);
            if (!response.IsSuccess)
            {
                _retryMessage = response.StatusCode == HttpStatusCode.Conflict
                    ? "Não foi possível reenviar este contrato. Atualize a página e confira a situação."
                    : response.UserMessage;
                return;
            }
            await LoadAsync();
            _retryMessage = "Contrato enviado novamente para extração.";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            _retryMessage = "Não foi possível reenviar o contrato. Tente novamente.";
        }
        finally { _retrying = false; }
    }

    private async Task SaveAsync()
    {
        if (_editingKey is not { } key || _document is not { } document ||
            _extraction is not { CanEdit: true } extraction || _request is null || _saving || _suggesting)
            return;

        var token = _request.Token;
        _saveError = null;
        if (_draftValue is { Length: > 4000 })
        {
            _saveError = "Use até 4.000 caracteres no valor revisado.";
            return;
        }
        if (_draftSource is { Length: > 500 })
        {
            _saveError = "Use até 500 caracteres na fonte ou observação.";
            return;
        }
        _saving = true;
        try
        {
            var response = await _api.SaveContractReviewFieldAsync(AttendanceId, document.DocumentId,
                new(extraction.Review?.Revision ?? 0, key, _draftValue, _draftSource), token);
            if (token.IsCancellationRequested) return;
            if (!response.IsSuccess || response.Value is null)
            {
                _saveError = response.StatusCode == HttpStatusCode.Conflict
                    ? "A revisão mudou. Atualize os dados para conferir a versão mais recente."
                    : response.UserMessage;
                return;
            }

            _confirmPending = false;
            _extraction = extraction with { Review = response.Value };
            ReadCorrections(response.Value);
            _selectedCandidates.RemoveWhere(candidate => candidate.Key == key);
            _suggestionKey = _suggestionMessage = null;
            _editingKey = null;
            _saveMessage = "Campo salvo na revisão.";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested) _saveError = "Não foi possível salvar o campo. Tente novamente.";
        }
        finally
        {
            if (!token.IsCancellationRequested) _saving = false;
        }
    }

    private void ReadCorrections(ContractReview? review) =>
        _corrections = review?.Fields.ToDictionary(item => item.Key) ?? new Dictionary<string, ContractReviewField>();

    public void Dispose()
    {
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
    }

    private sealed record FieldDefinition(string Key, string Label, bool IsHumanDecision = false, bool IsOptional = false);
    private sealed record FieldGroup(string Anchor, string Title, IReadOnlyList<FieldDefinition> Fields);
}
