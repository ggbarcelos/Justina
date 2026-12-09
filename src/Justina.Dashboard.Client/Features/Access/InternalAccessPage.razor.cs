using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.JSInterop;

namespace Justina.Dashboard.Client.Features.Access;

public partial class InternalAccessPage : ComponentBase, IAsyncDisposable
{
    [Inject] private HttpClient Http { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    private readonly LoginInput _loginModel = new();
    private readonly RecoveryInput _recoveryModel = new();
    private readonly PasswordInput _passwordModel = new();
    private InternalAccessScreen _screen = InternalAccessScreen.Login;
    private string _token = string.Empty;
    private string _returnUrl = "/";
    private string? _message;
    private bool _messageIsError;
    private bool _busy;
    private bool _completed;
    private bool _removingTokenFromUrl;
    private bool _pushRevocationUnconfirmed;

    private string DocumentTitle => _screen switch
    {
        InternalAccessScreen.Activate => "Ativar conta — Justina",
        InternalAccessScreen.Recovery => "Recuperar acesso — Justina",
        InternalAccessScreen.Reset => "Redefinir senha — Justina",
        _ => "Entrar — Justina"
    };

    private string CredentialHeading => _screen == InternalAccessScreen.Activate
        ? "Ativar conta interna"
        : "Redefinir senha";

    private string CredentialIntro => _screen == InternalAccessScreen.Activate
        ? "Crie uma senha para a conta interna provisionada pelo administrador."
        : "Confirme seu e-mail e escolha uma nova senha para continuar usando a conta interna.";

    private string NoticeClass => _messageIsError
        ? "internal-access__notice--error"
        : "internal-access__notice--success";

    private string NoticeRole => _messageIsError ? "alert" : "status";
    private string NoticeLive => _messageIsError ? "assertive" : "polite";

    protected override void OnInitialized()
    {
        var uri = Navigation.ToAbsoluteUri(Navigation.Uri);
        _screen = GetScreen(uri);
        if (_screen == InternalAccessScreen.Login)
        {
            _returnUrl = GetSafeReturnUrl(ReadQueryValue(uri.Query, "returnUrl"));
            _pushRevocationUnconfirmed = string.Equals(
                ReadQueryValue(uri.Query, "pushRevocation"), "unconfirmed", StringComparison.Ordinal);
        }

        if (_screen is InternalAccessScreen.Activate or InternalAccessScreen.Reset)
        {
            _token = ReadQueryValue(uri.Query, "token") ?? string.Empty;
            if (!string.IsNullOrEmpty(uri.Query))
            {
                // Keep the one-time credential in this component only after the link is opened.
                _removingTokenFromUrl = true;
                Navigation.NavigateTo(uri.AbsolutePath, replace: true);
            }
        }

        Navigation.LocationChanged += HandleLocationChanged;
    }

    private bool _useCode, _codeSent;
    private string _code = string.Empty;

    private void SelectMethod(bool code)
    {
        _useCode = code;
        _codeSent = false;
        _code = _loginModel.Password = string.Empty;
        _message = null;
    }

    private Task RequestCodeAsync() => RunCodeCommandAsync(verify: false);
    private Task SubmitCodeAsync() => RunCodeCommandAsync(_codeSent);

    private async Task RunCodeCommandAsync(bool verify)
    {
        if (_busy) return;
        _busy = true;
        _message = null;
        _messageIsError = true;
        try
        {
            if (verify && !await JS.InvokeAsync<bool>("justinaPush.retryPendingRevocation"))
            {
                _message = "Conecte-se à internet para confirmar a saída anterior.";
                return;
            }

            using var response = await PostJsonAsync(verify ? "api/v1/auth/internal-code/verify" : "api/v1/auth/internal-code/request",
                new { email = _loginModel.Email.Trim(), code = verify ? _code : null });
            if (verify && response.StatusCode == HttpStatusCode.OK)
            {
                try { await JS.InvokeVoidAsync("justinaSessionChange.publish", "session-changed"); }
                catch (JSException) { }
                Navigation.NavigateTo(_returnUrl);
            }
            else if (!verify && response.StatusCode == HttpStatusCode.Accepted)
            {
                _codeSent = true;
                _messageIsError = false;
                _message = "Se a conta estiver ativa, você receberá um código por e-mail.";
            }
            else
            {
                _message = await GetCommandErrorAsync(response, verify
                    ? "Código inválido ou expirado. Confira o código ou solicite outro."
                    : "Não foi possível solicitar o código. Tente novamente.");
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JSException)
        {
            _message = "Não foi possível acessar. Verifique sua conexão e tente novamente.";
        }
        finally { _code = string.Empty; _busy = false; }
    }

    private async Task SubmitLoginAsync()
    {
        _message = null;
        _busy = true;
        try
        {
            if (!await JS.InvokeAsync<bool>("justinaPush.retryPendingRevocation"))
            {
                _message = "A revogação da sessão anterior ainda não foi confirmada. Conecte-se à internet e tente novamente antes de entrar em outra conta.";
                _messageIsError = true;
                return;
            }
            using var response = await PostJsonAsync("api/v1/auth/internal/login", new
            {
                email = _loginModel.Email.Trim(),
                password = _loginModel.Password
            });

            if (response.StatusCode == HttpStatusCode.OK)
            {
                Navigation.NavigateTo(_returnUrl);
            }
            else if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _message = "E-mail ou senha incorretos. Confira os dados e tente novamente.";
                _messageIsError = true;
            }
            else
            {
                _message = await GetCommandErrorAsync(response, "Não foi possível entrar agora. Tente novamente.");
                _messageIsError = true;
            }
        }
        catch (HttpRequestException)
        {
            _message = "Não foi possível conectar. Verifique sua conexão e tente novamente.";
            _messageIsError = true;
        }
        catch (TaskCanceledException)
        {
            _message = "A solicitação demorou mais que o esperado. Tente novamente.";
            _messageIsError = true;
        }
        catch (JSException)
        {
            _message = "Não foi possível confirmar a revogação da sessão anterior neste navegador. Tente novamente.";
            _messageIsError = true;
        }
        finally
        {
            _loginModel.Password = string.Empty;
            _busy = false;
        }
    }

    private async Task SubmitRecoveryAsync()
    {
        _message = null;
        _busy = true;
        try
        {
            using var response = await PostJsonAsync("api/v1/auth/internal/password-recovery", new
            {
                email = _recoveryModel.Email.Trim()
            });

            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                _message = "Se houver uma conta interna ativa para este e-mail, você receberá um link para redefinir a senha.";
                _messageIsError = false;
            }
            else
            {
                _message = await GetCommandErrorAsync(response, "Não foi possível solicitar a recuperação agora. Tente novamente.");
                _messageIsError = true;
            }
        }
        catch (HttpRequestException)
        {
            _message = "Não foi possível conectar. Verifique sua conexão e tente novamente.";
            _messageIsError = true;
        }
        catch (TaskCanceledException)
        {
            _message = "A solicitação demorou mais que o esperado. Tente novamente.";
            _messageIsError = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task SubmitPasswordAsync()
    {
        _message = null;
        if (_screen == InternalAccessScreen.Reset && string.IsNullOrWhiteSpace(_passwordModel.Email))
        {
            _message = "Informe o e-mail da conta para redefinir a senha.";
            _messageIsError = true;
            return;
        }
        _busy = true;
        var submittedScreen = _screen;
        try
        {
            var endpoint = submittedScreen == InternalAccessScreen.Activate
                ? "api/v1/auth/internal/activate"
                : "api/v1/auth/internal/password-reset";
            object payload = submittedScreen == InternalAccessScreen.Activate
                ? new { token = _token, newPassword = _passwordModel.NewPassword }
                : new { email = _passwordModel.Email!.Trim(), token = _token, newPassword = _passwordModel.NewPassword };

            using var response = await PostJsonAsync(endpoint, payload);
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                _completed = true;
                _message = submittedScreen == InternalAccessScreen.Activate
                    ? "Sua conta foi ativada. Entre com seu e-mail e a senha que acabou de criar."
                    : "Sua senha foi redefinida. Entre com seu e-mail e a nova senha.";
                _messageIsError = false;
                _token = string.Empty;
                Navigation.NavigateTo(submittedScreen == InternalAccessScreen.Activate ? "/activate" : "/password-reset", replace: true);
            }
            else
            {
                _message = response.StatusCode == HttpStatusCode.TooManyRequests
                    ? await GetCommandErrorAsync(response, "Não foi possível alterar a senha agora. Tente novamente.")
                    : submittedScreen == InternalAccessScreen.Activate
                        ? "Confira a senha e tente novamente. Se o link tiver expirado, peça ao administrador para enviar outro."
                        : "Não foi possível redefinir a senha. Confira os dados e solicite outro link se necessário.";
                _messageIsError = true;
            }
        }
        catch (HttpRequestException)
        {
            _message = "Não foi possível conectar. Verifique sua conexão e tente novamente.";
            _messageIsError = true;
        }
        catch (TaskCanceledException)
        {
            _message = "A solicitação demorou mais que o esperado. Tente novamente.";
            _messageIsError = true;
        }
        finally
        {
            _passwordModel.NewPassword = string.Empty;
            _passwordModel.ConfirmPassword = string.Empty;
            _busy = false;
        }
    }

    private void ShowRecovery()
    {
        _screen = InternalAccessScreen.Recovery;
        _message = null;
        _messageIsError = false;
        _recoveryModel.Email = _loginModel.Email;
    }

    private void ReturnToLogin()
    {
        _screen = InternalAccessScreen.Login;
        _completed = false;
        _message = null;
        _messageIsError = false;
        _token = string.Empty;
        Navigation.NavigateTo("/login", replace: true);
    }

    private async void HandleLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        try
        {
            await InvokeAsync(() =>
            {
                var uri = Navigation.ToAbsoluteUri(args.Location);
                var nextScreen = GetScreen(uri);
                var screenChanged = nextScreen != _screen;

                if (nextScreen == InternalAccessScreen.Login)
                {
                    _returnUrl = GetSafeReturnUrl(ReadQueryValue(uri.Query, "returnUrl"));
                }

                if (screenChanged)
                {
                    _screen = nextScreen;
                    if (nextScreen == InternalAccessScreen.Activate) _passwordModel.Email = null;
                    _completed = false;
                    _message = null;
                    _messageIsError = false;
                }

                if (_removingTokenFromUrl && nextScreen == _screen && string.IsNullOrEmpty(uri.Query))
                {
                    // The token is already in component memory; this is the URL cleanup navigation.
                    _removingTokenFromUrl = false;
                }
                else if ((nextScreen is InternalAccessScreen.Activate or InternalAccessScreen.Reset) && !string.IsNullOrEmpty(uri.Query))
                {
                    var nextToken = ReadQueryValue(uri.Query, "token") ?? string.Empty;
                    if (!string.Equals(_token, nextToken, StringComparison.Ordinal))
                    {
                        _completed = false;
                        _message = null;
                        _messageIsError = false;
                    }

                    _token = nextToken;
                    _removingTokenFromUrl = true;
                    Navigation.NavigateTo(uri.AbsolutePath, replace: true);
                }
                else
                {
                    _token = string.Empty;
                    _removingTokenFromUrl = false;
                }

                _passwordModel.NewPassword = string.Empty;
                _passwordModel.ConfirmPassword = string.Empty;
                StateHasChanged();
            });
        }
        catch (Exception exception)
        {
            await DispatchExceptionAsync(exception);
        }
    }

