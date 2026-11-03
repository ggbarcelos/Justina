using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class InternalPasswordResetJourneyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Password_link_keeps_token_and_submits_from_the_visible_form(bool activation)
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var endpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(executable)),
            "Set JUSTINA_TEST_DASHBOARD_URL and a Playwright endpoint or browser executable.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = !string.IsNullOrWhiteSpace(endpoint)
            ? await playwright.Chromium.ConnectAsync(endpoint)
            : await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block
        });
        var page = await context.NewPageAsync();
        const string resetToken = "recovery-token+part";
        var submittedToken = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var request = route.Request;
            var path = new Uri(request.Url).AbsolutePath;
            if (path == "/api/v1/auth/csrf" && request.Method == "GET")
            {
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200,
                    ContentType = "application/json",
                    Body = "{\"token\":\"synthetic-csrf\"}"
                });
                return;
            }

            if (path == (activation ? "/api/v1/auth/internal/activate" : "/api/v1/auth/internal/password-reset") && request.Method == "POST")
            {
                using var body = JsonDocument.Parse(request.PostData!);
                submittedToken.TrySetResult(body.RootElement.GetProperty("token").GetString());
                await route.FulfillAsync(new RouteFulfillOptions { Status = 204, Body = string.Empty });
                return;
            }

            await route.FulfillAsync(new RouteFulfillOptions { Status = 404, ContentType = "application/json", Body = "{}" });
        });

        var resetUri = new Uri(new Uri(url!), $"/{(activation ? "activate" : "password-reset")}?token={Uri.EscapeDataString(resetToken)}");
        var response = await page.GotoAsync(resetUri.AbsoluteUri);
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        await page.GetByRole(AriaRole.Heading, new() { Name = activation ? "Ativar conta interna" : "Redefinir senha", Exact = true }).WaitForAsync();
        Assert.DoesNotContain("token=", new Uri(page.Url).Query, StringComparison.OrdinalIgnoreCase);
        if (!activation) await page.Locator("#internal-reset-email").FillAsync("admin@example.test");
        await page.Locator("#internal-new-password").FillAsync("Reset-password-4!");
        await page.Locator("#internal-confirm-password").FillAsync("Reset-password-4!");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar nova senha" }).ClickAsync();
        await page.GetByText(activation ? "Sua conta foi ativada. Entre com seu e-mail e a senha que acabou de criar." : "Sua senha foi redefinida. Entre com seu e-mail e a nova senha.").WaitForAsync();

        Assert.Equal(resetToken, await submittedToken.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken));
    }
}
