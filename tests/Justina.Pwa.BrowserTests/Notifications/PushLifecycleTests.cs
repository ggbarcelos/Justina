using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Notifications;

/// <summary>
/// Browser lifecycle coverage for the Dashboard and Partner push bridges. Push API and HTTP
/// responses are deterministic test doubles; this suite does not claim physical push delivery.
/// </summary>
public sealed class PushLifecycleTests
{
    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "justinaPush", "internal")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "justinaPartnerPush", "partner")]
    public async Task Explicit_activation_denial_and_unsupported_are_handled_without_implicit_subscription(
        string baseUrlSetting, string bridgeName, string audience)
    {
        var (page, context, browser, playwright) = await OpenLoginAsync(baseUrlSetting, bridgeName);
        using (playwright)
        await using (browser)
        await using (context)
        {
            await StubApiAsync(page, audience);
            await page.EvaluateAsync("""
                () => {
                window.__pushPermission = 'denied';
                window.__permissionRequests = 0;
                Object.defineProperty(window, 'Notification', { configurable: true, value: {
                    get permission() { return window.__pushPermission; },
                    requestPermission() { window.__permissionRequests++; return Promise.resolve(window.__pushPermission); }
                }});
                }
                """);
            await page.EvaluateAsync($"async () => window.{bridgeName}.setSession('test-account-a')");
            var denied = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.activate())");
            Assert.Contains("denied", denied, StringComparison.Ordinal);
            Assert.Equal(0, await page.EvaluateAsync<int>("() => window.__permissionRequests"));

            await page.EvaluateAsync("""() => Object.defineProperty(window, 'Notification', { configurable: true, value: undefined })""");
            var unsupported = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.activate())");
            Assert.Contains("unsupported", unsupported, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, await page.EvaluateAsync<int>("() => window.__permissionRequests"));
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "justinaPush", "internal")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "justinaPartnerPush", "partner")]
    public async Task Subscribe_uses_explicit_gesture_and_reconciles_rotated_subscription_from_getSubscription(
        string baseUrlSetting, string bridgeName, string audience)
    {
        var (page, context, browser, playwright) = await OpenLoginAsync(baseUrlSetting, bridgeName);
        using (playwright)
        await using (browser)
        await using (context)
        {
            var putBodies = new List<string>();
            var apiPaths = new List<string>();
            await StubApiAsync(page, audience, request =>
            {
                apiPaths.Add(new Uri(request.Url).AbsolutePath);
                if (request.Method == "PUT" && request.Url.Contains("/notifications/push/subscriptions", StringComparison.Ordinal))
                    putBodies.Add(request.PostData ?? "");
            });
            await page.EvaluateAsync("""
                () => {
                window.__pushPermission = 'default';
                window.__permissionRequests = 0;
                window.__pushEndpoint = 'https://push.example.test/subscription-one';
                Object.defineProperty(window, 'Notification', { configurable: true, value: {
                    get permission() { return window.__pushPermission; },
                    requestPermission() { window.__permissionRequests++; window.__pushPermission = 'granted'; return Promise.resolve('granted'); }
                }});
                const registration = Object.getOwnPropertyDescriptor(ServiceWorkerContainer.prototype, 'ready');
                Object.defineProperty(navigator.serviceWorker, 'getRegistration', { configurable: true, value: () => navigator.serviceWorker.ready });
                Object.defineProperty(navigator.serviceWorker, 'ready', { configurable: true, get: () => Promise.resolve({
                    active: { state: "activated" },
                    pushManager: {
                        async getSubscription() { window.__getSubscriptionCalls++; return window.__nativeSubscription; },
                        async subscribe(options) {
                            window.__subscribeCalls++;
                            window.__subscribeOptions = options;
                            window.__nativeSubscription = {
                                toJSON: () => ({ endpoint: window.__pushEndpoint, expirationTime: null, keys: { p256dh: 'public-key', auth: 'auth-key' } }),
                                async unsubscribe() { window.__unsubscribed = true; return true; }
                            };
                            return window.__nativeSubscription;
                        }
                    }, async getNotifications() { return []; }
                }) });
                window.__getSubscriptionCalls = 0; window.__subscribeCalls = 0;
                window.__unusedReadyDescriptor = Boolean(registration);
                }
                """);
            await page.EvaluateAsync($"async () => window.{bridgeName}.setSession('test-account-a')");
            Assert.Equal(0, await page.EvaluateAsync<int>("() => window.__subscribeCalls"));
            Assert.Empty(putBodies);

            var activated = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.activate())");
            Assert.Contains("success", activated, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, await page.EvaluateAsync<int>("() => window.__permissionRequests"));
            Assert.Equal(1, await page.EvaluateAsync<int>("() => window.__subscribeCalls"));
            Assert.Contains("userVisibleOnly", await page.EvaluateAsync<string>("() => JSON.stringify(window.__subscribeOptions)"), StringComparison.Ordinal);
            Assert.Single(putBodies);

            // Simulate a browser subscription rotation. Reconciliation observes it through
            // getSubscription; no pushsubscriptionchange event is dispatched.
            await page.EvaluateAsync("""
                () => {
                window.__pushEndpoint = 'https://push.example.test/subscription-two';
                window.__nativeSubscription = {
                    toJSON: () => ({ endpoint: window.__pushEndpoint, expirationTime: null, keys: { p256dh: 'rotated-public-key', auth: 'rotated-auth-key' } }),
                    async unsubscribe() { window.__unsubscribed = true; return true; }
                };
                }
                """);
            await page.EvaluateAsync($"async () => window.{bridgeName}.reconcile()");
            Assert.True(await page.EvaluateAsync<int>("() => window.__getSubscriptionCalls") >= 2);
            await page.EvaluateAsync($"async () => window.{bridgeName}.activate()");
            Assert.Equal(2, putBodies.Count);
            using var first = JsonDocument.Parse(putBodies[0]);
            using var rotated = JsonDocument.Parse(putBodies[1]);
            Assert.Equal("https://push.example.test/subscription-one", first.RootElement.GetProperty("endpoint").GetString());
            Assert.Equal("https://push.example.test/subscription-two", rotated.RootElement.GetProperty("endpoint").GetString());
            Assert.All(putBodies, body => Assert.DoesNotContain("test-account-a", body, StringComparison.Ordinal));

            await page.EvaluateAsync($"async () => window.{bridgeName}.updatePreference({{ eventType: 'Reminder', isEnabled: false, version: 1 }})");
            Assert.Contains(apiPaths, path => path.EndsWith("/notifications/preferences/Reminder/push", StringComparison.Ordinal));
            Assert.DoesNotContain(apiPaths, path => path.Contains("offline-summaries", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "justinaPush", "internal")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "justinaPartnerPush", "partner")]
    public async Task Logout_offline_and_failed_delete_clear_local_capabilities_without_cross_account_transfer(
        string baseUrlSetting, string bridgeName, string audience)
    {
        var (page, context, browser, playwright) = await OpenLoginAsync(baseUrlSetting, bridgeName);
        using (playwright)
        await using (browser)
        await using (context)
        {
            var deleteCalls = 0;
            await StubApiAsync(page, audience, request =>
            {
                if (request.Method == "DELETE") deleteCalls++;
            }, deleteStatus: 503);
            await page.EvaluateAsync("""
                () => {
                window.__pushPermission = 'granted'; window.__nativeSubscription = {
                    toJSON: () => ({ endpoint: 'https://push.example.test/secret', expirationTime: null, keys: { p256dh: 'secret-public', auth: 'secret-auth' } }),
                    async unsubscribe() { window.__unsubscribed = true; return true; }
                };
                Object.defineProperty(window, 'Notification', { configurable: true, value: { get permission() { return 'granted'; } } });
                Object.defineProperty(navigator.serviceWorker, 'getRegistration', { configurable: true, value: () => navigator.serviceWorker.ready });
                Object.defineProperty(navigator.serviceWorker, 'ready', { configurable: true, get: () => Promise.resolve({
                    active: { state: "activated" },
                    pushManager: { async getSubscription() { return window.__nativeSubscription; } },
                    async getNotifications() { return [{ close() { window.__notificationClosed = true; } }]; }
                }) });
                }
                """);
            await page.EvaluateAsync($"async () => window.{bridgeName}.setSession('account-before')");
            await page.EvaluateAsync($"async () => window.{bridgeName}.activate()");
            var deactivated = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.deactivate())");
            Assert.Contains("\"remoteRevocationConfirmed\":false", deactivated, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, deleteCalls);
            Assert.True(await page.EvaluateAsync<bool>("() => window.__unsubscribed === true"));
            Assert.True(await page.EvaluateAsync<bool>("() => window.__notificationClosed === true"));

            await context.SetOfflineAsync(true);
            var ended = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.endSession())");
            Assert.Contains("\"pendingRevocationPersisted\":true", ended, StringComparison.OrdinalIgnoreCase);
            var blocked = await page.EvaluateAsync<string>($"async () => JSON.stringify(await window.{bridgeName}.setSession('account-after'))");
            Assert.Contains("revogação", blocked, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("account-after", blocked, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "internal")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "partner")]
    public async Task Published_worker_keeps_push_generic_and_click_navigation_same_origin_after_update(
        string baseUrlSetting, string audience)
    {
        var baseUrl = new Uri(RequiredSetting(baseUrlSetting), UriKind.Absolute);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            RequiredSetting("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT"), new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });
        var page = await context.NewPageAsync();
        var response = await page.GotoAsync(baseUrl.AbsoluteUri, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");
        var registration = await page.EvaluateAsync<string>("async () => { const r = await navigator.serviceWorker.ready; await r.update(); return r.active.scriptURL; }");
        Assert.Equal(new Uri(baseUrl, "service-worker.js").AbsoluteUri, registration);
        var workerResponse = await context.APIRequest.GetAsync(new Uri(baseUrl, "service-worker.js").AbsoluteUri);
        Assert.Equal(200, workerResponse.Status);
        var worker = await workerResponse.TextAsync();
        Assert.Contains("showNotification('Justina'", worker, StringComparison.Ordinal);
        Assert.Contains("event.waitUntil", worker, StringComparison.Ordinal);
        Assert.Contains("notificationId", worker, StringComparison.Ordinal);
        Assert.Contains("notifications/open", worker, StringComparison.Ordinal);
        Assert.Contains(audience == "internal"
            ? "Há uma atualização disponível. Abra o painel para consultar."
            : "Você tem uma atualização disponível.", worker, StringComparison.Ordinal);
        Assert.Contains("data: notificationId ? { notificationId } : {}", worker, StringComparison.Ordinal);
        Assert.DoesNotContain("email", worker, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("legalName", worker, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("capability", worker, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(audience == "internal" ? "justina-dashboard-" : "justina-partner-", worker, StringComparison.Ordinal);
        const string notificationIdPolicy = "^[A-Za-z0-9_-]{1,128}$";
        Assert.Contains($"/{notificationIdPolicy}/", worker, StringComparison.Ordinal);
        Assert.DoesNotMatch(notificationIdPolicy, "https://attacker.example.test/path");
        Assert.DoesNotContain("payload.url", worker, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("event.notification.data?.url", worker, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(audience == "internal"
            ? "new URL(notificationId ? `notifications/open?notificationId=${encodeURIComponent(notificationId)}` : './', scopeUrl).href"
            : "new URL('notifications/open', scopeUrl)", worker, StringComparison.Ordinal);

        // Push handlers accept only an opaque notification identifier. Payloads and
        // capabilities must not be copied into application storage or the Cache API.
        var storage = await page.EvaluateAsync<string>("""
            async () => JSON.stringify({
            local: Object.keys(localStorage), session: Object.keys(sessionStorage),
            databases: (await indexedDB.databases()).map(db => db.name), caches: await caches.keys()
            })
            """);
        Assert.DoesNotContain("endpoint", storage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("payload", storage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("auth", storage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", storage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", 401)]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", 404)]
    [InlineData("JUSTINA_TEST_PARTNER_URL", 401)]
    [InlineData("JUSTINA_TEST_PARTNER_URL", 404)]
    public async Task In_flight_notification_click_reauthorizes_and_hides_expired_or_revoked_resources(
        string baseUrlSetting, int resolveStatus)
    {
        var baseUrl = new Uri(RequiredSetting(baseUrlSetting), UriKind.Absolute);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            RequiredSetting("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT"), new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR", ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var audience = baseUrlSetting == "JUSTINA_TEST_PARTNER_URL" ? "partner" : "internal";
        await page.RouteAsync("**/api/v1/auth/session", route => route.FulfillAsync(new()
        {
            Status = 200, ContentType = "application/json",
            Body = JsonSerializer.Serialize(new { user = new { id = Guid.NewGuid(), email = "user@example.test", name = "Test" },
                audience, visibleMenus = new[] { "notifications" }, permissionsVersion = "1", expiresAt = DateTimeOffset.UtcNow.AddHours(1) })
        }));
        var resolveCalls = 0;
        await page.RouteAsync("**/api/v1/notifications/*/resolve", async route =>
        {
            resolveCalls++;
            await route.FulfillAsync(new RouteFulfillOptions { Status = resolveStatus, ContentType = "application/json", Body = "{}" });
        });
        var target = new Uri(baseUrl, "notifications/open?notificationId=9f0d84a4-10b8-4a45-83fd-5651c7e85b99");
        await page.GotoAsync(target.AbsoluteUri, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.GetByText("Este aviso não está disponível").WaitForAsync();
        Assert.Equal(1, resolveCalls);
        Assert.Equal(baseUrl.GetLeftPart(UriPartial.Authority), new Uri(page.Url).GetLeftPart(UriPartial.Authority));
    }

    private static async Task StubApiAsync(IPage page, string audience, Action<IRequest>? observe = null, int deleteStatus = 204)
    {
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var request = route.Request;
            observe?.Invoke(request);
            var path = new Uri(request.Url).AbsolutePath;
            if (path.EndsWith("/auth/csrf", StringComparison.Ordinal))
                await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"token\":\"csrf-test\"}" });
            else if (path.EndsWith("/notifications/push/configuration", StringComparison.Ordinal))
                await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"available\":true,\"publicKey\":\"BAbcdefghijklmnopqrstuvwxyz0123456789abcdefghijk\",\"vapidKeyId\":\"key-test\"}" });
            else if (path.EndsWith("/notifications/push/subscriptions", StringComparison.Ordinal) && request.Method == "GET")
                await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = $"[{{\"id\":\"subscription-test\",\"state\":\"active\",\"audience\":\"{audience}\"}}]" });
            else if (path.EndsWith("/notifications/preferences", StringComparison.Ordinal) && request.Method == "GET")
                await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "[{\"eventType\":\"Reminder\",\"channel\":\"push\",\"isEnabled\":true,\"version\":1}]" });
            else if (path.Contains("/notifications/push/subscriptions/", StringComparison.Ordinal) && request.Method == "DELETE")
                await route.FulfillAsync(new RouteFulfillOptions { Status = deleteStatus });
            else if (path.Contains("/notifications/push/subscriptions", StringComparison.Ordinal) && request.Method == "PUT")
                await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"subscriptionId\":\"subscription-test\"}" });
            else if (path.Contains("/notifications/preferences/", StringComparison.Ordinal) && request.Method == "PUT")
                await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{\"version\":2}" });
            else if (path.EndsWith("/auth/logout", StringComparison.Ordinal))
                await route.FulfillAsync(new RouteFulfillOptions { Status = 204 });
            else
                await route.FulfillAsync(new RouteFulfillOptions { Status = 404 });
        });
    }

    private static async Task<(IPage Page, IBrowserContext Context, IBrowser Browser, IPlaywright Playwright)> OpenLoginAsync(
        string baseUrlSetting, string bridgeName)
    {
        var baseUrl = Environment.GetEnvironmentVariable(baseUrlSetting);
        var endpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(endpoint),
            $"Set {baseUrlSetting} and JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT to run push lifecycle coverage.");
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.ConnectAsync(endpoint!, new BrowserTypeConnectOptions { Timeout = 45_000 });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR", ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        var response = await page.GotoAsync(new Uri(new Uri(baseUrl!, UriKind.Absolute), "login").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        await page.WaitForFunctionAsync($"() => !!window.{bridgeName}");
        return (page, context, browser, playwright);
    }

    private static string RequiredSetting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.False(string.IsNullOrWhiteSpace(value), $"The test runner must set {name}.");
        return value!;
    }
}
