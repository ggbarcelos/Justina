using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.JSInterop;

namespace Justina.Dashboard.Client.Layout;

public partial class MainLayout : LayoutComponentBase
{
    private static readonly TimeSpan LogoutBrowserCleanupTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LogoutRequestTimeout = TimeSpan.FromSeconds(15);

    private static readonly NavigationItem[] InternalNavigationItems =
    [
        new("Início", "/", NavLinkMatch.All),
        new("Atendimentos", "/attendances", NavLinkMatch.Prefix),
        new("Alertas de reunião", "/alerts/meetings", NavLinkMatch.All),
        new("Novo atendimento", "/leads/internal", NavLinkMatch.All),
        new("Parceiros e acessos", "/administration", NavLinkMatch.All),
        new("Equipe interna", "/administration/users", NavLinkMatch.All),
        new("Modelos", "/administration/templates", NavLinkMatch.All),
        new("Notificações", "/notifications/preferences", NavLinkMatch.All)
    ];

    [Inject] private HttpClient Http { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    private SessionSnapshot? _session;
    private bool _isLoading;
    private bool _isLoggingOut;
    private bool _accountMenuOpen;
    private void ToggleAccountMenu() => _accountMenuOpen = !_accountMenuOpen;
    private void CloseAccountMenu() => _accountMenuOpen = false;
    private void HandleAccountMenuKey(KeyboardEventArgs args)
    {
        if (args.Key == "Escape") CloseAccountMenu();
    }
    private string? _logoutError;
    private string? _loadError;
    private bool _wasOnAccessRoute;
    private bool _announceSessionChangeAfterLogin;
    private long _sessionLoadVersion;

    private bool IsAccessRoute => Navigation.ToAbsoluteUri(Navigation.Uri).AbsolutePath.TrimEnd('/')
        is "/login" or "/activate" or "/password-reset";

    private IReadOnlyList<NavigationItem> NavigationItems => InternalNavigationItems;

    protected override async Task OnParametersSetAsync()
    {
        if (IsAccessRoute)
        {
            Interlocked.Increment(ref _sessionLoadVersion);
            _session = null;
            _loadError = null;
            _isLoading = false;
            _wasOnAccessRoute = true;
            _announceSessionChangeAfterLogin = false;
            return;
        }

        if (_wasOnAccessRoute)
        {
            _announceSessionChangeAfterLogin = true;
        }

        _wasOnAccessRoute = false;
        await LoadSessionAsync();
    }

    private Task LoadSessionAsync() => RefreshSessionAsync(_announceSessionChangeAfterLogin);

    private async Task<SessionSnapshot?> RefreshSessionAsync(bool announceLoginTransition)
    {
        var loadVersion = Interlocked.Increment(ref _sessionLoadVersion);
        _isLoading = true;
        _loadError = null;
        try
        {
            using var request = CreateRequest(HttpMethod.Get, "api/v1/auth/session");
            using var response = await Http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (loadVersion != Interlocked.Read(ref _sessionLoadVersion))
                {
                    return null;
                }

                _session = null;
                _announceSessionChangeAfterLogin = false;
                NavigateToLogin();
                await ClearPushAfterSessionLossAsync();
                return null;
            }

            response.EnsureSuccessStatusCode();
            var session = await response.Content.ReadFromJsonAsync<SessionSnapshot>();
            if (session is null || !string.Equals(session.Audience, "internal", StringComparison.OrdinalIgnoreCase))
            {
                if (loadVersion != Interlocked.Read(ref _sessionLoadVersion))
                {
                    return null;
                }

                _session = null;
                _announceSessionChangeAfterLogin = false;
                NavigateToLogin();
                await ClearPushAfterSessionLossAsync();
                return null;
            }

            if (loadVersion != Interlocked.Read(ref _sessionLoadVersion))
            {
                return null;
            }

            _session = session;
            // Push preferences are optional and may require several network requests.
            // Do not hold the whole dashboard behind that background refresh.
            _ = SetPushSessionAsync(session.User.Id);
            if (announceLoginTransition)
            {
                _announceSessionChangeAfterLogin = false;
                _ = PublishSessionChangeAsync("session-changed");
            }

            return session;
        }
        catch (HttpRequestException)
        {
            if (loadVersion != Interlocked.Read(ref _sessionLoadVersion))
            {
                return null;
            }

            _session = null;
            _loadError = "Não foi possível validar sua sessão. Verifique a conexão e tente novamente.";
            return null;
        }
        catch (TaskCanceledException)
        {
            if (loadVersion != Interlocked.Read(ref _sessionLoadVersion))
            {
                return null;
            }

            _session = null;
            _loadError = "A validação da sessão demorou mais que o esperado.";
            return null;
        }
        finally
        {
            if (loadVersion == Interlocked.Read(ref _sessionLoadVersion))
            {
                _isLoading = false;
            }
        }
    }

