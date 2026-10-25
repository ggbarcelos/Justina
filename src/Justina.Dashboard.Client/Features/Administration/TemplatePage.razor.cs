using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Administration;

public partial class TemplatePage : ComponentBase
{
    [Inject] private HttpClient Http { get; set; } = default!;

    private AdministrationApiClient _api = default!;
    private readonly List<TemplateRecord> _contractTemplates = [];
    private readonly List<TemplateRecord> _opinionTemplates = [];
    private readonly List<TemplateValidationError> _validationErrors = [];
    private string _kind = "contract";
    private Guid? _selectedTemplateId;
    private string _newTemplateName = string.Empty;
    private string _newTemplateDescription = string.Empty;
    private string _editTemplateName = string.Empty;
    private string _editTemplateDescription = string.Empty;
    private string _versionContent = string.Empty;
    private string _artifactReference = string.Empty;
    private string _versionService = string.Empty;
    private string _versionType = string.Empty;
    private bool _useInlineContent = true;
    private VersionDraftContext? _versionDraftContext;
    private bool _isLoading = true;
    private bool _loadFailed;
    private bool _isConflict;
    private bool _creatingTemplate;
    private bool _savingMetadata;
    private bool _creatingVersion;
    private bool _approvingVersion;
    private bool _deactivating;
    private string? _error;
    private string? _success;

    private bool IsContractKind => _kind == "contract";
    private string CurrentRoute => IsContractKind ? "contract-templates" : "opinion-templates";
    private List<TemplateRecord> CurrentTemplates => IsContractKind ? _contractTemplates : _opinionTemplates;
    private TemplateRecord? SelectedTemplate => CurrentTemplates.FirstOrDefault(item => item.Template.Id == _selectedTemplateId);
    private VersionDraftContext? CurrentVersionDraftContext => SelectedTemplate is { } selected
        ? new VersionDraftContext(_kind, selected.Template.Id)
        : null;
    private bool IsTemplateSelectionLocked => _creatingTemplate || _creatingVersion;
    private bool HasVersionDraftContextMismatch => _versionDraftContext is { } draft
        && CurrentVersionDraftContext != draft;
    private bool CanEditVersionDraft => !IsTemplateSelectionLocked && !HasVersionDraftContextMismatch;
    private bool CanCreateVersion => CanEditVersionDraft && CurrentVersionDraftContext is not null;
    private string VersionDraftOwnerDescription
    {
        get
        {
            if (_versionDraftContext is not { } context)
            {
                return "another template";
            }

            var templates = context.Kind == "contract" ? _contractTemplates : _opinionTemplates;
            var name = templates.FirstOrDefault(item => item.Template.Id == context.TemplateId)?.Template.Name
                ?? "template unavailable";
            return $"{TemplateKindName(context.Kind)} ‘{name}’";
        }
    }

    private string? FieldValidationId(string fieldId)
    {
        var index = _validationErrors.FindIndex(error => error.FieldId == fieldId);
        return index < 0 ? null : ValidationErrorId(index);
    }

    private string? FieldAriaInvalid(string fieldId) =>
        FieldValidationId(fieldId) is null ? null : "true";

    private string ValidationErrorId(int index) =>
        $"template-validation-{_validationErrors[index].FieldId ?? "summary"}-{index}";

    private void AddApiValidationErrors(
        IEnumerable<string> errors,
        IReadOnlyDictionary<string, string> fieldIds)
    {
        foreach (var error in errors)
        {
            var separator = error.IndexOf(':');
            if (separator <= 0)
            {
                _validationErrors.Add(new TemplateValidationError(null, error));
                continue;
            }

            var apiField = error[..separator].Trim();
            var fieldId = fieldIds.GetValueOrDefault(apiField);
            var message = fieldId is null ? error : error[(separator + 1)..].Trim();
            _validationErrors.Add(new TemplateValidationError(fieldId, message));
        }
    }

    protected override async Task OnInitializedAsync()
    {
        _api = new AdministrationApiClient(Http);
        await LoadTemplatesAsync();
    }