    private static InternalAccessScreen GetScreen(Uri uri) => uri.AbsolutePath.TrimEnd('/').ToLowerInvariant() switch
    {
        "/activate" => InternalAccessScreen.Activate,
        "/password-reset" => InternalAccessScreen.Reset,
        _ => InternalAccessScreen.Login
    };

    private string GetSafeReturnUrl(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)
            || candidate.Length > 2048
            || candidate[0] != '/'
            || candidate.StartsWith("//", StringComparison.Ordinal)
            || candidate.Contains('\\')
            || candidate.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || candidate.Any(char.IsControl))
        {
            return "/";
        }

        var appOrigin = new Uri(Navigation.BaseUri);
        if (!Uri.TryCreate(appOrigin, candidate, out var target)
            || !string.Equals(target.Scheme, appOrigin.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(target.Authority, appOrigin.Authority, StringComparison.OrdinalIgnoreCase))
        {
            return "/";
        }

        return candidate;
    }

    private async Task<HttpResponseMessage> PostJsonAsync<TPayload>(string path, TPayload payload)
    {
        using var csrfRequest = CreateRequest(HttpMethod.Get, "api/v1/auth/csrf");
        using var csrfResponse = await Http.SendAsync(csrfRequest);
        csrfResponse.EnsureSuccessStatusCode();
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfResponse>();
        if (string.IsNullOrWhiteSpace(csrf?.Token))
        {
            throw new HttpRequestException("A CSRF token was not returned.");
        }

        using var request = CreateRequest(HttpMethod.Post, path);
        request.Content = JsonContent.Create(payload);
        request.Headers.Add("X-CSRF-Token", csrf.Token);
        return await Http.SendAsync(request);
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

    private static async Task<string> GetCommandErrorAsync(HttpResponseMessage response, string fallback)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = response.Headers.RetryAfter?.Delta;
            var waitText = retryAfter is null
                ? "alguns minutos"
                : retryAfter.Value.TotalMinutes >= 1
                    ? $"{Math.Ceiling(retryAfter.Value.TotalMinutes)} minuto(s)"
                    : $"{Math.Max(1, Math.Ceiling(retryAfter.Value.TotalSeconds))} segundo(s)";
            return $"Muitas tentativas. Aguarde {waitText} e tente novamente.";
        }

        return fallback;
    }

    private static string? ReadQueryValue(string query, string key)
    {
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var values = part.Split('=', 2);
            var name = Uri.UnescapeDataString(values[0].Replace('+', ' '));
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                return values.Length == 2
                    ? Uri.UnescapeDataString(values[1].Replace('+', ' '))
                    : string.Empty;
            }
        }

        return null;
    }

    public ValueTask DisposeAsync()
    {
        Navigation.LocationChanged -= HandleLocationChanged;
        _token = string.Empty;
        _loginModel.Password = string.Empty;
        _passwordModel.NewPassword = string.Empty;
        _passwordModel.ConfirmPassword = string.Empty;
        return ValueTask.CompletedTask;
    }

    private sealed record CsrfResponse([property: JsonPropertyName("token")] string Token);

    private sealed class LoginInput
    {
        [Required(ErrorMessage = "Informe seu e-mail.")]
        [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
        [StringLength(320, ErrorMessage = "O e-mail deve ter até 320 caracteres.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe sua senha.")]
        public string Password { get; set; } = string.Empty;
    }

    private sealed class RecoveryInput
    {
        [Required(ErrorMessage = "Informe seu e-mail.")]
        [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
        [StringLength(320, ErrorMessage = "O e-mail deve ter até 320 caracteres.")]
        public string Email { get; set; } = string.Empty;
    }

    private sealed class PasswordInput
    {
        [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
        [StringLength(320, ErrorMessage = "O e-mail deve ter até 320 caracteres.")]
        public string? Email { get; set; }

        [Required(ErrorMessage = "Informe uma nova senha.")]
        [StringLength(256, ErrorMessage = "A senha deve ter até 256 caracteres.")]
        public string NewPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "Confirme sua nova senha.")]
        [Compare(nameof(NewPassword), ErrorMessage = "As senhas não coincidem.")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    private enum InternalAccessScreen
    {
        Login,
        Activate,
        Recovery,
        Reset
    }
}
