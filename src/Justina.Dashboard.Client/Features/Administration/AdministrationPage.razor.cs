using Justina.Ui.Shared.Administration;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Administration;

public partial class AdministrationPage : ComponentBase
{
    [Inject] private HttpClient Http { get; set; } = default!;

    private AdministrationApiClient _api = default!;
    private AccessCatalogDto? _initialCatalog;
    private AccessCatalogDto? _partnerCatalog;
    private PartnerDto? _partner;
    private readonly List<ContactDraft> _contacts = [];
    private readonly HashSet<AdministrationGrant> _maximumScope = [];
    private readonly List<string> _partnerErrors = [];
    private string _partnerKind = "individual";
    private string _partnerName = string.Empty;
    private string _cpf = string.Empty;
    private string _cnpj = string.Empty;
    private string _street = string.Empty;
    private string _city = string.Empty;
    private string _state = string.Empty;
    private string? _pageError;
    private string? _pageSuccess;
    private string? _catalogError;
    private bool _isLoading = true;
    private bool _creatingPartner;

    private string? PartnerValidationId => _partnerErrors.Count > 0 ? "partner-validation" : null;

    private IReadOnlyList<AdministrationLevelOption> LevelOptions => _partnerCatalog?.Levels
        .Select(level => new AdministrationLevelOption(
            level.Id,
            level.Name,
            level.Version,
            level.Grants.Select(ToSharedGrant).ToArray(),
            level.VisibleMenus))
        .ToArray() ?? Array.Empty<AdministrationLevelOption>();

    private IReadOnlyList<AdministrationActionOption> PartnerScopeActions => BuildActionOptions(_initialCatalog, _maximumScope);

    protected override async Task OnInitializedAsync()
    {
        _api = new AdministrationApiClient(Http);
        await LoadCatalogAsync();
    }

