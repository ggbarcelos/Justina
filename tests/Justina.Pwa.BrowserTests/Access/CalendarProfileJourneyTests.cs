using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class CalendarProfileJourneyTests
{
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
        await page.GetByRole(AriaRole.Heading, new() { Name = "Minha agenda", Exact = true }).WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Consultar horários" }).ClickAsync();
        await page.GetByText("Livre", new() { Exact = true }).First.WaitForAsync();
        failed = true;
        await page.GetByRole(AriaRole.Button, new() { Name = "Consultar horários" }).ClickAsync();
        await page.GetByRole(AriaRole.Alert).GetByText("Nenhum horário foi considerado livre.", new() { Exact = false }).WaitForAsync();
        Assert.Equal(0, await page.GetByText("Livre", new() { Exact = true }).CountAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Desvincular agenda" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Vincular Outlook" }).WaitForAsync();
    }
}
