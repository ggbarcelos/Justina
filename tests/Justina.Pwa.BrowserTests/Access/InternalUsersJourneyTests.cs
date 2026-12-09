using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class InternalUsersJourneyTests
{
    [Fact]
    public async Task Administrator_sees_conflict_and_only_then_confirms_profile_change()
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
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions { Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var id = Guid.NewGuid();
        var revision = 1;
        var profiles = new[] { "commercial" };
        var state = "active";
        var invited = false;
        var attempts = 0;
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            var status = 200;
            object result;
            if (path == "/api/v1/auth/session")
                result = new { user = new { id = Guid.NewGuid(), email = "admin@example.test", name = "Administradora" }, audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() };
            else if (path == "/api/v1/auth/csrf") result = new { token = "synthetic-csrf" };
            else if (path == "/api/v1/users/administrative-access" && route.Request.Method == "GET")
                result = new { canManage = false };
            else if (path == "/api/v1/users" && route.Request.Method == "GET")
            {
                var rows = new List<object> { new { id, name = "Pessoa sintética", email = "staff@example.test", state, revision, profiles, isAdministrator = false } };
                if (invited) rows.Add(new { id = Guid.NewGuid(), name = "Nova pessoa", email = "new@example.test", state = "invited", revision = 1, profiles = Array.Empty<string>(), isAdministrator = false });
                result = new { items = rows, totalCount = rows.Count, page = 1, pageSize = 50 };
            }
            else if (path == "/api/v1/users" && route.Request.Method == "POST")
            {
                using var submitted = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal("Nova pessoa", submitted.RootElement.GetProperty("name").GetString());
                Assert.Equal("new@example.test", submitted.RootElement.GetProperty("email").GetString());
                if (invited)
                {
                    status = 409;
                    result = new { title = "E-mail já cadastrado.", errors = new { email = new[] { "Este e-mail já está cadastrado. Procure a conta existente ou use outro e-mail." } } };
                }
                else
                {
                    invited = true;
                    status = 201;
                    result = new { id = Guid.NewGuid(), name = "Nova pessoa", email = "new@example.test", state = "invited", revision = 1 };
                }
            }
            else if (path == $"/api/v1/users/{id:D}" && route.Request.Method == "PATCH")
            {
                using var submitted = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal(revision, submitted.RootElement.GetProperty("expectedRevision").GetInt64());
                state = submitted.RootElement.GetProperty("state").GetString()!;
                revision++;
                result = new { id, name = "Pessoa sintética", email = "staff@example.test", state, revision };
            }
            else if (path == $"/api/v1/users/{id:D}/profiles" && route.Request.Method == "PUT")
            {
                attempts++;
                if (attempts == 1) { status = 409; result = new { title = "technical conflict" }; }
                else
                {
                    using var submitted = JsonDocument.Parse(route.Request.PostData!);
                    Assert.Equal(1, submitted.RootElement.GetProperty("expectedRevision").GetInt64());
                    profiles = submitted.RootElement.GetProperty("profiles").EnumerateArray().Select(item => item.GetString()!).ToArray();
                    revision = 2;
                    result = new { id, profiles, revision };
                }
            }
            else { status = 404; result = new { }; }
            await route.FulfillAsync(new RouteFulfillOptions { Status = status, ContentType = "application/json", Body = JsonSerializer.Serialize(result) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/administration/users").AbsoluteUri);
        await page.GetByRole(AriaRole.Heading, new() { Name = "Equipe interna" }).WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Gerenciar" }).ClickAsync();
        if (Environment.GetEnvironmentVariable("JUSTINA_TEST_SCREENSHOT") is { Length: > 0 } screenshot)
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = screenshot, FullPage = true });
        await page.GetByRole(AriaRole.Group, new() { Name = "Perfis internos" }).GetByLabel("Jurídico").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar perfis" }).ClickAsync();
        await page.GetByRole(AriaRole.Alert).GetByText("Os dados mudaram ou a operação não está disponível. Atualize a lista e tente novamente.").WaitForAsync();
        Assert.Equal(0, await page.GetByText("Perfis atualizados.").CountAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar perfis" }).ClickAsync();
        await page.GetByText("Perfis atualizados.").WaitForAsync();
        Assert.Equal(new[] { "lawyer", "commercial" }, profiles);
        Assert.Equal(2, attempts);
        await page.GetByRole(AriaRole.Button, new() { Name = "Gerenciar" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Bloquear acesso" }).ClickAsync();
        await page.GetByText("Acesso bloqueado.").WaitForAsync();
        Assert.Equal("blocked", state);
        await page.Locator(".create-user input").Nth(0).FillAsync("Nova pessoa");
        await page.Locator(".create-user input").Nth(1).FillAsync("new@example.test");
        await page.GetByRole(AriaRole.Button, new() { Name = "Enviar convite" }).ClickAsync();
        await page.GetByText("Convite solicitado. A pessoa poderá ativar o acesso pelo e-mail recebido.").WaitForAsync();
        await page.GetByText("Nova pessoa", new() { Exact = true }).WaitForAsync();
        await page.Locator(".create-user input").Nth(0).FillAsync("Nova pessoa");
        await page.Locator(".create-user input").Nth(1).FillAsync("new@example.test");
        await page.GetByRole(AriaRole.Button, new() { Name = "Enviar convite" }).ClickAsync();
        await page.GetByRole(AriaRole.Alert).GetByText("Este e-mail já está cadastrado.", new() { Exact = false }).WaitForAsync();
    }
}
