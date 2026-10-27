using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace Justina.Partner.Client.Features.Access;

public partial class PartnerAccessPage : ComponentBase, IAsyncDisposable
{
    private const string PartnerLoginPath = "/login";

    [Inject] private HttpClient Http { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    private readonly EmailInput _requestModel = new();
    private readonly VerificationInput _verificationModel = new();
    private bool _showCode;
    private bool _verified;
    private bool _busy;
    private string _returnUrl = "/";
    private string? _message;
    private bool _messageIsError;

    private string NoticeClass => _messageIsError
        ? "partner-access__notice--error"
        : "partner-access__notice--success";

    private string NoticeRole => _messageIsError ? "alert" : "status";
    private string NoticeLive => _messageIsError ? "assertive" : "polite";

    protected override void OnInitialized()
    {
        var uri = Navigation.ToAbsoluteUri(Navigation.Uri);
        SetReturnUrl(uri);
        if (TryInitializeCodeEntryFromLink(uri))
        {
            // Keep the address out of browser history after pre-filling the verification form.
            Navigation.NavigateTo(PartnerLoginPath, replace: true);
        }

        Navigation.LocationChanged += HandleLocationChanged;
    }

    private bool TryInitializeCodeEntryFromLink(Uri uri)
    {
        var step = PartnerAccessReturnNavigation.ReadQueryValue(uri.Query, "step");
        var email = PartnerAccessReturnNavigation.ReadQueryValue(uri.Query, "email");
        if (!string.Equals(step, "code", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(email)
            || email.Length > 320
            || email.Any(char.IsControl)
            || !new EmailAddressAttribute().IsValid(email))
        {
            return false;
        }

        _verificationModel.Email = email;
        _showCode = true;
        return true;
    }

    private async Task SubmitInitialRequestAsync()
    {
        await RequestCodeAsync(_requestModel.Email.Trim(), isRetry: false);
    }

    private Task RequestAnotherCodeAsync()
    {
        return RequestCodeAsync(_verificationModel.Email.Trim(), isRetry: true);
    }

    private void ContinueToPartnerArea()
    {
        Navigation.NavigateTo(_returnUrl);
    }

    private async Task RequestCodeAsync(string email, bool isRetry)
    {
        _message = null;
        _busy = true;
        _verificationModel.Code = string.Empty;
        try
        {
            using var response = await PostJsonAsync("api/v1/auth/partner-code/request", new { email });
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                _verificationModel.Email = email;
                _showCode = true;
                _verified = false;
                _message = isRetry
                    ? "Se este e-mail estiver cadastrado e ativo, um novo código será enviado. O código anterior deixa de funcionar."
                    : "Se este e-mail estiver cadastrado e ativo, um código será enviado. Confira sua caixa de entrada.";
                _messageIsError = false;
            }
            else if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _message = "Este e-mail não está cadastrado na área de parceiros. Confira o endereço ou entre em contato com a equipe responsável.";
                _messageIsError = true;
            }
            else
            {
                _message = await GetCommandErrorAsync(response, "Não foi possível solicitar um código agora. Tente novamente.");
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
            _busy = false;
        }
    }

    private async Task SubmitVerificationAsync(EditContext editContext)
    {
        _message = null;
        var valid = await editContext.ValidateAsync();
        var submittedCode = _verificationModel.Code;
        _verificationModel.Code = string.Empty;
        if (!valid)
        {
            return;
        }

        _busy = true;
        try
        {
            if (!await JS.InvokeAsync<bool>("justinaPartnerPush.retryPendingRevocation"))
            {
                _message = "A revogação da sessão anterior ainda não foi confirmada. Conecte-se à internet e tente novamente antes de entrar em outra conta.";
                _messageIsError = true;
                return;
            }
            using var response = await PostJsonAsync("api/v1/auth/partner-code/verify", new
            {
                email = _verificationModel.Email.Trim(),
                code = submittedCode
            });

            if (response.StatusCode == HttpStatusCode.OK)
            {
                _verified = true;
                _message = "Código confirmado. Sua sessão da área parceira está ativa neste dispositivo.";
                _messageIsError = false;
                await PublishSessionChangeAsync();
            }
            else if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _message = "O código é inválido ou expirou. Solicite outro código e tente novamente.";
                _messageIsError = true;
            }
            else
            {
                _message = await GetCommandErrorAsync(response, "Não foi possível confirmar o código. Confira os dados e tente novamente.");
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
            _verificationModel.Code = string.Empty;
            _busy = false;
        }
    }

    private void ChangeEmail()
    {
        _requestModel.Email = _verificationModel.Email;
        _verificationModel.Code = string.Empty;
        _showCode = false;
        _verified = false;
        _message = null;
        _messageIsError = false;
    }

    private async void HandleLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        try
        {
            await InvokeAsync(() =>
            {
                SetReturnUrl(Navigation.ToAbsoluteUri(args.Location));
                _verificationModel.Code = string.Empty;
                StateHasChanged();
            });
        }
        catch (Exception exception)
        {
            await DispatchExceptionAsync(exception);
        }
    }

    private void SetReturnUrl(Uri uri)
    {
        if (string.Equals(uri.AbsolutePath.TrimEnd('/'), PartnerLoginPath, StringComparison.OrdinalIgnoreCase))
        {
            _returnUrl = PartnerAccessReturnNavigation.GetSafeReturnUrl(
                PartnerAccessReturnNavigation.ReadQueryValue(uri.Query, "returnUrl"),
                new Uri(Navigation.BaseUri));

            if (string.Equals(
                    PartnerAccessReturnNavigation.ReadQueryValue(uri.Query, "pushRevocation"),
                    "unconfirmed",
                    StringComparison.Ordinal))
            {
                _message = "A inscrição local foi cancelada, mas não foi possível confirmar a revogação remota. O servidor revogará os vínculos da sessão quando ela puder ser encerrada online.";
                _messageIsError = true;
            }
        }
    }

    private async Task PublishSessionChangeAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("justinaSessionChange.publish", "session-changed");
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException)
        {
            // OTP verification remains successful when browser signaling is unavailable.
        }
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
            return $"Não foi possível continuar agora. Aguarde {waitText} e tente novamente.";
        }

        return fallback;
    }

    public ValueTask DisposeAsync()
    {
        Navigation.LocationChanged -= HandleLocationChanged;
        _verificationModel.Code = string.Empty;
        return ValueTask.CompletedTask;
    }

    private sealed record CsrfResponse([property: JsonPropertyName("token")] string Token);

    private sealed class EmailInput
    {
        [Required(ErrorMessage = "Informe seu e-mail.")]
        [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
        [StringLength(320, ErrorMessage = "O e-mail deve ter até 320 caracteres.")]
        public string Email { get; set; } = string.Empty;
    }

    private sealed class VerificationInput
    {
        [Required(ErrorMessage = "Informe seu e-mail.")]
        [EmailAddress(ErrorMessage = "Informe um e-mail válido.")]
        [StringLength(320, ErrorMessage = "O e-mail deve ter até 320 caracteres.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o código recebido.")]
        [RegularExpression("^[0-9]{6,64}$", ErrorMessage = "Digite um código com pelo menos seis números.")]
        public string Code { get; set; } = string.Empty;
    }
}
