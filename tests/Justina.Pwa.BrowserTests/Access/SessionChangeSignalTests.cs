using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class SessionChangeSignalTests
{
    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "internal", "session-shell__nav", "Parceiros e acessos")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "partner", "partner-session__nav", "Leads")]
    public async Task Layout_reloads_current_session_after_account_change_and_honors_partner_menu_visibility(
        string baseUrlSetting,
        string audience,
        string navigationClass,
        string visibleLink)
    {
        var baseUrl = Environment.GetEnvironmentVariable(baseUrlSetting);
        var browserEndpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(browserEndpoint),
            $"Set {baseUrlSetting} and JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT to run layout session coverage.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            browserEndpoint!,
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions
            {
                IgnoreHTTPSErrors = true,
                Locale = "pt-BR",
                ServiceWorkers = ServiceWorkerPolicy.Block
            });

        var userId = Guid.NewGuid().ToString("D");
        var email = "user-a@example.test";
        var publisher = await context.NewPageAsync();
        var subscriber = await context.NewPageAsync();
        await RouteSessionAsync(publisher, audience, () => userId, () => email);
        var subscriberSessionRequests = 0;
        await RouteSessionAsync(
            subscriber,
            audience,
            () => userId,
            () => email,
            () => Interlocked.Increment(ref subscriberSessionRequests));

        var origin = new Uri(baseUrl!, UriKind.Absolute);
        await publisher.GotoAsync(new Uri(origin, "/").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await subscriber.GotoAsync(new Uri(origin, "/").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });

        await subscriber.GetByText(audience == "internal" ? "Equipe interna" : "Área parceira").WaitForAsync();
        var navigation = subscriber.Locator($".{navigationClass}");
        await navigation.GetByText(visibleLink, new LocatorGetByTextOptions { Exact = true }).WaitForAsync();
        if (audience == "partner")
        {
            await navigation.GetByText("Leads", new LocatorGetByTextOptions { Exact = true }).WaitForAsync();
            Assert.Equal(0, await navigation.GetByText("Reuniões", new LocatorGetByTextOptions { Exact = true }).CountAsync());
        }

        userId = Guid.NewGuid().ToString("D");
        email = "user-b@example.test";
        var revalidatedSession = subscriber.WaitForResponseAsync(response =>
            response.Url.Contains("/api/v1/auth/session", StringComparison.Ordinal));
        await publisher.EvaluateAsync("() => window.justinaSessionChange.publish('session-changed')");
        var sessionResponse = await revalidatedSession;
        Assert.Equal(200, sessionResponse.Status);
        await subscriber.GetByText("user-b@example.test").WaitForAsync();

        var loginNavigation = subscriber.WaitForURLAsync("**/login?returnUrl=*");
        await publisher.EvaluateAsync("() => window.justinaSessionChange.publish('logout')");
        await loginNavigation;
        Assert.Equal("/login", new Uri(subscriber.Url).AbsolutePath);
        Assert.True(subscriberSessionRequests >= 2, "A session change in another tab must revalidate against the API.");
    }

    [Fact]
    public async Task Session_change_signals_are_broadcast_on_origin_scoped_channels_without_crossing_clients()
    {
        var dashboardUrl = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var partnerUrl = Environment.GetEnvironmentVariable("JUSTINA_TEST_PARTNER_URL");
        var browserEndpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(dashboardUrl)
                || string.IsNullOrWhiteSpace(partnerUrl)
                || string.IsNullOrWhiteSpace(browserEndpoint),
            "Set both PWA URLs and JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT to run browser session-signal coverage.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            browserEndpoint!,
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });

        var partnerSignalPage = await context.NewPageAsync();
        await OpenLoginPageAsync(partnerSignalPage, new Uri(partnerUrl!, UriKind.Absolute));
        await partnerSignalPage.EvaluateAsync("""
            () => {
                window.sessionChanges = [];
                window.sessionChangeTestChannel = new BroadcastChannel("justina-partner-session-v1");
                window.sessionChangeTestChannel.addEventListener("message", event => {
                    window.sessionChanges.push(event.data?.change);
                });
            }
            """);

        await partnerSignalPage.EvaluateAsync("""
            () => {
                window.justinaSessionChange.publish("session-changed");
                window.justinaSessionChange.publish("logout");
            }
            """);

        await partnerSignalPage.WaitForFunctionAsync("() => window.sessionChanges?.length === 2");
        var partnerChanges = await partnerSignalPage.EvaluateAsync<string[]>("() => window.sessionChanges");
        Assert.Equal(new[] { "session-changed", "logout" }, partnerChanges);

        var dashboardPublisher = await context.NewPageAsync();
        await OpenLoginPageAsync(dashboardPublisher, new Uri(dashboardUrl!, UriKind.Absolute));
        await dashboardPublisher.EvaluateAsync("() => window.justinaSessionChange.publish('logout')");

        await partnerSignalPage.WaitForTimeoutAsync(250);
        var partnerChangeCount = await partnerSignalPage.EvaluateAsync<int>("() => window.sessionChanges.length");
        Assert.Equal(2, partnerChangeCount);
    }

    private static async Task OpenLoginPageAsync(IPage page, Uri baseUri)
    {
        var response = await page.GotoAsync(
            new Uri(baseUri, "login").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        await page.WaitForFunctionAsync("() => !!window.justinaSessionChange");
    }

    private static async Task RouteSessionAsync(
        IPage page,
        string audience,
        Func<string> userId,
        Func<string> email,
        Action? onRequest = null)
    {
        await page.RouteAsync("**/api/v1/auth/session", async route =>
        {
            onRequest?.Invoke();
            var response = new
            {
                user = new { id = userId(), email = email(), name = "Usuário de teste" },
                audience,
                permissionsVersion = "revision-test-2",
                expiresAt = DateTimeOffset.UtcNow.AddHours(1),
                visibleMenus = new[] { "leads" }
            };
            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(response)
            });
        });
    }
}
