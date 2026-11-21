using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class CalendarProfileJourneyTests
{
    [Fact]
    public async Task Missing_microsoft_setup_keeps_technical_configuration_out_of_the_user_flow()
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
        await page.GetByText("Este conector ainda não está disponível", new() { Exact = false }).WaitForAsync();
        await page.GetByText("Outlook.com pessoal ou Microsoft 365", new() { Exact = false }).WaitForAsync();
        await page.GetByText("o administrador do Dashboard não precisa aprovar cada usuário.", new() { Exact = false }).WaitForAsync();
        Assert.Equal(0, await page.GetByRole(AriaRole.Link, new() { Name = "Abrir Microsoft Entra" }).CountAsync());
        Assert.Equal(0, await page.GetByRole(AriaRole.Button, new() { Name = "Conectar conta Microsoft" }).CountAsync());
        if (Environment.GetEnvironmentVariable("JUSTINA_TEST_SETUP_SCREENSHOT") is { Length: > 0 } desktopScreenshot)
        {
            await page.ScreenshotAsync(new() { Path = desktopScreenshot, FullPage = true });
            await page.SetViewportSizeAsync(390, 844);
            var mobileScreenshot = Path.ChangeExtension(desktopScreenshot, ".mobile.png");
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
                        ? new { url = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize?client_id=test" }
                        : new { configured = true, connected = false, account = (string?)null };
            if (path == "/api/v1/me/outlook/connect" && route.Request.Method == "POST") connectRequestReceived = true;
            await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = JsonSerializer.Serialize(body) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/profile/calendar").AbsoluteUri);
        await page.GetByText("Use o mesmo botão para Outlook.com pessoal ou Microsoft 365 de trabalho.", new() { Exact = false }).WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Conectar conta Microsoft" }).ClickAsync();
        await page.WaitForURLAsync("https://login.microsoftonline.com/**", new() { Timeout = 5000 });
        Assert.True(connectRequestReceived);
        Assert.Equal("login.microsoftonline.com", new Uri(page.Url).Host);
        Assert.Equal("/common/oauth2/v2.0/authorize", new Uri(page.Url).AbsolutePath);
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
                else
                {
                    var startParameter = new Uri(route.Request.Url).Query.TrimStart('?').Split('&').Single(x => x.StartsWith("start=", StringComparison.Ordinal))[6..];
                    var start = DateTimeOffset.Parse(Uri.UnescapeDataString(startParameter), System.Globalization.CultureInfo.InvariantCulture);
                    body = new { busy = new[] { new { start = start.AddHours(10), end = start.AddHours(11.5) } } };
                }
            }
            else status = 404;
            await route.FulfillAsync(new() { Status = status, ContentType = "application/json", Body = status == 204 ? "" : JsonSerializer.Serialize(body) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/profile/calendar").AbsoluteUri);
        await page.GetByRole(AriaRole.Heading, new() { Name = "Minha agenda", Exact = true }).WaitForAsync();
        await page.GetByText("Livre", new() { Exact = true }).First.WaitForAsync();
        Assert.Equal(3, await page.GetByText("Ocupado", new() { Exact = true }).CountAsync());
        Assert.Equal(42, await page.GetByRole(AriaRole.Group, new() { Name = "Dias do mês", Exact = true }).GetByRole(AriaRole.Button).CountAsync());
        var monthHeading = page.GetByRole(AriaRole.Region, new() { Name = "Calendário mensal", Exact = true }).GetByRole(AriaRole.Heading);
        var initialMonth = await monthHeading.InnerTextAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Próximo mês", Exact = true }).ClickAsync();
        Assert.NotEqual(initialMonth, await monthHeading.InnerTextAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Mês anterior", Exact = true }).ClickAsync();
        Assert.Equal(initialMonth, await monthHeading.InnerTextAsync());
        var tomorrow = DateTime.Today.AddDays(1).ToString("D", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));
        await page.GetByRole(AriaRole.Button, new() { Name = tomorrow, Exact = true }).ClickAsync();
        Assert.Equal("true", await page.GetByRole(AriaRole.Button, new() { Name = tomorrow, Exact = true }).GetAttributeAsync("aria-pressed"));
        await page.GetByText("Livre", new() { Exact = true }).First.WaitForAsync();
        if (Environment.GetEnvironmentVariable("JUSTINA_TEST_SCREENSHOT") is { Length: > 0 } screenshot)
        {
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = screenshot, FullPage = true });
            await page.SetViewportSizeAsync(390, 844);
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.ChangeExtension(screenshot, ".mobile.png"), FullPage = true });
            await page.SetViewportSizeAsync(1280, 900);
        }
        await page.GetByRole(AriaRole.Button, new() { Name = "Consultar horários" }).ClickAsync();
        await page.GetByText("Livre", new() { Exact = true }).First.WaitForAsync();
        failed = true;
        await page.GetByRole(AriaRole.Button, new() { Name = "Consultar horários" }).ClickAsync();
        await page.GetByRole(AriaRole.Alert).GetByText("Nenhum horário foi considerado livre.", new() { Exact = false }).WaitForAsync();
        Assert.Equal(0, await page.GetByText("Livre", new() { Exact = true }).CountAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Desvincular agenda" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Conectar conta Microsoft" }).WaitForAsync();
        await page.GetByText("Use o mesmo botão para Outlook.com pessoal ou Microsoft 365 de trabalho.", new() { Exact = false }).WaitForAsync();
        await page.GetByText("Sua agenda foi desvinculada.").WaitForAsync();
    }

    [Fact]
    public async Task Calendar_access_denied_offers_calendar_consent_without_showing_free_times()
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
                ? new { user = new { id = Guid.NewGuid(), email = "commercial@example.test", name = "Comercial" }, audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() }
                : path == "/api/v1/auth/csrf" ? new { token = "synthetic" }
                : path.EndsWith("/availability") ? new { title = "New calendar consent required", reconnectRequired = true }
                : path.EndsWith("/connect") ? new { url = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize?client_id=test&scope=Calendars.ReadWrite" }
                : new { configured = true, connected = true, account = "commercial@example.test" };
            await route.FulfillAsync(new() { Status = path.EndsWith("/availability") ? 409 : 200, ContentType = "application/json", Body = JsonSerializer.Serialize(body) });
        });
        await page.GotoAsync(new Uri(new Uri(url!), "/profile/calendar").AbsoluteUri);
        await page.GetByRole(AriaRole.Button, new() { Name = "Autorizar agenda e convites", Exact = true }).WaitForAsync();
        Assert.Equal(0, await page.GetByText("Livre", new() { Exact = true }).CountAsync());
        await page.GetByText("Disponibilidade não confirmada", new() { Exact = true }).WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Autorizar agenda e convites", Exact = true }).ClickAsync();
        await page.WaitForURLAsync("https://login.microsoftonline.com/**", new() { Timeout = 5000 });
        Assert.Contains("Calendars.ReadWrite", page.Url);
    }
}
