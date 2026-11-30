using Justina.Ui.Shared.Administration;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Administration;

public partial class PartnerManagement : ComponentBase
{
    [Inject] private HttpClient Http { get; set; } = default!;

    [Parameter] public EventCallback OnRegisterPartnerRequested { get; set; }

    private AdministrationApiClient _api = default!;
    private IReadOnlyList<PartnerDto> _partners = Array.Empty<PartnerDto>();
    private IReadOnlyList<ContactDto> _contacts = Array.Empty<ContactDto>();
    private PartnerDto? _selectedPartner;
    private PartnerEditDraft? _partnerEdit;
    private Guid? _editingContactId;
    private Guid? _confirmContactId;
    private string _contactEditName = string.Empty;
    private string _contactEditEmail = string.Empty;
    private string? _confirmPartnerState;
    private string? _confirmContactState;
    private string? _error;
    private string? _success;
    private bool _isLoading = true;
    private bool _isLoadingContacts;
    private bool _isSavingPartner;
    private bool _isSavingContact;
    private static readonly PermissionGrantDto ExtractAi = new("ai", "document", "extract");
    private bool PartnerAiAllowed => _selectedPartner?.MaximumScope.Contains(ExtractAi) == true;
    private static bool ContactAiAllowed(ContactDto contact) => contact.EffectiveAccess.Grants.Contains(ExtractAi);

    private async Task TogglePartnerAiAsync()
    {
        if (_selectedPartner is not { } partner || _isSavingPartner) return;
        var enable = !PartnerAiAllowed;
        _isSavingPartner = true;
        _error = _success = null;
        try
        {
            var updated = await _api.PatchPartnerAsync(partner.Id, new PatchPartnerRequestDto(
                partner.AccessRevision, null, null, null, null, null,
                (enable ? partner.MaximumScope.Append(ExtractAi) : partner.MaximumScope.Where(grant => grant != ExtractAi)).Distinct().ToArray()));
            if (updated is not null)
            {
                ReplacePartner(updated);
                await ReloadContactsAsync();
                _success = enable ? "Extração por IA permitida na parceria. Autorize os contatos que precisam usá-la."
                    : "Extração por IA retirada do escopo da parceria.";
            }
        }
        catch (AdministrationApiException exception) { _error = exception.Message; }
        catch (HttpRequestException) { _error = "Não foi possível atualizar a permissão da parceria."; }
        finally { _isSavingPartner = false; }
    }

    private async Task ToggleContactAiAsync(ContactDto contact)
    {
        if (_selectedPartner is not { } partner || _isSavingContact || !PartnerAiAllowed) return;
        var enable = !ContactAiAllowed(contact);
        _isSavingContact = true;
        _error = _success = null;
        try
        {
            var access = contact.EffectiveAccess;
            if (access.SnapshotGrants is null || access.SnapshotGrants.Any(grant => !partner.MaximumScope.Contains(grant)))
            {
                _error = "Este contato tem uma configuração de acesso que precisa ser revisada antes de alterar a permissão de IA.";
                return;
            }
            var catalog = await _api.GetAccessCatalogAsync(partner.Id);
            var level = catalog?.Levels.SingleOrDefault(item =>
                item.Id == access.AccessLevelId && item.Version == access.SelectedLevelVersion);
            if (level is null || access.AssignmentRevision is null)
            {
                _error = "Não foi possível conferir o perfil atual do contato. Atualize a página antes de alterar o acesso.";
                return;
            }
            var desired = (enable ? access.SnapshotGrants.Append(ExtractAi) : access.SnapshotGrants.Where(grant => grant != ExtractAi)).ToHashSet();
            var adjustments = level.Grants.Concat(desired).Distinct()
                .Where(grant => level.Grants.Contains(grant) != desired.Contains(grant))
                .Select(grant => new PermissionAdjustmentDto(grant, desired.Contains(grant))).ToArray();
            var setup = new AccessSetupDto(level.Id, level.Version, adjustments, access.VisibleMenus.ToArray());
            var updated = await _api.PatchContactAsync(partner.Id, contact.Id,
                new PatchContactRequestDto(contact.AccessRevision, access.AssignmentRevision,
                    null, null, null, setup));
            if (updated is not null)
            {
                await ReloadContactsAsync();
                _success = enable ? "Extração por IA permitida para o contato." : "Extração por IA retirada do contato.";
            }
        }
        catch (AdministrationApiException exception) { _error = exception.Message; }
        catch (HttpRequestException) { _error = "Não foi possível atualizar a permissão do contato."; }
        finally { _isSavingContact = false; }
    }

    protected override async Task OnInitializedAsync()
    {
        _api = new AdministrationApiClient(Http);
        await ReloadPartnersAsync();
    }

