using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Leads;

public sealed class PartnerCrmLayoutTests
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Lead_card_exposes_contact_details_and_meeting_form_on_demand(int viewportWidth)
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_PARTNER_URL");
        var endpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(executable)),
            "Set JUSTINA_TEST_PARTNER_URL and a Playwright endpoint or browser executable.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = !string.IsNullOrWhiteSpace(endpoint)
            ? await playwright.Chromium.ConnectAsync(endpoint)
            : await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            Locale = "pt-BR",
            ViewportSize = new() { Width = viewportWidth, Height = 900 },
            IgnoreHTTPSErrors = true,
            ServiceWorkers = ServiceWorkerPolicy.Block
        });
        var page = await context.NewPageAsync();

        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        const string leadName = "Mariana de Oliveira e Albuquerque";
        const string email = "mariana.contato.comercial.com.nome.extenso@example.test";

        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            object? data = path switch
            {
                "/api/v1/auth/session" => new
                {
                    user = new { id = Guid.NewGuid(), email = "parceiro@example.test", name = "Parceiro de teste" },
                    audience = "partner",
                    expiresAt = now.AddHours(1),
                    visibleMenus = new[] { "leads" }
                },
                "/api/v1/attendances" => new
                {
                    items = new[] { new { id, stage = "registered", status = "active", temperature = "warm" } },
                    page = 1,
                    pageSize = 25,
                    totalCount = 1
                },
                _ when path == $"/api/v1/attendances/{id:D}" => new
                {
                    id, stage = "registered", status = "active", temperature = "warm", version = 1,
                    meetingRequestStatus = "none",
                    lead = new
                    {
                        name = leadName, email, contact = "(11) 5555-0100", partyKind = "individual",
                        reason = "Consulta inicial e organização da documentação.", createdAt = now
                    }
                },
                _ => null
            };
            await route.FulfillAsync(new()
            {
                Status = data is null ? 404 : 200,
                ContentType = "application/json",
                Body = System.Text.Json.JsonSerializer.Serialize(data)
            });
        });

        await page.GotoAsync(new Uri(new Uri(url!), "leads").AbsoluteUri);
        var card = page.GetByRole(AriaRole.Article, new() { Name = leadName });
        var details = card.Locator("summary");
        var contact = card.GetByRole(AriaRole.Link, new() { Name = email });
        var form = card.GetByRole(AriaRole.Group, new() { Name = "Opções de data e horário" });

        await Assertions.Expect(card).ToBeVisibleAsync();
        await Assertions.Expect(contact).ToBeHiddenAsync();
        await details.ClickAsync();
        await Assertions.Expect(contact).ToHaveAttributeAsync("href", $"mailto:{email}");
        await Assertions.Expect(contact).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
        await details.ClickAsync();
        await Assertions.Expect(contact).ToBeHiddenAsync();

        await card.GetByRole(AriaRole.Button, new() { Name = "Solicitar reunião" }).ClickAsync();
        await Assertions.Expect(form).ToBeVisibleAsync();
        await card.GetByRole(AriaRole.Button, new() { Name = "Recolher horários" }).ClickAsync();
        await Assertions.Expect(form).ToBeHiddenAsync();
    }
}
