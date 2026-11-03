using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class AccountMenuJourneyTests
{
    [Fact]
    public async Task Avatar_opens_account_menu_and_escape_closes_it()
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(executable), "Dashboard and browser are required.");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new() { Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            object body = path == "/api/v1/auth/session"
                ? new { user = new { id = Guid.NewGuid(), email = "comercial@example.test", name = "Comercial" }, audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() }
                : new { configured = true, connected = false, account = (string?)null };
            await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = JsonSerializer.Serialize(body) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/profile/calendar").AbsoluteUri);
        var account = page.GetByLabel("Abrir menu da conta");
        await account.ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Minha agenda Conectar Outlook e consultar horários" }).WaitForAsync();
        await page.Keyboard.PressAsync("Escape");
        Assert.False(await page.GetByRole(AriaRole.Link, new() { Name = "Minha agenda Conectar Outlook e consultar horários" }).IsVisibleAsync());
    }
}
