using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.JSInterop;

namespace Justina.Partner.Client.Layout;

public partial class MainLayout : LayoutComponentBase
{
    private static readonly TimeSpan LogoutBrowserCleanupTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LogoutRequestTimeout = TimeSpan.FromSeconds(15);

    private static readonly PartnerMenu[] PartnerMenus =
    [
        new("leads", "Novo atendimento", "/leads"),
        new("notifications", "Notificações", "/notifications/preferences"),
        new("meetings", "Reuniões", "/meetings"),
        new("proposals", "Propostas", "/proposals"),
        new("minutes", "Atas", "/minutes"),
        new("pre-contracts", "Pré-contratos", "/pre-contracts"),
        new("documents", "Documentos", "/documents")
    ];

    [Inject] private HttpClient Http { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    private SessionSnapshot? _session;
    private bool _isLoading;
    private bool _isLoggingOut;
    private string? _logoutError;
    private string? _loadError;
    private bool _wasOnAccessRoute;
    private bool _announceSessionChangeAfterLogin;
    private long _sessionLoadVersion;

    private bool IsAccessRoute => Navigation.ToAbsoluteUri(Navigation.Uri).AbsolutePath.TrimEnd('/') == "/login";

    private IReadOnlyList<PartnerMenu> NavigationItems => _session is null
        ? Array.Empty<PartnerMenu>()
        : _session.VisibleMenus is { } visibleMenus
            ? PartnerMenus.Where(menu => menu.Key == "notifications"
                || visibleMenus.Contains(menu.Key, StringComparer.Ordinal)).ToArray()
            : [PartnerMenus[1]];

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
                return null;
            }

            response.EnsureSuccessStatusCode();
            var session = await response.Content.ReadFromJsonAsync<SessionSnapshot>();
            if (session is null || !string.Equals(session.Audience, "partner", StringComparison.OrdinalIgnoreCase))
            {
                if (loadVersion != Interlocked.Read(ref _sessionLoadVersion))
                {
                    return null;
                }

                _session = null;
                _announceSessionChangeAfterLogin = false;
                NavigateToLogin();
                return null;
            }

            if (loadVersion != Interlocked.Read(ref _sessionLoadVersion))
            {
                return null;
            }

            _session = session;
            // Rendering the authenticated shell must not wait for optional push setup.
            // Push reconciliation can make several network requests and should not
            // leave a successfully authenticated partner on the loading screen.
            _isLoading = false;
            await InvokeAsync(StateHasChanged);
            await InitializePushSessionAsync(session.User.Id);
            if (announceLoginTransition)
            {
                _announceSessionChangeAfterLogin = false;
                await PublishSessionChangeAsync("session-changed");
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
            try
            {
                using var timeout = new CancellationTokenSource(LogoutBrowserCleanupTimeout);
                var cleanup = await JS.InvokeAsync<PushLogoutCleanup>("justinaPartnerPush.endSession", timeout.Token);
                pendingRevocationMarker = cleanup.PendingRevocationMarker;
                pendingRevocationPersisted = cleanup.PendingRevocationPersisted;
            }
            catch (Exception exception) when (exception is JSException or InvalidOperationException or OperationCanceledException)
            {
                // Logout still proceeds if browser cleanup is unavailable or slow.
            }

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
            // The contact's session details are held only here and cleared below even if the
            // browser cannot reach the host to revoke its server-side ticket.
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
                Navigation.NavigateTo(logoutConfirmed
                    ? "/login"
                    : "/login?pushRevocation=unconfirmed", replace: true);
            }
        }
    }

    private async Task InitializePushSessionAsync(Guid accountId)
    {
        try
        {
            await JS.InvokeVoidAsync("justinaPartnerPush.setSession", accountId.ToString("D"));
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException)
        {
            // Push is optional; session validation and the Partner area remain usable without it.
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

    private async Task ConfirmRemoteLogoutAsync(string? pendingRevocationMarker)
    {
        try
        {
            using var timeout = new CancellationTokenSource(LogoutBrowserCleanupTimeout);
            await JS.InvokeVoidAsync(
                "justinaPartnerPush.confirmRemoteLogout",
                timeout.Token,
                pendingRevocationMarker);
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException or OperationCanceledException)
        {
            // Logout was already confirmed by the API. Keep local browser cleanup best-effort.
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

    private sealed record PartnerMenu(string Key, string Label, string Path);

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