    private async Task LoadCatalogAsync()
    {
        _isLoading = true;
        _pageError = null;
        try
        {
            _initialCatalog = await _api.GetAccessCatalogAsync();
            if (_initialCatalog is null)
            {
                _pageError = "As opções de acesso não foram carregadas.";
            }
        }
        catch (AdministrationApiException exception)
        {
            _pageError = exception.Message;
        }
        catch (HttpRequestException)
        {
            _pageError = "Não foi possível carregar as opções de acesso. Confira a conexão e tente novamente.";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void ChangePartnerKind(ChangeEventArgs args)
    {
        _partnerKind = args.Value?.ToString() == "company" ? "company" : "individual";
        _cpf = string.Empty;
        _cnpj = string.Empty;
        _partnerErrors.Clear();
    }

    private void ClearPartnerErrors(ChangeEventArgs? _) => _partnerErrors.Clear();

    private Task TogglePartnerScopeAsync(AdministrationPermissionToggle toggle)
    {
        if (toggle.IsGranted)
        {
            _maximumScope.Add(toggle.Grant);
        }
        else
        {
            _maximumScope.Remove(toggle.Grant);
        }

        return Task.CompletedTask;
    }

    private async Task CreatePartnerAsync()
    {
        _partnerErrors.Clear();
        _pageError = null;
        _pageSuccess = null;
        if (string.IsNullOrWhiteSpace(_partnerName))
        {
            _partnerErrors.Add(_partnerKind == "individual" ? "Informe o nome completo." : "Informe a razão social.");
        }

        if (_partnerKind == "individual" && string.IsNullOrWhiteSpace(_cpf))
        {
            _partnerErrors.Add("Informe o CPF do parceiro.");
        }
        else if (_partnerKind == "company" && string.IsNullOrWhiteSpace(_cnpj))
        {
            _partnerErrors.Add("Informe o CNPJ da empresa.");
        }

        if (string.IsNullOrWhiteSpace(_street) || string.IsNullOrWhiteSpace(_city) || string.IsNullOrWhiteSpace(_state))
        {
            _partnerErrors.Add("Informe rua, cidade e estado.");
        }

        if (_partnerErrors.Count > 0)
        {
            return;
        }

        _creatingPartner = true;
        try
        {
            var request = new CreatePartnerRequestDto(
                _partnerKind,
                _partnerName.Trim(),
                _partnerKind == "individual" ? _cpf.Trim() : null,
                _partnerKind == "company" ? _cnpj.Trim() : null,
                new PartnerAddressDto(_street.Trim(), _city.Trim(), _state.Trim()),
                _maximumScope.Select(ToApiGrant).ToArray());
            _partner = await _api.CreatePartnerAsync(request);
            if (_partner is null)
            {
                _pageError = "Não foi possível confirmar o cadastro do parceiro.";
                return;
            }

            _pageSuccess = "Parceiro cadastrado. Agora adicione os contatos e confira o acesso de cada pessoa.";
            _catalogError = null;
            await ReloadPartnerCatalogAsync();
            if (_partnerCatalog is not null)
            {
                _contacts.Add(new ContactDraft());
            }
        }
        catch (AdministrationApiException exception)
        {
            _partnerErrors.AddRange(exception.ValidationErrors);
            _pageError = exception.ValidationErrors.Count == 0 ? exception.Message : null;
        }
        catch (HttpRequestException)
        {
            _pageError = "Não foi possível conectar para salvar o parceiro. Tente novamente.";
        }
        finally
        {
            _creatingPartner = false;
        }
    }

    private async Task ReloadPartnerCatalogAsync()
    {
        if (_partner is null)
        {
            return;
        }

        _catalogError = null;
        try
        {
            _partnerCatalog = await _api.GetAccessCatalogAsync(_partner.Id);
            if (_partnerCatalog is null)
            {
                _catalogError = "As opções de acesso desta parceria não foram carregadas.";
            }
        }
        catch (AdministrationApiException exception)
        {
            _catalogError = exception.Message;
        }
        catch (HttpRequestException)
        {
            _catalogError = "Não foi possível carregar as opções de acesso do parceiro.";
        }
    }

    private void AddContact() => _contacts.Add(new ContactDraft());

    private void RemoveContact(ContactDraft contact)
    {
        if (!contact.IsSaving && !contact.Saved && _contacts.Count > 1)
        {
            _contacts.Remove(contact);
        }
    }

    private IReadOnlyList<AdministrationActionOption> ContactActions(ContactDraft contact) =>
        BuildActionOptions(_partnerCatalog, contact.SelectedGrants);

    private static string LevelInputId(ContactDraft contact) => $"level-{contact.Id}";

    private static string ContactActionIdPrefix(ContactDraft contact) => $"contact-{contact.Id}";

    private static string ContactMenuIdPrefix(ContactDraft contact) => $"contact-menus-{contact.Id}";

    private static string? ContactValidationId(ContactDraft contact) =>
        contact.ValidationErrors.Count > 0 ? $"contact-validation-{contact.Id}" : null;

    private IReadOnlyList<AdministrationMenuOption> ContactMenus(ContactDraft contact) =>
        _partnerCatalog?.Menus
            .Where(menu => menu.IsEnabled)
            .Select(menu => new AdministrationMenuOption(
                menu.Key,
                PortugueseMenuName(menu.Key, menu.DisplayName),
                contact.VisibleMenus.Contains(menu.Key),
                menu.IsEnabled))
            .ToArray() ?? Array.Empty<AdministrationMenuOption>();

    private async Task ChangeLevelAsync(ContactDraft contact, Guid? levelId)
    {
        if (contact.IsSaving)
        {
            return;
        }

        contact.AccessLevelId = levelId;
        InvalidatePreview(contact);
        contact.SelectedGrants.Clear();
        contact.VisibleMenus.Clear();

        var level = _partnerCatalog?.Levels.FirstOrDefault(item => item.Id == levelId);
        if (level is not null)
        {
            contact.AccessLevelVersion = level.Version;
            foreach (var grant in level.Grants)
            {
                contact.SelectedGrants.Add(ToSharedGrant(grant));
            }

            foreach (var menu in level.VisibleMenus)
            {
                contact.VisibleMenus.Add(menu);
            }
        }
        else
        {
            contact.AccessLevelVersion = null;
        }
        await InvokeAsync(StateHasChanged);
    }

    private Task ToggleContactActionAsync(ContactDraft contact, AdministrationPermissionToggle toggle)
    {
        if (contact.IsSaving)
        {
            return Task.CompletedTask;
        }

        if (toggle.IsGranted)
        {
            contact.SelectedGrants.Add(toggle.Grant);
        }
        else
        {
            contact.SelectedGrants.Remove(toggle.Grant);
        }

        InvalidatePreview(contact);
        return Task.CompletedTask;
    }

    private Task ToggleContactMenuAsync(ContactDraft contact, AdministrationMenuToggle toggle)
    {
        if (contact.IsSaving)
        {
            return Task.CompletedTask;
        }

        if (toggle.IsVisible)
        {
            contact.VisibleMenus.Add(toggle.Key);
        }
        else
        {
            contact.VisibleMenus.Remove(toggle.Key);
        }

        InvalidatePreview(contact);
        return Task.CompletedTask;
    }

    private void InvalidatePreview(ContactDraft contact)
    {
        if (contact.IsSaving)
        {
            return;
        }

        contact.DraftRevision++;
        contact.Preview = null;
        contact.PreviewRevision = null;
        contact.PreviewError = null;
        contact.ValidationErrors.Clear();
    }

    private async Task PreviewContactAsync(ContactDraft contact)
    {
        if (contact.IsPreviewing || contact.IsSaving)
        {
            return;
        }

        contact.ValidationErrors.Clear();
        contact.PreviewError = null;
        contact.Preview = null;
        contact.PreviewRevision = null;
        if (string.IsNullOrWhiteSpace(contact.Name))
        {
            contact.ValidationErrors.Add("Informe o nome do contato.");
        }

        if (!IsValidEmail(contact.Email))
        {
            contact.ValidationErrors.Add("Informe um e-mail válido para o acesso.");
        }

        if (contact.AccessLevelId is null || contact.AccessLevelVersion is null)
        {
            contact.ValidationErrors.Add("Selecione um perfil de acesso.");
        }

        if (_partner is null || _partnerCatalog is null || contact.ValidationErrors.Count > 0)
        {
            return;
        }

        var previewRevision = contact.DraftRevision;
        contact.IsPreviewing = true;
        try
        {
            var accessSetup = BuildAccessSetup(contact);
            var result = await _api.PreviewContactAsync(
                _partner.Id,
                new PreviewContactRequestDto(contact.Name.Trim(), contact.Email.Trim(), _partner.AccessRevision, accessSetup));
            if (contact.DraftRevision != previewRevision)
            {
                return;
            }

            if (result?.EffectiveAccess is null)
            {
                contact.PreviewError = "Não foi possível conferir as permissões.";
                return;
            }

            contact.Preview = ToSharedPreview(result.EffectiveAccess);
            contact.PreviewRevision = previewRevision;
        }
        catch (AdministrationApiException exception)
        {
            if (contact.DraftRevision != previewRevision)
            {
                return;
            }

            if (exception.StatusCode == 409)
            {
                contact.Preview = null;
                contact.PreviewError = $"{exception.Message} Confira as permissões novamente antes de continuar.";
            }
            else
            {
                contact.PreviewError = exception.Message;
            }

            contact.ValidationErrors.AddRange(exception.ValidationErrors);
        }
        catch (HttpRequestException)
        {
            if (contact.DraftRevision != previewRevision)
            {
                return;
            }

            contact.PreviewError = "Não foi possível conferir as permissões. Verifique a conexão e tente novamente.";
        }
        finally
        {
            contact.IsPreviewing = false;
            if (contact.DraftRevision != previewRevision)
            {
                contact.Preview = null;
                contact.PreviewRevision = null;
                contact.PreviewError = "Os dados ou as permissões foram alterados. Confira o acesso novamente antes de salvar.";
            }
        }
    }

    private bool CanSaveContact(ContactDraft contact) =>
        !contact.IsSaving
        && !contact.IsPreviewing
        && contact.PreviewRevision == contact.DraftRevision
        && contact.Preview is { CanActivate: true };

    private async Task SaveContactAsync(ContactDraft contact)
    {
        if (!CanSaveContact(contact) || _partner is null)
        {
            return;
        }

        var saveRevision = contact.DraftRevision;
        if (contact.PreviewRevision != saveRevision)
        {
            contact.Preview = null;
            contact.PreviewRevision = null;
            contact.PreviewError = "Os dados ou as permissões mudaram após a conferência. Confira o acesso novamente.";
            return;
        }

        var request = new CreateContactRequestDto(contact.Name.Trim(), contact.Email.Trim(), BuildAccessSetup(contact));
        contact.IsSaving = true;
        contact.ValidationErrors.Clear();
        try
        {
            var result = await _api.CreateContactAsync(_partner.Id, request);
            if (result is null)
            {
                contact.PreviewError = "Não foi possível confirmar o cadastro do contato.";
                return;
            }

            contact.Saved = true;
            contact.SavedState = result.State;
            contact.SavedGrantCount = result.EffectiveAccess.Grants.Count;
            contact.SavedMenuCount = result.EffectiveAccess.VisibleMenus.Count;
            contact.Preview = ToSharedPreview(result.EffectiveAccess);
            contact.PreviewError = null;
            _pageSuccess = $"{result.Name} foi salvo e está com o acesso configurado.";
        }
        catch (AdministrationApiException exception)
        {
            if (exception.StatusCode == 409)
            {
                contact.Preview = null;
                contact.PreviewError = $"{exception.Message} Confira as permissões novamente antes de continuar.";
            }
            else
            {
                contact.PreviewError = exception.Message;
            }

            contact.ValidationErrors.AddRange(exception.ValidationErrors);
        }
        catch (HttpRequestException)
        {
            contact.PreviewError = "Não foi possível conectar para salvar o contato. Tente novamente.";
        }
        finally
        {
            contact.IsSaving = false;
        }
    }

    private AccessSetupDto BuildAccessSetup(ContactDraft contact) => new(
        contact.AccessLevelId,
        contact.AccessLevelVersion,
        (_partnerCatalog?.Actions ?? Array.Empty<AccessActionDto>())
            .Where(action => action.IsEnabled && action.IsPartnerAssignable && action.IsWithinMaximumScope)
            .Select(action => new PermissionAdjustmentDto(
                action.Grant,
                contact.SelectedGrants.Contains(ToSharedGrant(action.Grant))))
            .ToArray(),
        contact.VisibleMenus.ToArray());

    private IReadOnlyList<AdministrationActionOption> BuildActionOptions(
        AccessCatalogDto? catalog,
        IReadOnlySet<AdministrationGrant> selected)
    {
        if (catalog is null)
        {
            return Array.Empty<AdministrationActionOption>();
        }

        return catalog.Actions
            .Select(action =>
            {
                var isSelectable = action.IsEnabled && action.IsPartnerAssignable && action.IsWithinMaximumScope;
                var availabilityHint = !action.IsEnabled
                    ? "Indisponível neste ambiente."
                    : !action.IsPartnerAssignable
                        ? "Esta permissão é exclusiva da equipe interna."
                        : !action.IsWithinMaximumScope
                            ? "Fora das permissões disponíveis à parceria."
                            : null;

                return new AdministrationActionOption(
                    ToSharedGrant(action.Grant),
                    PortugueseModuleName(action.Grant.ModuleKey,
                        catalog.Modules.FirstOrDefault(module => module.Key == action.Grant.ModuleKey)?.DisplayName ?? action.Grant.ModuleKey),
                    PortugueseResourceName(action.Grant.ModuleKey, action.Grant.ResourceKey,
                        catalog.Resources.FirstOrDefault(resource => resource.ModuleKey == action.Grant.ModuleKey && resource.Key == action.Grant.ResourceKey)?.DisplayName ?? action.Grant.ResourceKey),
                    PortugueseActionName(action.Grant.ModuleKey, action.Grant.ResourceKey, action.Grant.ActionKey, action.DisplayName),
                    selected.Contains(ToSharedGrant(action.Grant)),
                    isSelectable,
                    availabilityHint);
            })
            .ToArray();
    }

    private EffectiveAccessSummaryModel ToSharedPreview(EffectiveAccessDto preview)
    {
        var catalog = _partnerCatalog;
        var actions = preview.Grants.Select(grant =>
        {
            var catalogAction = catalog?.Actions.FirstOrDefault(action =>
                action.Grant.ModuleKey == grant.ModuleKey
                && action.Grant.ResourceKey == grant.ResourceKey
                && action.Grant.ActionKey == grant.ActionKey);
            return new AdministrationEffectiveAction(
                ToSharedGrant(grant),
                PortugueseModuleName(grant.ModuleKey,
                    catalog?.Modules.FirstOrDefault(module => module.Key == grant.ModuleKey)?.DisplayName ?? grant.ModuleKey),
                PortugueseResourceName(grant.ModuleKey, grant.ResourceKey,
                    catalog?.Resources.FirstOrDefault(resource => resource.ModuleKey == grant.ModuleKey && resource.Key == grant.ResourceKey)?.DisplayName ?? grant.ResourceKey),
                PortugueseActionName(grant.ModuleKey, grant.ResourceKey, grant.ActionKey, catalogAction?.DisplayName ?? grant.ActionKey));
        }).ToArray();
        var menus = preview.VisibleMenus.Select(menuKey => new AdministrationEffectiveMenu(
            menuKey,
            PortugueseMenuName(menuKey, catalog?.Menus.FirstOrDefault(menu => menu.Key == menuKey)?.DisplayName ?? menuKey))).ToArray();

        return new EffectiveAccessSummaryModel(
            actions,
            menus,
            preview.CanActivate,
            preview.PartnerAccessRevision,
            preview.SelectedLevelVersion);
    }

    private static string PortugueseModuleName(string key, string fallback) => key switch
    {
        "leads" => "Atendimentos",
        "meetings" => "Reuniões",
        "proposals" => "Propostas",
        "ai" => "Inteligência artificial",
        "documents" => "Documentos",
        _ => fallback
    };

    private static string PortugueseResourceName(string moduleKey, string resourceKey, string fallback) =>
        (moduleKey, resourceKey) switch
        {
            ("leads", "lead") => "Atendimento",
            ("meetings", "meeting") => "Reunião",
            ("proposals", "proposal") => "Proposta",
            ("ai", "workflow") => "Fluxo de inteligência artificial",
            (_, "document") => "Documento",
            _ => fallback
        };

    private static string PortugueseActionName(string moduleKey, string resourceKey, string actionKey, string fallback) =>
        (moduleKey, resourceKey, actionKey) switch
        {
            ("leads", "lead", "create") => "Criar atendimento",
            ("leads", "lead", "read") => "Consultar atendimentos",
            ("documents", "document", "upload") => "Enviar documentos",
            ("documents", "document", "read") => "Consultar documentos",
            ("meetings", "meeting", "consult") => "Consultar reuniões",
            ("meetings", "meeting", "confirm") => "Confirmar reuniões",
            ("meetings", "meeting", "reschedule") => "Reagendar reuniões",
            ("meetings", "meeting", "records.manage") => "Gerenciar registros de reuniões",
            ("proposals", "proposal", "response.record.external") => "Registrar resposta da proposta",
            ("ai", "workflow", "minutes.generate") => "Gerar atas",
            ("ai", "workflow", "precontract.generate") => "Gerar pré-contratos",
            ("ai", "document", "extract") => "Extrair conteúdo de documentos",
            _ => fallback
        };

    private static string PortugueseMenuName(string key, string fallback) => key switch
    {
        "leads" => "Atendimentos",
        "meetings" => "Reuniões",
        "proposals" => "Propostas",
        "minutes" => "Atas",
        "pre-contracts" => "Pré-contratos",
        "documents" => "Documentos",
        _ => fallback
    };

    private static AdministrationGrant ToSharedGrant(PermissionGrantDto grant) =>
        new(grant.ModuleKey, grant.ResourceKey, grant.ActionKey);

    private static PermissionGrantDto ToApiGrant(AdministrationGrant grant) =>
        new(grant.ModuleKey, grant.ResourceKey, grant.ActionKey);

    private static bool IsValidEmail(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && System.Net.Mail.MailAddress.TryCreate(value.Trim(), out var address)
        && string.Equals(address.Address, value.Trim(), StringComparison.OrdinalIgnoreCase);

    private sealed class ContactDraft
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public Guid? AccessLevelId { get; set; }
        public int? AccessLevelVersion { get; set; }
        public HashSet<AdministrationGrant> SelectedGrants { get; } = [];
        public HashSet<string> VisibleMenus { get; } = new(StringComparer.Ordinal);
        public List<string> ValidationErrors { get; } = [];
        public long DraftRevision { get; set; }
        public long? PreviewRevision { get; set; }
        public EffectiveAccessSummaryModel? Preview { get; set; }
        public string? PreviewError { get; set; }
        public bool IsPreviewing { get; set; }
        public bool IsSaving { get; set; }
        public bool Saved { get; set; }
        public string SavedState { get; set; } = string.Empty;
        public int SavedGrantCount { get; set; }
        public int SavedMenuCount { get; set; }
    }
}
