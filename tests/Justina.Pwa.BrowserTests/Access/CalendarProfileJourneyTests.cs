using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class CalendarProfileJourneyTests
{
    [Fact]
    public async Task Missing_microsoft_setup_explains_the_next_step()
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(executable), "Set dashboard URL and browser executable.");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new() { Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            object body = path == "/api/v1/auth/session"
                ? new { user = new { id = Guid.NewGuid(), email = "staff@example.test", name = "Comercial" }, audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() }
                : new { configured = false, connected = false, account = (string?)null };
            await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = JsonSerializer.Serialize(body) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/profile/calendar").AbsoluteUri);
        await page.GetByText("Essa configuração é feita uma vez para o ambiente e não libera a agenda de ninguém.", new() { Exact = false }).WaitForAsync();
        var setupLink = page.GetByRole(AriaRole.Link, new() { Name = "Abrir Microsoft Entra" });
        Assert.Equal("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade", await setupLink.GetAttributeAsync("href"));
        Assert.Equal("_blank", await setupLink.GetAttributeAsync("target"));
        Assert.Equal(0, await page.GetByRole(AriaRole.Button, new() { Name = "Conectar minha conta Microsoft" }).CountAsync());
        if (Environment.GetEnvironmentVariable("JUSTINA_TEST_SETUP_SCREENSHOT") is { Length: > 0 } desktopScreenshot)
        {
            await page.ScreenshotAsync(new() { Path = desktopScreenshot, FullPage = true });
            await page.SetViewportSizeAsync(390, 844);
            var mobileScreenshot = Path.ChangeExtension(desktopScreenshot, ".mobile.png");
            await setupLink.ScrollIntoViewIfNeededAsync();
            await page.ScreenshotAsync(new() { Path = mobileScreenshot });
        }
    }

    [Fact]
    public async Task Commercial_user_can_start_individual_outlook_consent()
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(executable), "Set dashboard URL and browser executable.");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new() { Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var connectRequestReceived = false;
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            object body = path == "/api/v1/auth/session"
                ? new { user = new { id = Guid.NewGuid(), email = "commercial@example.test", name = "Comercial" }, audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() }
                : path == "/api/v1/auth/csrf"
                    ? new { token = "synthetic" }
                    : path == "/api/v1/me/outlook/connect" && route.Request.Method == "POST"
                        ? new { url = "https://login.microsoftonline.com/test-tenant/oauth2/v2.0/authorize?client_id=test" }
                        : new { configured = true, connected = false, account = (string?)null };
            if (path == "/api/v1/me/outlook/connect" && route.Request.Method == "POST") connectRequestReceived = true;
            await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = JsonSerializer.Serialize(body) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/profile/calendar").AbsoluteUri);
        await page.GetByText("Este botão abre o login da Microsoft", new() { Exact = false }).WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Conectar minha conta Microsoft" }).ClickAsync();
        await page.WaitForURLAsync("https://login.microsoftonline.com/**", new() { Timeout = 5000 });
        Assert.True(connectRequestReceived);
        Assert.Equal("login.microsoftonline.com", new Uri(page.Url).Host);
    }

    [Fact]
    public async Task Profile_shows_read_only_calendar_and_clears_slots_on_lookup_failure()
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(executable), "Set dashboard URL and browser executable.");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new() { Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var connected = true;
        var failed = false;
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            var status = 200;
            object body = new { };
            if (path == "/api/v1/auth/session")
                body = new { user = new { id = Guid.NewGuid(), email = "commercial@example.test", name = "Comercial" }, audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() };
            else if (path == "/api/v1/auth/csrf") body = new { token = "synthetic" };
            else if (path == "/api/v1/me/outlook" && route.Request.Method == "DELETE") { connected = false; status = 204; }
            else if (path == "/api/v1/me/outlook") body = new { configured = true, connected, account = "commercial@example.test" };
            else if (path.EndsWith("/availability"))
            {
                if (failed) { status = 502; body = new { title = "unavailable" }; }
                else body = new { busy = Array.Empty<object>() };
            }
            else status = 404;
            await route.FulfillAsync(new() { Status = status, ContentType = "application/json", Body = status == 204 ? "" : JsonSerializer.Serialize(body) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/profile/calendar").AbsoluteUri);
        await page.GetByRole(AriaRole.Heading, new() { Name = "Sua agenda, em sintonia.", Exact = true }).WaitForAsync();
        if (Environment.GetEnvironmentVariable("JUSTINA_TEST_SCREENSHOT") is { Length: > 0 } screenshot)
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = screenshot, FullPage = true });
        await page.GetByRole(AriaRole.Button, new() { Name = "Consultar horários" }).ClickAsync();
        await page.GetByText("Livre", new() { Exact = true }).First.WaitForAsync();
        failed = true;
        await page.GetByRole(AriaRole.Button, new() { Name = "Consultar horários" }).ClickAsync();
        await page.GetByRole(AriaRole.Alert).GetByText("Nenhum horário foi considerado livre.", new() { Exact = false }).WaitForAsync();
        Assert.Equal(0, await page.GetByText("Livre", new() { Exact = true }).CountAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Desvincular agenda" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Conectar minha conta Microsoft" }).WaitForAsync();
        await page.GetByText("Este botão abre o login da Microsoft", new() { Exact = false }).WaitForAsync();
        await page.GetByText("Sua agenda foi desvinculada.").WaitForAsync();
    }
}
