using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Minutes;

public partial class MinutesReview : ComponentBase
{
    [Parameter] public Guid AttendanceId { get; set; }
    [Inject] private HttpClient Http { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private MinutesReviewApiClient _api = default!;
    private MinutesReviewResponse? _review;
    private readonly List<MinuteFieldDraft> _fields = [];
    private readonly List<string> _validationErrors = [];
    private IReadOnlyList<FieldSnapshot> _savedSnapshot = Array.Empty<FieldSnapshot>();
    private string? _loadError;
    private string? _message;
    private bool _isLoading = true;
    private bool _isSaving;
    private bool _isConfirming;
    private bool _advanceToProposal;
    private bool _isError;
    private bool _writeConflict;
    private bool _saveOutcomeUnknown;
    private bool _confirmationOutcomeUnknown;

    private bool HasUnsavedChanges => !_fields
        .Select(item => new FieldSnapshot(item.Name, item.Value))
        .SequenceEqual(_savedSnapshot);

    private bool IsWriteLocked => _isSaving || _isConfirming || _writeConflict
        || _saveOutcomeUnknown || _confirmationOutcomeUnknown;

    private bool CanSave => !IsWriteLocked && !_isLoading && _fields.Count > 0;
    private bool CanConfirm => !IsWriteLocked && !_isLoading && _fields.Count > 0
        && (_review?.State != "confirmed" || HasUnsavedChanges);

    private string VersionLabel => _review is { HasMinutes: true, Version: > 0 } review
        ? $"Versão {review.Version}"
        : "Nova ata";

    private string VersionStateLabel => _review?.State switch
    {
        "confirmed" => "Confirmada",
        "draft" => "Rascunho",
        _ => "Sem versão salva"
    };

    private string VersionStateClass => _review?.State switch
    {
        "confirmed" => "minutes-review__summary-state--confirmed",
        "draft" => "minutes-review__summary-state--draft",
        _ => "minutes-review__summary-state--empty"
    };

    private string MessageClass => _isError
        ? "minutes-review__notice--error"
        : "minutes-review__notice--success";

    protected override async Task OnInitializedAsync()
    {
        _api = new MinutesReviewApiClient(Http);
        await LoadReviewAsync();
    }

    private Task ReloadAsync() => LoadReviewAsync();

    private async Task LoadReviewAsync()
    {
        _isLoading = true;
        _loadError = null;
        try
        {
            var result = await _api.GetReviewAsync(AttendanceId, CancellationToken.None);
            if (result.StatusCode != HttpStatusCode.OK || result.Value is null)
            {
                _review = null;
                _loadError = result.StatusCode == HttpStatusCode.NotFound
                    ? "Não foi possível abrir a revisão deste atendimento. Confirme o identificador e o acesso interno."
                    : "A ata salva não pôde ser carregada. Tente novamente.";
                return;
            }

            _review = result.Value;
            _fields.Clear();
            foreach (var field in _review.Fields)
            {
                _fields.Add(MinuteFieldDraft.From(field));
            }

            _savedSnapshot = SnapshotFields();
            _validationErrors.Clear();
            _message = null;
            _isError = false;
            _writeConflict = false;
            _saveOutcomeUnknown = false;
            _confirmationOutcomeUnknown = false;
        }
        catch (HttpRequestException)
        {
            _review = null;
            _loadError = "Não foi possível conectar para carregar a ata. Verifique sua conexão e tente novamente.";
        }
        catch (TaskCanceledException)
        {
            _review = null;
            _loadError = "O carregamento da ata demorou mais que o esperado. Tente novamente.";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void AddField()
    {
        if (IsWriteLocked)
        {
            return;
        }

        _fields.Add(new MinuteFieldDraft(Guid.NewGuid(), string.Empty, string.Empty));
        _validationErrors.Clear();
        _message = null;
    }

    private void RemoveField(Guid key)
    {
        if (IsWriteLocked)
        {
            return;
        }

        _fields.RemoveAll(field => field.Key == key);
        _validationErrors.Clear();
        _message = null;
    }

    private Task SaveDraftAsync() => SaveDraftCoreAsync(reportSuccess: true);

    private async Task<bool> SaveDraftCoreAsync(bool reportSuccess)
    {
        _validationErrors.Clear();
        if (!ValidateFields())
        {
            _isError = true;
            _message = "A ata não foi salva. Corrija os campos indicados.";
            return false;
        }

        if (_review is null)
        {
            _isError = true;
            _message = "Carregue a ata atual antes de salvar.";
            return false;
        }

        if (!HasUnsavedChanges)
        {
            return true;
        }

        _isSaving = true;
        _message = null;
        try
        {
            var result = await _api.SaveAsync(
                AttendanceId,
                _review.MeetingId,
                _review.Version,
                _fields.Select(field => new ManualMinuteFieldRequest(
                    field.Name.Trim(),
                    string.IsNullOrWhiteSpace(field.Value) ? null : field.Value)).ToArray(),
                CancellationToken.None);

            if (result.StatusCode == HttpStatusCode.Conflict)
            {
                _writeConflict = true;
                _isError = true;
                _message = "O servidor recusou a gravação porque a versão mudou. Suas alterações foram mantidas nesta tela; recarregue e revise a versão atual antes de continuar.";
                return false;
            }

            if (result.StatusCode != HttpStatusCode.OK)
            {
                _isError = true;
                _message = result.UserMessage ?? "A gravação não foi aceita pelo servidor.";
                return false;
            }

            if (!await LoadReviewAfterWriteAsync(confirmation: false))
            {
                return false;
            }

            if (reportSuccess && !_writeConflict && _review is not null)
            {
                _isError = false;
                _message = $"Rascunho da ata salvo na versão {_review.Version}.";
            }

            return !_writeConflict && _review is not null;
        }
        catch (HttpRequestException)
        {
            _saveOutcomeUnknown = true;
            _isError = true;
            _message = "A conexão caiu antes da gravação ser confirmada. O servidor pode ter salvo a versão; recarregue o estado antes de tentar novamente.";
            return false;
        }
        catch (TaskCanceledException)
        {
            _saveOutcomeUnknown = true;
            _isError = true;
            _message = "O resultado da gravação não foi confirmado. Recarregue o estado do servidor antes de tentar novamente.";
            return false;
        }
        finally
        {
            _isSaving = false;
        }
    }

    private async Task ConfirmAsync(bool advanceToProposal)
    {
        if (_review is null || IsWriteLocked)
        {
            return;
        }

        _advanceToProposal = advanceToProposal;
        _isConfirming = true;
        _isError = false;
        _message = null;
        try
        {
            if (HasUnsavedChanges && !await SaveDraftCoreAsync(reportSuccess: false))
            {
                return;
            }

            if (_review is null)
            {
                _isError = true;
                _message = "Carregue a ata atual antes de confirmar.";
                return;
            }

            if (!ValidateFields())
            {
                _isError = true;
                _message = "A ata não foi confirmada. Corrija os campos indicados.";
                return;
            }

            var idempotencyKey = $"t050-minute-confirm-{Guid.NewGuid():N}";
            var result = await _api.ConfirmAsync(
                AttendanceId,
                _review.Version,
                advanceToProposal,
                idempotencyKey,
                CancellationToken.None);

            if (result.StatusCode == HttpStatusCode.Conflict)
            {
                _writeConflict = true;
                _isError = true;
                _message = "A confirmação encontrou uma versão diferente no servidor (409). Nenhum novo comando foi enviado. Recarregue o estado antes de continuar.";
                return;
            }

            if (result.StatusCode != HttpStatusCode.OK || result.Value is null)
            {
                _isError = true;
                _message = result.UserMessage ?? "O servidor não confirmou a ata.";
                return;
            }

            if (advanceToProposal && result.Value.MinuteVersion > 0)
            {
                Navigation.NavigateTo(PreContractUrl(result.Value.MinuteVersion));
                return;
            }

            if (!await LoadReviewAfterWriteAsync(confirmation: true))
            {
                return;
            }

            _isError = false;
            _message = "Ata confirmada. Nenhum pré-contrato foi solicitado.";
        }
        catch (HttpRequestException)
        {
            _confirmationOutcomeUnknown = true;
            _isError = true;
            _message = "A resposta da confirmação não chegou. O servidor pode ter confirmado a ata; nenhum novo comando será enviado. Recarregue o estado antes de continuar.";
        }
        catch (TaskCanceledException)
        {
            _confirmationOutcomeUnknown = true;
            _isError = true;
            _message = "O resultado da confirmação não foi recebido. O servidor pode ter confirmado a ata; nenhum novo comando será enviado. Recarregue o estado antes de continuar.";
        }
        finally
        {
            _isConfirming = false;
        }
    }

    private async Task<bool> LoadReviewAfterWriteAsync(bool confirmation)
    {
        try
        {
            var result = await _api.GetReviewAsync(AttendanceId, CancellationToken.None);
            if (result.StatusCode != HttpStatusCode.OK || result.Value is null)
            {
                MarkWriteRefreshUncertain(confirmation);
                return false;
            }

            var refreshedReview = result.Value;
            if (!IsValidWriteRefreshPayload(refreshedReview))
            {
                MarkWriteRefreshUncertain(confirmation);
                return false;
            }

            var refreshedFields = refreshedReview.Fields
                .Select(MinuteFieldDraft.From)
                .ToArray();
            var refreshedSnapshot = refreshedFields
                .Select(field => new FieldSnapshot(field.Name, field.Value))
                .ToArray();

            _review = refreshedReview;
            _fields.Clear();
            _fields.AddRange(refreshedFields);
            _savedSnapshot = refreshedSnapshot;
            _validationErrors.Clear();
            _writeConflict = false;
            _saveOutcomeUnknown = false;
            _confirmationOutcomeUnknown = false;
            return true;
        }
        catch (HttpRequestException)
        {
            MarkWriteRefreshUncertain(confirmation);
            return false;
        }
        catch (TaskCanceledException)
        {
            MarkWriteRefreshUncertain(confirmation);
            return false;
        }
        catch (JsonException)
        {
            MarkWriteRefreshUncertain(confirmation);
            return false;
        }
    }

    private bool IsValidWriteRefreshPayload(MinutesReviewResponse review)
    {
        if (review.AttendanceId != AttendanceId
            || review.MeetingId == Guid.Empty
            || (_review is not null && review.MeetingId != _review.MeetingId)
            || !review.HasMinutes
            || string.IsNullOrWhiteSpace(review.State)
            || review.Version < 1
            || review.Fields is null)
        {
            return false;
        }

        return review.Fields.Count is > 0 and <= 64
            && review.Fields.All(field => field is not null
                && !string.IsNullOrWhiteSpace(field.Name)
                && !string.IsNullOrWhiteSpace(field.State)
                && !string.IsNullOrWhiteSpace(field.SourceOrigin));
    }

    private void MarkWriteRefreshUncertain(bool confirmation)
    {
        _isError = true;
        if (confirmation)
        {
            _confirmationOutcomeUnknown = true;
            _message = "A confirmação foi aceita, mas não foi possível recarregar a versão atual. O estado confirmado permanece incerto; novos comandos estão bloqueados. Recarregue o estado do servidor.";
            return;
        }

        _saveOutcomeUnknown = true;
        _message = "O salvamento foi aceito, mas não foi possível recarregar a versão atual. O estado salvo permanece incerto; novos comandos estão bloqueados. Recarregue o estado do servidor.";
    }

    private bool ValidateFields()
    {
        if (_fields.Count is 0 or > 64)
        {
            _validationErrors.Add("Inclua de 1 a 64 campos na ata.");
            return false;
        }

        for (var index = 0; index < _fields.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(_fields[index].Name))
            {
                _validationErrors.Add($"O campo {index + 1} precisa de um nome.");
            }
            else if (_fields[index].Name.Trim().Length > 128)
            {
                _validationErrors.Add($"O nome do campo {index + 1} excede 128 caracteres.");
            }

            if (_fields[index].Value.Length > 4000)
            {
                _validationErrors.Add($"A informação do campo {index + 1} excede 4.000 caracteres.");
            }
        }

        if (_fields.Where(field => !string.IsNullOrWhiteSpace(field.Name))
            .GroupBy(field => field.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1))
        {
            _validationErrors.Add("Os nomes dos campos precisam ser únicos, sem diferença apenas de maiúsculas e minúsculas.");
        }

        return _validationErrors.Count == 0;
    }

    private IReadOnlyList<FieldSnapshot> SnapshotFields() => _fields
        .Select(field => new FieldSnapshot(field.Name, field.Value))
        .ToArray();

    private string PreContractUrl(int version) => $"/attendances/{AttendanceId:D}/pre-contract/{version}";

    private static string FieldStateLabel(MinuteFieldDraft field)
    {
        if (!field.HasServerRecord)
        {
            return "Ainda não salvo";
        }

        return field.ServerState switch
        {
            "proposed" => "Proposto",
            "pending" => "Pendente de confirmação",
            "corrected" => "Corrigido",
            "confirmed" => "Confirmado",
            _ => "Estado informado pelo servidor"
        };
    }

    private static string FieldStateClass(MinuteFieldDraft field) => !field.HasServerRecord
        ? "minutes-field__state--new"
        : field.ServerState switch
        {
            "confirmed" => "minutes-field__state--confirmed",
            "pending" or "proposed" => "minutes-field__state--pending",
            "corrected" => "minutes-field__state--corrected",
            _ => "minutes-field__state--neutral"
        };

    private static string SourceLabel(MinuteFieldDraft field)
    {
        if (!field.HasServerRecord)
        {
            return "Registrada manualmente ao salvar";
        }

        return field.ServerSourceOrigin.ToLowerInvariant() switch
        {
            "manual" => "Registro manual",
            "transcript" => "Transcrição da reunião",
            "microsoft-graph" => "Microsoft Graph",
            _ => field.ServerSourceOrigin
        };
    }

    private sealed record FieldSnapshot(string Name, string Value);

    private sealed class MinuteFieldDraft(
        Guid key,
        string name,
        string value,
        bool hasServerRecord = false,
        string serverState = "",
        string serverSourceOrigin = "",
        DateTimeOffset? authoredAt = null,
        DateTimeOffset? confirmedAt = null)
    {
        public Guid Key { get; } = key;
        public string Name { get; set; } = name;
        public string Value { get; set; } = value;
        public bool HasServerRecord { get; } = hasServerRecord;
        public string ServerState { get; } = serverState;
        public string ServerSourceOrigin { get; } = serverSourceOrigin;
        public DateTimeOffset? AuthoredAt { get; } = authoredAt;
        public DateTimeOffset? ConfirmedAt { get; } = confirmedAt;
        public bool IsDirty => HasServerRecord && (Name != SavedName || Value != SavedValue);
        private string SavedName { get; } = name;
        private string SavedValue { get; } = value;

        public static MinuteFieldDraft From(MinutesReviewFieldResponse field) => new(
            Guid.NewGuid(),
            field.Name,
            field.Value ?? string.Empty,
            hasServerRecord: true,
            field.State,
            field.SourceOrigin,
            field.AuthoredAt,
            field.ConfirmedAt);
    }
}
