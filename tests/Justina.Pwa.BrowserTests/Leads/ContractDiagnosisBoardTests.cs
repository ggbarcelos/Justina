using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Leads;

public sealed class ContractDiagnosisBoardTests
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Internal_board_groups_contracts_for_review_and_has_no_meeting_actions(int width)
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
        await using var context = await browser.NewContextAsync(new()
        {
            Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block,
            ViewportSize = new() { Width = width, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var id = Guid.NewGuid();
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            object? body = new Uri(route.Request.Url).AbsolutePath switch
            {
                "/api/v1/auth/session" => new
                {
                    user = new { id = Guid.NewGuid(), email = "comercial@example.test", name = "Comercial" },
                    audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>()
                },
                "/api/v1/attendances" => new
                {
                    items = new[]
                    {
                        new { id, leadName = "Lead de teste", partnerName = "Parceiro de teste", stage = "new", status = "active",
                            temperature = "warm", meetingRequestStatus = "forwarded", diagnosisStatus = "ready_for_review",
                            createdAt = DateTimeOffset.UtcNow, version = 1 }
                    },
                    page = 1, pageSize = 25, totalCount = 1
                },
                _ => null
            };
            await route.FulfillAsync(new() { Status = body is null ? 404 : 200,
                ContentType = "application/json", Body = JsonSerializer.Serialize(body) });
        });

        await page.GotoAsync(new Uri(new Uri(url!), "/attendances").AbsoluteUri);
        var lane = page.GetByRole(AriaRole.Region, new() { Name = "Em revisão", Exact = true });
        var card = lane.GetByRole(AriaRole.Article, new() { Name = "Lead de teste" });
        await Assertions.Expect(card).ToBeVisibleAsync();
        await Assertions.Expect(card.GetByRole(AriaRole.Link, new() { Name = "Conferir dados extraídos" }))
            .ToHaveAttributeAsync("href", $"/attendances/{id:D}");
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Alertas de reunião" })).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
    }
}