    private async Task ReloadPartnersAsync()
    {
        _isLoading = true;
        _error = null;
        try
        {
            _partners = await _api.GetPartnersAsync() ?? Array.Empty<PartnerDto>();
        }
        catch (AdministrationApiException exception)
        {
            _error = exception.Message;
        }
        catch (HttpRequestException)
        {
            _error = "Não foi possível carregar os parceiros. Verifique a conexão e tente novamente.";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task OpenPartnerAsync(PartnerDto partner)
    {
        _selectedPartner = partner;
        _partnerEdit = null;
        _error = null;
        _success = null;
        _confirmPartnerState = null;
        await ReloadContactsAsync();
    }

    private void BackToPartners()
    {
        _selectedPartner = null;
        _partnerEdit = null;
        _editingContactId = null;
        _confirmPartnerState = null;
        _confirmContactId = null;
        _error = null;
        _success = null;
    }

    private async Task ReloadContactsAsync()
    {
        if (_selectedPartner is null)
        {
            return;
        }

        _isLoadingContacts = true;
        _error = null;
        try
        {
            _contacts = await _api.GetContactsAsync(_selectedPartner.Id) ?? Array.Empty<ContactDto>();
        }
        catch (AdministrationApiException exception)
        {
            _error = exception.Message;
        }
        catch (HttpRequestException)
        {
            _error = "Não foi possível carregar os contatos. Verifique a conexão e tente novamente.";
        }
        finally
        {
            _isLoadingContacts = false;
        }
    }

    private void BeginPartnerEdit()
    {
        if (_selectedPartner is not { } partner)
        {
            return;
        }

        _error = null;
        _partnerEdit = new PartnerEditDraft(
            partner.Name,
            partner.Address.Street,
            partner.Address.City,
            partner.Address.State);
    }

    private void CancelPartnerEdit() => _partnerEdit = null;

    private async Task SavePartnerAsync()
    {
        if (_selectedPartner is not { } partner || _partnerEdit is not { } edit || _isSavingPartner)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(edit.Name)
            || string.IsNullOrWhiteSpace(edit.Street)
            || string.IsNullOrWhiteSpace(edit.City)
            || edit.State.Trim().Length != 2)
        {
            _error = "Informe o nome, endereço, cidade e a sigla de dois caracteres do estado.";
            return;
        }

        _isSavingPartner = true;
        _error = null;
        _success = null;
        try
        {
            var updated = await _api.PatchPartnerAsync(
                partner.Id,
                new PatchPartnerRequestDto(
                    partner.AccessRevision,
                    edit.Name.Trim(),
                    null,
                    null,
                    new PartnerAddressDto(edit.Street.Trim(), edit.City.Trim(), edit.State.Trim().ToUpperInvariant()),
                    null,
                    null));
            if (updated is not null)
            {
                ReplacePartner(updated);
                _partnerEdit = null;
                _success = "Dados do parceiro atualizados.";
            }
        }
        catch (AdministrationApiException exception)
        {
            _error = exception.StatusCode == 409
                ? "O cadastro foi alterado em outro lugar. Atualize os dados antes de salvar novamente."
                : exception.ValidationErrors.Count > 0 ? string.Join(" ", exception.ValidationErrors) : exception.Message;
        }
        catch (HttpRequestException)
        {
            _error = "Não foi possível salvar o parceiro. Verifique a conexão e tente novamente.";
        }
        finally
        {
            _isSavingPartner = false;
        }
    }

    private void TogglePartnerConfirmation() =>
        _confirmPartnerState = _confirmPartnerState is null
            ? _selectedPartner?.State == "active" ? "inactive" : "active"
            : null;

    private void CancelPartnerConfirmation() => _confirmPartnerState = null;

    private async Task SavePartnerStateAsync()
    {
        if (_selectedPartner is not { } partner || _confirmPartnerState is not { } nextState || _isSavingPartner)
        {
            return;
        }

        _isSavingPartner = true;
        _error = null;
        _success = null;
        try
        {
            var updated = await _api.PatchPartnerAsync(
                partner.Id,
                new PatchPartnerRequestDto(partner.AccessRevision, null, null, null, null, nextState, null));
            if (updated is not null)
            {
                ReplacePartner(updated);
                _confirmPartnerState = null;
                _success = nextState == "inactive"
                    ? "Parceiro desativado. O histórico foi mantido."
                    : "Parceiro reativado.";
            }
        }
        catch (AdministrationApiException exception)
        {
            _error = exception.StatusCode == 409
                ? "O cadastro foi alterado em outro lugar. Atualize a lista antes de tentar novamente."
                : exception.Message;
        }
        catch (HttpRequestException)
        {
            _error = "Não foi possível atualizar o estado do parceiro.";
        }
        finally
        {
            _isSavingPartner = false;
        }
    }

    private void ReplacePartner(PartnerDto partner)
    {
        _selectedPartner = partner;
        _partners = _partners.Select(item => item.Id == partner.Id ? partner : item).ToArray();
    }

    private void BeginContactEdit(ContactDto contact)
    {
        _error = null;
        _editingContactId = contact.Id;
        _contactEditName = contact.Name;
        _contactEditEmail = contact.Email;
        _confirmContactId = null;
    }

    private void CancelContactEdit() => _editingContactId = null;

    private async Task SaveContactAsync(ContactDto contact)
    {
        if (_selectedPartner is not { } partner || _editingContactId != contact.Id || _isSavingContact)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_contactEditName) || !IsValidEmail(_contactEditEmail))
        {
            _error = "Informe o nome e um e-mail válido para o contato.";
            return;
        }

