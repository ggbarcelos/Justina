using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class TemplateLocalizationTests
{
    [Fact]
    public async Task Template_creation_and_conflict_show_portuguese_feedback()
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
        var diagnostics = new List<string>();
        page.PageError += (_, error) => diagnostics.Add($"page error: {error}");
        page.RequestFailed += (_, request) => diagnostics.Add($"request failed: {request.Url}: {request.Failure}");
        page.Console += (_, message) => { if (message.Type == "error") diagnostics.Add($"console: {message.Text}"); };
        var id = Guid.NewGuid();
        var timestamp = DateTimeOffset.UtcNow;
        var template = new { id, name = "Modelo sintético", description = "Teste", active = true, revision = 1, createdAt = timestamp, updatedAt = timestamp };

        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var request = route.Request;
            var path = new Uri(request.Url).AbsolutePath;
            object body;
            var status = 200;
            if (path == "/api/v1/auth/session")
                body = new { user = new { id = Guid.NewGuid(), email = "test@example.test", name = "Pessoa de teste" }, audience = "internal", permissionsVersion = "1", expiresAt = timestamp.AddHours(1), visibleMenus = Array.Empty<string>() };
            else if (path == "/api/v1/auth/csrf")
                body = new { token = "synthetic-csrf" };
            else if (path == "/api/v1/contract-templates" && request.Method == "POST")
                body = template;
            else if (path == "/api/v1/contract-templates" || path == "/api/v1/opinion-templates")
                body = Array.Empty<object>();
            else if (path == $"/api/v1/contract-templates/{id:D}" && request.Method == "PATCH")
            {
                status = 409;
                body = new { title = "Technical conflict message" };
            }
            else
            {
                status = 404;
                body = new { };
            }
            await route.FulfillAsync(new RouteFulfillOptions { Status = status, ContentType = "application/json", Body = JsonSerializer.Serialize(body) });
        });

        await page.GotoAsync(new Uri(new Uri(url!), "/administration/templates").AbsoluteUri);
        try
        {
            await page.GetByRole(AriaRole.Heading, new() { Name = "Biblioteca de modelos" }).WaitForAsync(new LocatorWaitForOptions { Timeout = 20_000 });
        }
        catch (TimeoutException exception)
        {
            throw new InvalidOperationException($"Página: {page.Url}; conteúdo: {await page.Locator("body").InnerTextAsync()}; diagnóstico: {string.Join(" | ", diagnostics)}", exception);
        }
        await page.Locator("#new-template-name").FillAsync("Modelo sintético");
        await page.GetByRole(AriaRole.Button, new() { Name = "Criar modelo", Exact = true }).ClickAsync();
        await page.GetByText("Modelo criado. Adicione a primeira versão em rascunho quando o conteúdo estiver pronto.").WaitForAsync();
        await page.Locator("#edit-template-name").FillAsync("Alterado");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar detalhes", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Modelo alterado" }).WaitForAsync();
        await page.GetByText("O modelo ou rascunho mudou desde o carregamento. Recarregue os detalhes antes de tentar novamente.").WaitForAsync();
        Assert.Equal(0, await page.GetByText("Technical conflict message").CountAsync());
    }
}
