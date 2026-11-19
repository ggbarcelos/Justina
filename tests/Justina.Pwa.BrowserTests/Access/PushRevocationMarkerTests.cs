using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Access;

public sealed class PushRevocationMarkerTests
{
    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "justinaPush")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "justinaPartnerPush")]
    public async Task Local_storage_write_failure_uses_session_and_shared_cookie_fallbacks(
        string baseUrlSetting,
        string bridgeName)
    {
        var (page, context, browser, playwright) = await OpenConfiguredLoginAsync(baseUrlSetting, bridgeName);
        using (playwright)
        await using (browser)
        await using (context)
        {
            var logoutStatus = 503;
            await page.RouteAsync("**/api/v1/**", async route =>
            {
                var path = new Uri(route.Request.Url).AbsolutePath;
                if (path.EndsWith("/auth/csrf", StringComparison.Ordinal))
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"token\":\"test-csrf\"}" });
                }
                else if (path.EndsWith("/auth/logout", StringComparison.Ordinal))
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = logoutStatus });
                }
                else if (path.EndsWith("/notifications/push/subscriptions", StringComparison.Ordinal))
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "[]" });
                }
                else
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"available\":false}" });
                }
            });

            await page.EvaluateAsync("() => { const original = Storage.prototype.setItem; Storage.prototype.setItem = function (key, value) { if (key === 'justina.push.pending-revocation' && this === window.localStorage) throw new Error('local storage unavailable'); return original.call(this, key, value); }; }");
            var markerPersisted = await page.EvaluateAsync<bool>($"async () => (await window.{bridgeName}.endSession()).pendingRevocationPersisted");
            Assert.True(markerPersisted);
            var sessionMarker = await page.EvaluateAsync<string>("() => sessionStorage.getItem('justina.push.pending-revocation')");
            Assert.False(string.IsNullOrWhiteSpace(sessionMarker));
            Assert.Contains("__Host-justina-push-pending-revocation", await page.EvaluateAsync<string>("() => document.cookie"), StringComparison.Ordinal);

            Assert.False(await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()"));
            Assert.Equal(sessionMarker, await page.EvaluateAsync<string>("() => sessionStorage.getItem('justina.push.pending-revocation')"));
            logoutStatus = 204;
            Assert.True(await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()"));
            Assert.Null(await page.EvaluateAsync<string>("() => sessionStorage.getItem('justina.push.pending-revocation')"));
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "justinaPush")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "justinaPartnerPush")]
    public async Task Failure_of_all_marker_stores_keeps_session_and_blocks_reuse_until_server_confirmation(
        string baseUrlSetting,
        string bridgeName)
    {
        var (page, context, browser, playwright) = await OpenConfiguredLoginAsync(baseUrlSetting, bridgeName);
        using (playwright)
        await using (browser)
        await using (context)
        {
            var logoutStatus = 503;
            await page.RouteAsync("**/api/v1/**", async route =>
            {
                var path = new Uri(route.Request.Url).AbsolutePath;
                if (path.EndsWith("/auth/csrf", StringComparison.Ordinal))
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"token\":\"test-csrf\"}" });
                }
                else if (path.EndsWith("/auth/logout", StringComparison.Ordinal))
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = logoutStatus });
                }
                else if (path.EndsWith("/notifications/push/subscriptions", StringComparison.Ordinal))
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "[]" });
                }
                else
                {
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"available\":false}" });
                }
            });

            await page.EvaluateAsync($"async () => await window.{bridgeName}.setSession('account-before')");
            await page.EvaluateAsync("() => { const original = Storage.prototype.setItem; Storage.prototype.setItem = function (key, value) { if (key === 'justina.push.pending-revocation') throw new Error('web storage unavailable'); return original.call(this, key, value); }; Object.defineProperty(document, 'cookie', { configurable: true, get: () => '', set: () => {} }); }");
            var endSession = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.endSession())");
            Assert.Contains("\"hardBlocked\":true", endSession, StringComparison.Ordinal);
            Assert.Contains("\"pendingRevocationPersisted\":false", endSession, StringComparison.Ordinal);

            var changedSession = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.setSession('account-new'))");
            Assert.Contains("\"level\":\"error\"", changedSession, StringComparison.Ordinal);
            Assert.False(await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()"));

            logoutStatus = 204;
            Assert.True(await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()"));
            var resumedSession = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.setSession('account-new'))");
            Assert.DoesNotContain("A revogação da sessão anterior ainda não foi confirmada", resumedSession, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "justinaPush")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "justinaPartnerPush")]
    public async Task Pending_logout_marker_survives_session_setup_and_failures_until_remote_confirmation(
        string baseUrlSetting,
        string bridgeName)
    {
        var baseUrl = Environment.GetEnvironmentVariable(baseUrlSetting);
        var browserEndpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(browserEndpoint),
            $"Set {baseUrlSetting} and JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT to run push marker coverage.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            browserEndpoint!,
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR", ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var sibling = await context.NewPageAsync();
        var logoutStatus = 503;
        var replaceMarkerOnNextLogout = false;

        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var request = route.Request;
            var path = new Uri(request.Url).AbsolutePath;
            if (path.EndsWith("/auth/csrf", StringComparison.Ordinal))
            {
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200,
                    ContentType = "application/json",
                    Body = "{\"token\":\"test-csrf\"}"
                });
            }
            else if (path.EndsWith("/auth/logout", StringComparison.Ordinal))
            {
                if (replaceMarkerOnNextLogout)
                {
                    replaceMarkerOnNextLogout = false;
                    await sibling.EvaluateAsync("() => localStorage.setItem('justina.push.pending-revocation', 'newer-sibling-marker')");
                }

                await route.FulfillAsync(new RouteFulfillOptions { Status = logoutStatus });
            }
            else if (path.EndsWith("/notifications/push/configuration", StringComparison.Ordinal))
            {
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200,
                    ContentType = "application/json",
                    Body = "{\"available\":false}"
                });
            }
            else if (path.EndsWith("/notifications/push/subscriptions", StringComparison.Ordinal)
                || path.EndsWith("/notifications/preferences", StringComparison.Ordinal))
            {
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200,
                    ContentType = "application/json",
                    Body = "[]"
                });
            }
            else
            {
                await route.FulfillAsync(new RouteFulfillOptions { Status = 404 });
            }
        });

        var response = await page.GotoAsync(new Uri(new Uri(baseUrl!, UriKind.Absolute), "login").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        await page.WaitForFunctionAsync($"() => !!window.{bridgeName}");
        await sibling.GotoAsync(new Uri(new Uri(baseUrl!, UriKind.Absolute), "login").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await sibling.WaitForFunctionAsync("() => !!window.justinaSessionChange");

        await page.EvaluateAsync($"async () => await window.{bridgeName}.setSession('account-before')");
        await page.EvaluateAsync("() => localStorage.setItem('justina.push.pending-revocation', 'existing-marker')");
        await page.EvaluateAsync($"async () => await window.{bridgeName}.setSession('account-a')");
        Assert.Equal("existing-marker", await page.EvaluateAsync<string>("() => localStorage.getItem('justina.push.pending-revocation')"));

        await context.SetOfflineAsync(true);
        var offlineRetry = await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()");
        Assert.False(offlineRetry);
        Assert.Equal("existing-marker", await page.EvaluateAsync<string>("() => localStorage.getItem('justina.push.pending-revocation')"));

        await context.SetOfflineAsync(false);
        var failedRetry = await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()");
        Assert.False(failedRetry);
        Assert.Equal("existing-marker", await page.EvaluateAsync<string>("() => localStorage.getItem('justina.push.pending-revocation')"));

        logoutStatus = 204;
        replaceMarkerOnNextLogout = true;
        var racedRetry = await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()");
        Assert.False(racedRetry);
        Assert.Equal("newer-sibling-marker", await page.EvaluateAsync<string>("() => localStorage.getItem('justina.push.pending-revocation')"));

        var confirmedRetry = await page.EvaluateAsync<bool>($"async () => await window.{bridgeName}.retryPendingRevocation()");
        Assert.True(confirmedRetry);
        Assert.Null(await page.EvaluateAsync<string>("() => localStorage.getItem('justina.push.pending-revocation')"));
    }

    private static async Task<(IPage Page, IBrowserContext Context, IBrowser Browser, IPlaywright Playwright)> OpenConfiguredLoginAsync(
        string baseUrlSetting,
        string bridgeName)
    {
        var baseUrl = Environment.GetEnvironmentVariable(baseUrlSetting);
        var browserEndpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(browserEndpoint),
            $"Set {baseUrlSetting} and JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT to run push marker coverage.");

        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.ConnectAsync(
            browserEndpoint!,
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR", ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var response = await page.GotoAsync(
            new Uri(new Uri(baseUrl!, UriKind.Absolute), "login").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        await page.WaitForFunctionAsync($"() => !!window.{bridgeName}");
        return (page, context, browser, playwright);
    }
}