    private async Task LogoutAsync()
    {
        if (_isLoggingOut)
        {
            return;
        }

        _isLoggingOut = true;
        _logoutError = null;
        var logoutConfirmed = false;
        string? pendingRevocationMarker = null;
        var pendingRevocationPersisted = false;
        try
        {
            var cleanup = await PreparePushLogoutAsync();
            pendingRevocationMarker = cleanup?.PendingRevocationMarker;
            pendingRevocationPersisted = cleanup?.PendingRevocationPersisted == true;
            using var logoutTimeout = new CancellationTokenSource(LogoutRequestTimeout);
            using var csrfRequest = CreateRequest(HttpMethod.Get, "api/v1/auth/csrf");
            using var csrfResponse = await Http.SendAsync(csrfRequest, logoutTimeout.Token);
            csrfResponse.EnsureSuccessStatusCode();
            var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfSnapshot>();
            if (string.IsNullOrWhiteSpace(csrf?.Token))
            {
                throw new HttpRequestException("A CSRF token was not returned.");
            }

            using var logoutRequest = CreateRequest(HttpMethod.Post, "api/v1/auth/logout");
            logoutRequest.Headers.Add("X-CSRF-Token", csrf.Token);
            using var logoutResponse = await Http.SendAsync(logoutRequest, logoutTimeout.Token);
            logoutResponse.EnsureSuccessStatusCode();
            logoutConfirmed = true;
            await PublishSessionChangeAsync("logout");
            await ConfirmRemoteLogoutAsync(pendingRevocationMarker);
        }
        catch (HttpRequestException)
        {
            // Session details are held only in this layout and cleared below even if the
            // browser cannot reach the host to revoke the server-side ticket.
        }
        catch (TaskCanceledException)
        {
            // Keep local state cleared when the logout request times out.
        }
        finally
        {
            _isLoggingOut = false;
            if (!logoutConfirmed && !pendingRevocationPersisted)
            {
                _logoutError = "Não foi possível confirmar a revogação nem salvar uma pendência neste navegador. Mantenha esta sessão aberta, conecte-se à internet e tente sair novamente antes de entrar em outra conta.";
            }
            else
            {
                _session = null;
                _loadError = null;
                _announceSessionChangeAfterLogin = false;
                Navigation.NavigateTo(logoutConfirmed ? "/login" : "/login?pushRevocation=unconfirmed", replace: true);
            }
        }
    }

    private async Task SetPushSessionAsync(Guid userId)
    {
        try
        {
            await JS.InvokeVoidAsync("justinaPush.setSession", userId.ToString("D"));
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException)
        {
            // Session validation remains authoritative when browser push APIs are unavailable.
        }
    }

    private async Task<PushLogoutCleanup?> PreparePushLogoutAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(LogoutBrowserCleanupTimeout);
            return await JS.InvokeAsync<PushLogoutCleanup>("justinaPush.endSession", timeout.Token);
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException or OperationCanceledException)
        {
            // The server-side logout revokes session-bound subscriptions; browser cleanup must not hold it up.
            return null;
        }
    }

    private async Task ConfirmRemoteLogoutAsync(string? pendingRevocationMarker)
    {
        try
        {
            using var timeout = new CancellationTokenSource(LogoutBrowserCleanupTimeout);
            await JS.InvokeVoidAsync(
                "justinaPush.confirmRemoteLogout",
                timeout.Token,
                pendingRevocationMarker);
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException or OperationCanceledException)
        {
            // Logout was already confirmed by the API. Keep local browser cleanup best-effort.
        }
    }

    private async Task ClearPushAfterSessionLossAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(LogoutBrowserCleanupTimeout);
            await JS.InvokeVoidAsync("justinaPush.takeOverSession", timeout.Token);
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException or OperationCanceledException)
        {
            // Keep the page fail-closed if the worker bridge is unavailable.
        }
    }

    private async Task PublishSessionChangeAsync(string change)
    {
        try
        {
            await JS.InvokeVoidAsync("justinaSessionChange.publish", change);
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException)
        {
            // Session and local UI cleanup must still complete when browser signaling is unavailable.
        }
    }

    private void NavigateToLogin()
    {
        var current = Navigation.ToAbsoluteUri(Navigation.Uri);
        var returnUrl = current.PathAndQuery;
        var loginUri = "/login?returnUrl=" + Uri.EscapeDataString(returnUrl);
        Navigation.NavigateTo(loginUri, replace: true);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        request.SetBrowserRequestMode(BrowserRequestMode.SameOrigin);
        request.SetBrowserRequestCredentials(BrowserRequestCredentials.SameOrigin);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        return request;
    }

    private sealed record NavigationItem(string Label, string Path, NavLinkMatch Match);

    private sealed record SessionSnapshot(
        SessionUserSnapshot User,
        string Audience,
        string? PermissionsVersion,
        DateTimeOffset ExpiresAt,
        [property: JsonPropertyName("visibleMenus")] IReadOnlyList<string>? VisibleMenus);

    private sealed record SessionUserSnapshot(Guid Id, string Email, string? Name);

    private sealed record CsrfSnapshot([property: JsonPropertyName("token")] string Token);

    private sealed record PushLogoutCleanup(
        bool RemoteRevocationConfirmed,
        string? PendingRevocationMarker,
        bool PendingRevocationPersisted,
        bool HardBlocked);
}
