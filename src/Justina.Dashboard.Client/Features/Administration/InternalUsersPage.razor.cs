using System.Net.Http;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Administration;

public partial class InternalUsersPage : ComponentBase
{
    [Inject] private HttpClient Http { get; set; } = default!;
    private AdministrationApiClient _api = default!;
    private IReadOnlyList<InternalUserDto> _users = [];
    private InternalUserDto? _selected;
    private string _newName = "", _newEmail = "", _editName = "";
    private string? _error, _success;
    private bool _loading, _loadFailed, _busy, _lawyer, _commercial;
    private bool _newLawyer, _newCommercial;
    private bool _canManage;
    private string _newLevel = "member", _editLevel = "member";
    private int _page = 1, _total;

    protected override async Task OnInitializedAsync()
    {
        _api = new AdministrationApiClient(Http);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _loadFailed = false;
        try
        {
            _canManage = (await _api.GetAdministrativeAccessAsync())?.CanManage == true;
            var page = await _api.GetInternalUsersAsync(_page);
            if (page is null) throw new HttpRequestException();
            _users = page.Items;
            _total = page.TotalCount;
            _selected = null;
        }
        catch (AdministrationApiException exception) { _error = Message(exception.StatusCode); _loadFailed = true; }
        catch (HttpRequestException) { _error = "Não foi possível conectar ao servidor. Tente novamente."; _loadFailed = true; }
        finally { _loading = false; }
    }

    private Task ReloadAsync() { _error = null; _success = null; return LoadAsync(); }
    private async Task PreviousAsync() { if (_page > 1) { _page--; await ReloadAsync(); } }
    private async Task NextAsync() { if (_page * 50 < _total) { _page++; await ReloadAsync(); } }
    private void Select(InternalUserDto user)
    {
        _selected = user;
        _editName = user.Name;
        _editLevel = user.IsSuperadmin ? "superadmin" : user.IsAdministrator ? "administrator" : "member";
        _lawyer = user.Profiles?.Contains("lawyer") == true;
        _commercial = user.Profiles?.Contains("commercial") == true;
        _error = _success = null;
    }
    private void Close() => _selected = null;

    private async Task CreateAsync()
    {
        if (string.IsNullOrWhiteSpace(_newName) || string.IsNullOrWhiteSpace(_newEmail)) { _error = "Informe nome e e-mail."; return; }
        await RunAsync(async () =>
        {
            var profiles = new List<string>();
            if (_newLawyer) profiles.Add("lawyer");
            if (_newCommercial) profiles.Add("commercial");
            var created = await _api.CreateInternalUserAsync(_newName.Trim(), _newEmail.Trim(), profiles.ToArray(), level: _canManage ? _newLevel : null);
            if (created is null) throw new HttpRequestException();
            _newName = _newEmail = "";
            _newLevel = "member";
            _newLawyer = _newCommercial = false;
            _page = 1;
            return "Convite solicitado. A pessoa poderá ativar o acesso pelo e-mail recebido.";
        });
    }

    private async Task SaveAdministrativeAccessAsync()
    {
        if (!_canManage || _selected is not { IsBootstrap: false } user) return;
        await RunAsync(async () =>
        {
            await _api.SetAdministrativeAccessAsync(user.Id, user.Revision, _editLevel);
            return "Nível de acesso atualizado. A pessoa deverá entrar novamente.";
        });
    }

    private async Task SaveNameAsync()
    {
        if (_selected is not { } user) return;
        if (string.IsNullOrWhiteSpace(_editName)) { _error = "Informe o nome da pessoa."; return; }
        await RunAsync(async () =>
        {
            if (await _api.PatchInternalUserAsync(user.Id, user.Revision, _editName.Trim(), null) is null) throw new HttpRequestException();
            return "Nome atualizado.";
        });
    }

    private async Task SaveProfilesAsync()
    {
        if (_selected is not { } user) return;
        var profiles = new List<string>();
        if (_lawyer) profiles.Add("lawyer");
        if (_commercial) profiles.Add("commercial");
        await RunAsync(async () =>
        {
            if (await _api.SetInternalUserProfilesAsync(user.Id, user.Revision, profiles.ToArray()) is null) throw new HttpRequestException();
            return "Perfis atualizados.";
        });
    }

    private async Task ChangeStateAsync()
    {
        if (_selected is not { } user) return;
        var state = user.State == "active" ? "blocked" : "active";
        await RunAsync(async () =>
        {
            if (await _api.PatchInternalUserAsync(user.Id, user.Revision, null, state) is null) throw new HttpRequestException();
            return state == "blocked" ? "Acesso bloqueado." : "Acesso desbloqueado. Será necessário entrar novamente.";
        });
    }

    private async Task ResendAsync()
    {
        if (_selected is not { } user) return;
        await RunAsync(async () =>
        {
            if (await _api.ResendInternalActivationAsync(user.Id, user.Revision) is null) throw new HttpRequestException();
            return "Novo convite solicitado.";
        });
    }

    private async Task RunAsync(Func<Task<string>> action)
    {
        if (_busy) return;
        _busy = true;
        _error = _success = null;
        try { var message = await action(); await LoadAsync(); if (!_loadFailed) _success = message; }
        catch (AdministrationApiException exception)
        {
            _error = exception.StatusCode == 409 && exception.ValidationErrors.Count > 0
                ? string.Join(" ", exception.ValidationErrors)
                : Message(exception.StatusCode);
        }
        catch (HttpRequestException) { _error = "Não foi possível concluir a ação. Verifique a conexão e tente novamente."; }
        finally { _busy = false; }
    }

    private static string Message(int status) => status switch
    {
        401 => "Sua sessão terminou. Entre novamente para continuar.",
        403 => "Somente administradores podem gerenciar a equipe interna.",
        409 => "Os dados mudaram ou a operação não está disponível. Atualize a lista e tente novamente.",
        400 => "Confira os dados informados e a situação da conta.",
        404 => "Pessoa não encontrada. Atualize a lista.",
        _ => "Não foi possível concluir a ação. Tente novamente."
    };
    private static string StateName(string state) => state switch
    {
        "active" => "Ativo", "blocked" => "Bloqueado", "invited" => "Convite pendente", "pending" => "Pendente", _ => "Estado indisponível"
    };
}