        _isSavingContact = true;
        _error = null;
        _success = null;
        try
        {
            var updated = await _api.PatchContactAsync(
                partner.Id,
                contact.Id,
                new PatchContactRequestDto(
                    contact.AccessRevision,
                    null,
                    _contactEditName.Trim(),
                    _contactEditEmail.Trim(),
                    null,
                    null));
            if (updated is not null)
            {
                ReplaceContact(updated);
                _editingContactId = null;
                _success = "Contato atualizado.";
            }
        }
        catch (AdministrationApiException exception)
        {
            _error = exception.StatusCode == 409
                ? "Este contato foi alterado em outro lugar. Atualize a lista antes de salvar novamente."
                : exception.ValidationErrors.Count > 0 ? string.Join(" ", exception.ValidationErrors) : exception.Message;
        }
        catch (HttpRequestException)
        {
            _error = "Não foi possível salvar o contato. Verifique a conexão e tente novamente.";
        }
        finally
        {
            _isSavingContact = false;
        }
    }

    private void ToggleContactConfirmation(ContactDto contact)
    {
        _error = null;
        if (_confirmContactId == contact.Id)
        {
            _confirmContactId = null;
            _confirmContactState = null;
            return;
        }

        _confirmContactId = contact.Id;
        _confirmContactState = contact.State == "blocked"
            ? _selectedPartner?.State == "active" && contact.EffectiveAccess.HasEffectiveGrants ? "active" : "pending"
            : "blocked";
        _editingContactId = null;
    }

    private void CancelContactConfirmation()
    {
        _confirmContactId = null;
        _confirmContactState = null;
    }

    private async Task SaveContactStateAsync(ContactDto contact)
    {
        if (_selectedPartner is not { } partner
            || _confirmContactId != contact.Id
            || _confirmContactState is not { } nextState
            || _isSavingContact)
        {
            return;
        }

        _isSavingContact = true;
        _error = null;
        _success = null;
        try
        {
            var updated = await _api.PatchContactAsync(
                partner.Id,
                contact.Id,
                new PatchContactRequestDto(contact.AccessRevision, null, null, null, nextState, null));
            if (updated is not null)
            {
                ReplaceContact(updated);
                _confirmContactId = null;
                _confirmContactState = null;
                _success = nextState == "blocked"
                    ? "Contato bloqueado. O histórico foi mantido."
                    : nextState == "active" ? "Contato desbloqueado e ativo." : "Contato desbloqueado como pendente.";
            }
        }
        catch (AdministrationApiException exception)
        {
            _error = exception.StatusCode == 409
                ? "Este contato foi alterado em outro lugar. Atualize a lista antes de tentar novamente."
                : exception.ValidationErrors.Count > 0 ? string.Join(" ", exception.ValidationErrors) : exception.Message;
        }
        catch (HttpRequestException)
        {
            _error = "Não foi possível atualizar o estado do contato.";
        }
        finally
        {
            _isSavingContact = false;
        }
    }

    private void ReplaceContact(ContactDto contact) =>
        _contacts = _contacts.Select(item => item.Id == contact.Id ? contact : item).ToArray();

    private static string PartnerKindName(string kind) => kind == "individual" ? "Pessoa física" : "Pessoa jurídica";

    private static string PartnerDocument(PartnerDto partner) => partner.Kind == "individual"
        ? $"CPF {partner.Cpf}"
        : $"CNPJ {partner.Cnpj}";

    private static string ContactStatusName(string state) => state switch
    {
        "active" => "Ativo",
        "blocked" => "Bloqueado",
        _ => "Pendente"
    };

    private static string ContactStatusClass(string state) => state switch
    {
        "active" => "management-status--active",
        "blocked" => "management-status--inactive",
        _ => "management-status--pending"
    };

    private static bool IsValidEmail(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && System.Net.Mail.MailAddress.TryCreate(value.Trim(), out var address)
        && string.Equals(address.Address, value.Trim(), StringComparison.OrdinalIgnoreCase);

    private sealed class PartnerEditDraft(string name, string street, string city, string state)
    {
        public string Name { get; set; } = name;
        public string Street { get; set; } = street;
        public string City { get; set; } = city;
        public string State { get; set; } = state;
    }
}
