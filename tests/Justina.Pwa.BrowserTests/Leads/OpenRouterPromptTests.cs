using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Leads;

public sealed class OpenRouterPromptTests
{
    [Fact]
    public async Task SavesAndReloadsPromptLongerThanPreviousLimit()
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var endpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(executable)),
            "Dashboard and browser are required.");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = !string.IsNullOrWhiteSpace(endpoint)
            ? await playwright.Chromium.ConnectAsync(endpoint)
            : await playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new() { ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var displayName = "teste";
        var savedPrompt = "Prompt inicial";
        var expectedPrompt = new string('a', 9_000);
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            if (path == "/api/v1/openrouter/prompt" && route.Request.Method == "PUT")
            {
                using var request = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal("teste", request.RootElement.GetProperty("activity").GetString());
                displayName = request.RootElement.GetProperty("displayName").GetString()!;
                savedPrompt = request.RootElement.GetProperty("prompt").GetString()!;
                await route.FulfillAsync(new() { Status = 204 });
                return;
            }
            object? response = path switch
            {
                "/api/v1/auth/session" => new { user = new { id = Guid.NewGuid(), email = "admin@example.test", name = "Admin" },
                    audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() },
                "/api/v1/auth/csrf" => new { token = "test-csrf" },
                "/api/v1/openrouter/models" => new[] { new { id = "test/model", name = "Modelo de teste", provider = "Teste" } },
                "/api/v1/openrouter" or "/api/v1/openrouter/" => new { balance = (object?)null, threshold = 2, low = false,
                    prompts = new[] { new { activity = "teste", displayName, model = "test/model", prompt = savedPrompt, enabled = false } },
                    recent = Array.Empty<object>(), totals = new[] { new { activity = "historica", count = 2, unknown = 0, costUsd = 1 } }, maxPromptCharacters = 100_000 },
                _ => null
            };
            await route.FulfillAsync(new() { Status = response is null ? 404 : 200,
                ContentType = "application/json", Body = JsonSerializer.Serialize(response) });
        });

        await page.GotoAsync(new Uri(new Uri(url!), "/openrouter").AbsoluteUri);
        var field = page.GetByLabel("Prompt desta ação");
        await Assertions.Expect(field).ToHaveAttributeAsync("maxlength", "100000", new() { Timeout = 30_000 });
        await page.GetByRole(AriaRole.Table).GetByRole(AriaRole.Button, new() { Name = "historica" }).ClickAsync();
        var name = page.GetByLabel("Nome da ação");
        await Assertions.Expect(name).ToHaveValueAsync("historica");
        await page.Locator(".router-activity").First.ClickAsync();
        await name.FillAsync("Revisão bancária");
        await field.FillAsync(expectedPrompt);
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar configuração" }).ClickAsync();
        await Assertions.Expect(page.GetByText("Configuração da ação Revisão bancária salva.").First).ToBeVisibleAsync();
        Assert.Equal(expectedPrompt, savedPrompt);
        await page.ReloadAsync();
        await Assertions.Expect(field).ToHaveValueAsync(expectedPrompt);
        await Assertions.Expect(name).ToHaveValueAsync("Revisão bancária");
    }
}