    private async Task LoadTemplatesAsync(bool preserveSelection = false)
    {
        var previousSelection = preserveSelection ? _selectedTemplateId : null;
        _isLoading = true;
        _loadFailed = false;
        _isConflict = false;
        _error = null;
        _success = null;
        _validationErrors.Clear();
        try
        {
            var contractTask = _api.GetTemplatesAsync("contract-templates");
            var opinionTask = _api.GetTemplatesAsync("opinion-templates");
            await Task.WhenAll(contractTask, opinionTask);
            var contractTemplates = await contractTask ?? [];
            var opinionTemplates = await opinionTask ?? [];
            var contractRecordsTask = Task.WhenAll(contractTemplates
                .Select(template => LoadTemplateRecordAsync("contract-templates", template)));
            var opinionRecordsTask = Task.WhenAll(opinionTemplates
                .Select(template => LoadTemplateRecordAsync("opinion-templates", template)));
            await Task.WhenAll(contractRecordsTask, opinionRecordsTask);

            _contractTemplates.Clear();
            _contractTemplates.AddRange(await contractRecordsTask);
            _opinionTemplates.Clear();
            _opinionTemplates.AddRange(await opinionRecordsTask);
            _selectedTemplateId = previousSelection is { } selectedId
                && CurrentTemplates.Any(item => item.Template.Id == selectedId)
                ? selectedId
                : CurrentTemplates.FirstOrDefault()?.Template.Id;
            LoadSelectedTemplateMetadata();
        }
        catch (AdministrationApiException exception)
        {
            _error = exception.Message;
            _loadFailed = true;
        }
        catch (HttpRequestException)
        {
            _error = "Templates could not be loaded. Check the connection and try again.";
            _loadFailed = true;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private Task ReloadAfterConflictAsync() => LoadTemplatesAsync(preserveSelection: true);

    private async Task<TemplateRecord> LoadTemplateRecordAsync(string route, TemplateDto template)
    {
        var record = new TemplateRecord(template);
        await LoadTemplateHistoryAsync(route, record);
        return record;
    }

    private Task RetrySelectedTemplateHistoryAsync() =>
        SelectedTemplate is { } selected
            ? RetryTemplateHistoryAsync(selected)
            : Task.CompletedTask;

    private async Task RetryTemplateHistoryAsync(TemplateRecord record) =>
        await LoadTemplateHistoryAsync(CurrentRoute, record);

    private async Task LoadTemplateHistoryAsync(string route, TemplateRecord record)
    {
        record.IsLoadingHistory = true;
        record.HistoryError = null;
        try
        {
            var versions = await _api.GetTemplateVersionsAsync(route, record.Template.Id);
            record.Versions.Clear();
            record.Versions.AddRange(versions ?? []);
        }
        catch (AdministrationApiException exception)
        {
            record.HistoryError = exception.Message;
        }
        catch (HttpRequestException)
        {
            record.HistoryError = "Version history could not be loaded. Check the connection and retry.";
        }
        finally
        {
            record.IsLoadingHistory = false;
        }
    }

    private Task SelectContractKindAsync() => SelectKindAsync("contract");

    private Task SelectOpinionKindAsync() => SelectKindAsync("opinion");

    private Task SelectKindAsync(string kind)
    {
        if (IsTemplateSelectionLocked)
        {
            return Task.CompletedTask;
        }

        _kind = kind;
        _selectedTemplateId = CurrentTemplates.FirstOrDefault()?.Template.Id;
        LoadSelectedTemplateMetadata();
        ClearMessages();
        return Task.CompletedTask;
    }

    private void SelectTemplate(Guid templateId)
    {
        if (IsTemplateSelectionLocked)
        {
            return;
        }

        _selectedTemplateId = templateId;
        LoadSelectedTemplateMetadata();
        ClearMessages();
    }

    private async Task CreateTemplateAsync()
    {
        if (IsTemplateSelectionLocked)
        {
            return;
        }

        _validationErrors.Clear();
        _error = null;
        _success = null;
        _isConflict = false;
        if (string.IsNullOrWhiteSpace(_newTemplateName))
        {
            _validationErrors.Add(new TemplateValidationError("new-template-name", "Template name is required."));
            return;
        }

        _creatingTemplate = true;
        try
        {
            var result = await _api.CreateTemplateAsync(CurrentRoute, new CreateTemplateRequestDto(
                _newTemplateName.Trim(),
                string.IsNullOrWhiteSpace(_newTemplateDescription) ? null : _newTemplateDescription.Trim()));
            if (result is null)
            {
                _error = "The host returned no template record.";
                return;
            }

            CurrentTemplates.Add(new TemplateRecord(result));
            _selectedTemplateId = result.Id;
            LoadSelectedTemplateMetadata();
            _newTemplateName = string.Empty;
            _newTemplateDescription = string.Empty;
            _success = "Template created. Add its first draft version when the content is ready.";
        }
        catch (AdministrationApiException exception)
        {
            SetApiError(exception);
            AddApiValidationErrors(exception.ValidationErrors, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["name"] = "new-template-name",
                ["description"] = "new-template-description"
            });
        }
        catch (HttpRequestException)
        {
            _error = "The template could not be created because the server could not be reached.";
        }
        finally
        {
            _creatingTemplate = false;
        }
    }

    private void ChangeContentMode(bool useInlineContent)
    {
        CaptureVersionDraftContext();
        _useInlineContent = useInlineContent;
        _validationErrors.RemoveAll(error => error.FieldId is "version-content" or "version-reference");
        if (useInlineContent)
        {
            _artifactReference = string.Empty;
        }
        else
        {
            _versionContent = string.Empty;
        }
    }

    private async Task SaveMetadataAsync()
    {
        _validationErrors.Clear();
        _error = null;
        _success = null;
        _isConflict = false;
        var selected = SelectedTemplate;
        if (selected is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_editTemplateName) || _editTemplateName.Trim().Length > 128)
        {
            _validationErrors.Add(new TemplateValidationError("edit-template-name", "Name must contain 1 to 128 characters."));
            return;
        }

        _savingMetadata = true;
        try
        {
            var result = await _api.PatchTemplateAsync(CurrentRoute, selected.Template.Id, new PatchTemplateRequestDto(
                _editTemplateName.Trim(),
                _editTemplateDescription.Trim(),
                Active: null,
                ExpectedVersion: selected.Template.Revision));
            if (result is null)
            {
                _error = "The host returned no template update.";
                return;
            }

            selected.Template = result;
            _editTemplateName = result.Name;
            _editTemplateDescription = result.Description ?? string.Empty;
            _success = "Template details saved. Existing versions remain unchanged.";
        }
        catch (AdministrationApiException exception)
        {
            SetApiError(exception);
            AddApiValidationErrors(exception.ValidationErrors, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["name"] = "edit-template-name",
                ["description"] = "edit-template-description"
            });
        }
        catch (HttpRequestException)
        {
            _error = "Template details could not be saved because the server could not be reached.";
        }
        finally
        {
            _savingMetadata = false;
        }
    }

    private Task ApproveSelectedVersionAsync(TemplateVersionDto version) =>
        SelectedTemplate is { } selected ? ApproveVersionAsync(selected, version) : Task.CompletedTask;

    private Task DeactivateSelectedTemplateAsync() =>
        SelectedTemplate is { } selected ? DeactivateTemplateAsync(selected) : Task.CompletedTask;

    private async Task CreateVersionAsync()
    {
        if (IsTemplateSelectionLocked)
        {
            return;
        }

        _validationErrors.Clear();
        _error = null;
        _success = null;
        _isConflict = false;
        var selected = SelectedTemplate;
        if (selected is null)
        {
            return;
        }

        var submissionContext = CurrentVersionDraftContext;
        if (submissionContext is null
            || (_versionDraftContext is { } draftContext && draftContext != submissionContext.Value))
        {
            _error = "This unfinished draft belongs to another template. Return to it or discard the draft before saving.";
            return;
        }

        _versionDraftContext ??= submissionContext;

        if (string.IsNullOrWhiteSpace(_versionService))
        {
            _validationErrors.Add(new TemplateValidationError("version-service", "Service is required."));
        }

        if (string.IsNullOrWhiteSpace(_versionType))
        {
            _validationErrors.Add(new TemplateValidationError("version-type", "Type is required."));
        }

        if (_useInlineContent && string.IsNullOrWhiteSpace(_versionContent))
        {
            _validationErrors.Add(new TemplateValidationError("version-content", "Version content is required."));
        }
        else if (!_useInlineContent && string.IsNullOrWhiteSpace(_artifactReference))
        {
            _validationErrors.Add(new TemplateValidationError("version-reference", "A private artifact reference is required."));
        }

        if (_validationErrors.Count > 0)
        {
            return;
        }

        _creatingVersion = true;
        try
        {
            var route = RouteFor(submissionContext.Value.Kind);
            var result = await _api.CreateTemplateVersionAsync(route, submissionContext.Value.TemplateId, new CreateTemplateVersionRequestDto(
                _useInlineContent ? _versionContent : null,
                _useInlineContent ? null : _artifactReference.Trim(),
                _versionService.Trim(),
                _versionType.Trim(),
                selected.Template.Revision));
            if (result is null)
            {
                _error = "The host returned no draft version.";
                return;
            }

            selected.Template = selected.Template with
            {
                Revision = result.TemplateRevision,
                UpdatedAt = result.CreatedAt
            };
            selected.Versions.Add(result);
            ClearVersionDraftFields();
            _success = $"Draft version {result.Version} saved. It will not be selectable until approved.";
        }
        catch (AdministrationApiException exception)
        {
            SetApiError(exception);
            AddApiValidationErrors(exception.ValidationErrors, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["service"] = "version-service",
                ["type"] = "version-type",
                ["content"] = _useInlineContent ? "version-content" : "version-reference",
                ["artifactReference"] = "version-reference"
            });
        }
        catch (HttpRequestException)
        {
            _error = "The draft could not be saved because the server could not be reached.";
        }
        finally
        {
            _creatingVersion = false;
        }
    }

    private async Task ApproveVersionAsync(TemplateRecord selected, TemplateVersionDto version)
    {
        _error = null;
        _success = null;
        _isConflict = false;
        _approvingVersion = true;
        try
        {
            var result = await _api.ApproveTemplateVersionAsync(CurrentRoute, selected.Template.Id, version.Version);
            if (result is null)
            {
                _error = "The host returned no approval result.";
                return;
            }

            var index = selected.Versions.FindIndex(item => item.Version == result.Version);
            if (index >= 0)
            {
                selected.Versions[index] = result;
            }
            _success = $"Version {result.Version} approved and locked.";
        }
        catch (AdministrationApiException exception)
        {
            SetApiError(exception);
            AddApiValidationErrors(exception.ValidationErrors, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }
        catch (HttpRequestException)
        {
            _error = "The version could not be approved because the server could not be reached.";
        }
        finally
        {
            _approvingVersion = false;
        }
    }

    private async Task DeactivateTemplateAsync(TemplateRecord selected)
    {
        _error = null;
        _success = null;
        _isConflict = false;
        _deactivating = true;
        try
        {
            var result = await _api.PatchTemplateAsync(CurrentRoute, selected.Template.Id, new PatchTemplateRequestDto(
                Name: null,
                Description: null,
                Active: false,
                ExpectedVersion: selected.Template.Revision));
            if (result is null)
            {
                _error = "The host returned no template update.";
                return;
            }

            selected.Template = result;
            _success = "Template deactivated. Existing version links remain available to past records.";
        }
        catch (AdministrationApiException exception)
        {
            SetApiError(exception);
            AddApiValidationErrors(exception.ValidationErrors, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }
        catch (HttpRequestException)
        {
            _error = "The template could not be deactivated because the server could not be reached.";
        }
        finally
        {
            _deactivating = false;
        }
    }

    private void ClearMessages()
    {
        _error = null;
        _success = null;
        _isConflict = false;
        _validationErrors.Clear();
    }

    private void SetApiError(AdministrationApiException exception)
    {
        _isConflict = exception.StatusCode == 409;
        _error = _isConflict
            ? "The template or draft changed since it was loaded. Reload the latest details before trying again."
            : exception.Message;
    }

    private void LoadSelectedTemplateMetadata()
    {
        _editTemplateName = SelectedTemplate?.Template.Name ?? string.Empty;
        _editTemplateDescription = SelectedTemplate?.Template.Description ?? string.Empty;
    }

    private void HandleVersionDraftInputOrChange(ChangeEventArgs _) => CaptureVersionDraftContext();

    private void CaptureVersionDraftContext()
    {
        if (_versionDraftContext is null && CurrentVersionDraftContext is { } context)
        {
            _versionDraftContext = context;
        }
    }

    private void ReturnToVersionDraftOwner()
    {
        if (_creatingVersion || _versionDraftContext is not { } context)
        {
            return;
        }

        _kind = context.Kind;
        _selectedTemplateId = context.TemplateId;
        LoadSelectedTemplateMetadata();
        ClearMessages();
    }

    private void DiscardVersionDraft()
    {
        if (_creatingVersion)
        {
            return;
        }

        ClearVersionDraftFields();
        ClearMessages();
    }

    private void ClearVersionDraftFields()
    {
        _versionDraftContext = null;
        _versionContent = string.Empty;
        _artifactReference = string.Empty;
        _versionService = string.Empty;
        _versionType = string.Empty;
        _useInlineContent = true;
    }

    private static string RouteFor(string kind) => kind == "contract"
        ? "contract-templates"
        : "opinion-templates";

    private static string TemplateKindName(string kind) => kind == "contract"
        ? "contract template"
        : "opinion template";

    private sealed class TemplateRecord(TemplateDto template)
    {
        public TemplateDto Template { get; set; } = template;
        public List<TemplateVersionDto> Versions { get; } = [];
        public bool IsLoadingHistory { get; set; }
        public string? HistoryError { get; set; }
    }

    private sealed record TemplateValidationError(string? FieldId, string Message);
    private readonly record struct VersionDraftContext(string Kind, Guid TemplateId);
}
