using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Installation;

public sealed class PwaLifecycleTests
{
    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "JUSTINA_TEST_PARTNER_URL")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "JUSTINA_TEST_DASHBOARD_URL")]
    public async Task Published_pwa_has_installation_metadata_and_serves_only_the_shell_offline(
        string baseUrlSetting,
        string otherOriginSetting)
    {
        var baseUrl = new Uri(RequiredSetting(baseUrlSetting), UriKind.Absolute);
        var otherOrigin = new Uri(RequiredSetting(otherOriginSetting), UriKind.Absolute);
        Assert.Equal(Uri.UriSchemeHttps, baseUrl.Scheme);
        Assert.NotEqual(
            baseUrl.GetLeftPart(UriPartial.Authority),
            otherOrigin.GetLeftPart(UriPartial.Authority));

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            RequiredSetting("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT"),
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });
        var page = await context.NewPageAsync();

        var shell = await page.GotoAsync(
            baseUrl.AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(shell);
        Assert.Equal(200, shell.Status);

        var manifestResponse = await context.APIRequest.GetAsync(
            new Uri(baseUrl, "manifest.webmanifest").AbsoluteUri);
        Assert.Equal(200, manifestResponse.Status);
        using var manifest = JsonDocument.Parse(await manifestResponse.TextAsync());
        var manifestRoot = manifest.RootElement;
        Assert.False(string.IsNullOrWhiteSpace(manifestRoot.GetProperty("name").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(manifestRoot.GetProperty("short_name").GetString()));
        Assert.Equal("standalone", manifestRoot.GetProperty("display").GetString());

        var startUrl = new Uri(baseUrl, manifestRoot.GetProperty("start_url").GetString());
        Assert.Equal(baseUrl.GetLeftPart(UriPartial.Authority), startUrl.GetLeftPart(UriPartial.Authority));

        var scope = manifestRoot.TryGetProperty("scope", out var scopeElement)
            ? new Uri(baseUrl, scopeElement.GetString())
            : new Uri(baseUrl, ".");
        Assert.Equal(baseUrl.GetLeftPart(UriPartial.Authority), scope.GetLeftPart(UriPartial.Authority));
        Assert.Equal("/", scope.AbsolutePath);

        var iconSizes = manifestRoot.GetProperty("icons")
            .EnumerateArray()
            .Select(icon => icon.GetProperty("sizes").GetString())
            .ToArray();
        Assert.Contains("192x192", iconSizes);
        Assert.Contains("512x512", iconSizes);

        var registrationJson = await page.EvaluateAsync<string>("""
            async () => {
                const registration = await navigator.serviceWorker.ready;
                return JSON.stringify({
                    scope: registration.scope,
                    updateViaCache: registration.updateViaCache,
                    active: registration.active !== null
                });
            }
            """);
        using var registration = JsonDocument.Parse(registrationJson);
        Assert.Equal("none", registration.RootElement.GetProperty("updateViaCache").GetString());
        Assert.True(registration.RootElement.GetProperty("active").GetBoolean());
        Assert.Equal(
            baseUrl.GetLeftPart(UriPartial.Authority) + "/",
            registration.RootElement.GetProperty("scope").GetString());

        // The first visit installs the worker; reload once so this page is controlled by it.
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");

        var cacheSnapshotJson = await page.EvaluateAsync<string>("""
            async () => {
                const names = await caches.keys();
                const urlGroups = await Promise.all(names.map(async name => {
                    const cache = await caches.open(name);
                    const requests = await cache.keys();
                    return requests.map(request => request.url);
                }));
                return JSON.stringify({ names, urls: urlGroups.flat() });
            }
            """);
        using var cacheSnapshot = JsonDocument.Parse(cacheSnapshotJson);
        var cacheNames = cacheSnapshot.RootElement.GetProperty("names")
            .EnumerateArray()
            .Select(name => name.GetString()!)
            .ToArray();
        var cachedUrls = cacheSnapshot.RootElement.GetProperty("urls")
            .EnumerateArray()
            .Select(url => url.GetString()!)
            .ToArray();

        Assert.Contains(cacheNames, name => name.StartsWith(ShellCachePrefix(baseUrlSetting), StringComparison.Ordinal));
        Assert.Contains(new Uri(baseUrl, "index.html").AbsoluteUri, cachedUrls);
        Assert.All(cachedUrls, url =>
        {
            Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var cachedUri));
            Assert.Equal(baseUrl.GetLeftPart(UriPartial.Authority), cachedUri!.GetLeftPart(UriPartial.Authority));
        });
        Assert.DoesNotContain(cachedUrls, url => IsPathUnder(url, baseUrl, "api"));
        Assert.DoesNotContain(cachedUrls, url => IsPathUnder(url, baseUrl, "documents"));
        Assert.DoesNotContain(cachedUrls, url => Uri.TryCreate(url, UriKind.Absolute, out var cachedUri)
            && cachedUri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));

        await context.SetOfflineAsync(true);
        var deepLink = await page.GotoAsync(
            new Uri(baseUrl, "lifecycle/offline-shell-check").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(deepLink);
        Assert.Equal(200, deepLink.Status);
        var offlineHtml = await deepLink.TextAsync();
        Assert.Contains("id=\"app\"", offlineHtml, StringComparison.OrdinalIgnoreCase);

        // API/auth navigations may fail offline, but must never be replaced by the PWA shell.
        var authBody = string.Empty;
        try
        {
            var authResponse = await page.GotoAsync(
                new Uri(baseUrl, "api/v1/auth/csrf").AbsoluteUri,
                new PageGotoOptions { WaitUntil = WaitUntilState.Commit });
            if (authResponse is not null)
            {
                authBody = await authResponse.TextAsync();
            }
        }
        catch (PlaywrightException)
        {
            // A network failure is the expected result when the worker bypasses the API offline.
        }

        Assert.DoesNotContain("id=\"app\"", authBody, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL")]
    [InlineData("JUSTINA_TEST_PARTNER_URL")]
    public async Task Failed_update_keeps_the_active_worker_and_its_shell_cache(string baseUrlSetting)
    {
        var baseUrl = new Uri(RequiredSetting(baseUrlSetting), UriKind.Absolute);
        Assert.Equal(Uri.UriSchemeHttps, baseUrl.Scheme);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            RequiredSetting("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT"),
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });
        var page = await context.NewPageAsync();

        var shell = await page.GotoAsync(
            baseUrl.AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(shell);
        Assert.Equal(200, shell.Status);
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");

        var beforeJson = await page.EvaluateAsync<string>("""
            async () => {
                const registration = await navigator.serviceWorker.ready;
                const cacheNames = (await caches.keys())
                    .filter(name => (name.startsWith('offline-cache-partner-') || name.startsWith('justina-dashboard-shell-')))
                    .sort();
                const shellResponse = cacheNames.length === 0
                    ? null
                    : await (await caches.open(cacheNames[0])).match(new URL('index.html', location.href).href);
                return JSON.stringify({
                    scriptUrl: registration.active?.scriptURL ?? null,
                    workerState: registration.active?.state ?? null,
                    controllerUrl: navigator.serviceWorker.controller?.scriptURL ?? null,
                    shellCached: shellResponse !== null,
                    cacheNames
                });
            }
            """);
        using var before = JsonDocument.Parse(beforeJson);
        var activeScriptUrl = before.RootElement.GetProperty("scriptUrl").GetString();
        var controllerScriptUrl = before.RootElement.GetProperty("controllerUrl").GetString();
        var originalCacheNames = before.RootElement.GetProperty("cacheNames")
            .EnumerateArray()
            .Select(name => name.GetString()!)
            .ToArray();

        Assert.Equal(new Uri(baseUrl, "service-worker.js").AbsoluteUri, activeScriptUrl);
        Assert.Equal(activeScriptUrl, controllerScriptUrl);
        Assert.Equal("activated", before.RootElement.GetProperty("workerState").GetString());
        Assert.True(before.RootElement.GetProperty("shellCached").GetBoolean());
        Assert.NotEmpty(originalCacheNames);

        await context.SetOfflineAsync(true);
        var updateResultJson = await page.EvaluateAsync<string>("""
            async () => {
                const registration = await navigator.serviceWorker.ready;
                let updateOutcome = 'resolved';
                let updateErrorName = null;
                try {
                    await registration.update();
                } catch (error) {
                    updateOutcome = 'rejected';
                    updateErrorName = error?.name ?? null;
                }

                const cacheNames = (await caches.keys())
                    .filter(name => (name.startsWith('offline-cache-partner-') || name.startsWith('justina-dashboard-shell-')))
                    .sort();
                const shellResponse = cacheNames.length === 0
                    ? null
                    : await (await caches.open(cacheNames[0])).match(new URL('index.html', location.href).href);
                return JSON.stringify({
                    offline: navigator.onLine === false,
                    updateOutcome,
                    updateErrorName,
                    scriptUrl: registration.active?.scriptURL ?? null,
                    workerState: registration.active?.state ?? null,
                    controllerUrl: navigator.serviceWorker.controller?.scriptURL ?? null,
                    shellCached: shellResponse !== null,
                    cacheNames
                });
            }
            """);
        using var updateResult = JsonDocument.Parse(updateResultJson);
        var result = updateResult.RootElement;

        Assert.True(result.GetProperty("offline").GetBoolean());
        Assert.Equal("rejected", result.GetProperty("updateOutcome").GetString());
        Assert.Equal("TypeError", result.GetProperty("updateErrorName").GetString());
        Assert.Equal(activeScriptUrl, result.GetProperty("scriptUrl").GetString());
        Assert.Equal("activated", result.GetProperty("workerState").GetString());
        Assert.Equal(controllerScriptUrl, result.GetProperty("controllerUrl").GetString());
        Assert.True(result.GetProperty("shellCached").GetBoolean());
        Assert.Equal(
            originalCacheNames,
            result.GetProperty("cacheNames").EnumerateArray().Select(name => name.GetString()!).ToArray());
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL")]
    [InlineData("JUSTINA_TEST_PARTNER_URL")]
    public async Task Successful_update_activates_new_worker_and_cleans_the_old_shell_cache(string baseUrlSetting)
    {
        var baseUrl = new Uri(RequiredSetting(baseUrlSetting), UriKind.Absolute);
        Assert.Equal(Uri.UriSchemeHttps, baseUrl.Scheme);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            RequiredSetting("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT"),
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });

        var serveUpdatedManifest = false;
        var updatedManifestServed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? updatedManifestVersion = null;
        await context.RouteAsync("**/service-worker-assets.js", async route =>
        {
            if (!serveUpdatedManifest)
            {
                await route.ContinueAsync();
                return;
            }

            var manifestResponse = await context.APIRequest.GetAsync(route.Request.Url);
            Assert.Equal(200, manifestResponse.Status);
            var manifestText = await manifestResponse.TextAsync();
            var versionMatch = Regex.Match(manifestText, "\\\"version\\\"\\s*:\\s*\\\"(?<version>[^\\\"]+)\\\"");
            Assert.True(versionMatch.Success, "The published assets manifest must expose a version string.");

            updatedManifestVersion ??= $"{versionMatch.Groups["version"].Value}-test-{Guid.NewGuid():N}";
            var version = versionMatch.Groups["version"];
            var updatedManifestText = string.Concat(
                manifestText[..version.Index],
                updatedManifestVersion,
                manifestText[(version.Index + version.Length)..]);

            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = manifestResponse.Status,
                ContentType = "application/javascript",
                Headers = new Dictionary<string, string> { ["Cache-Control"] = "no-store" },
                Body = updatedManifestText
            });
            updatedManifestServed.TrySetResult(updatedManifestVersion);
        });

        var page = await context.NewPageAsync();
        var shell = await page.GotoAsync(
            baseUrl.AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(shell);
        Assert.Equal(200, shell.Status);
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");

        var originalCacheNames = await page.EvaluateAsync<string[]>("""
            async () => (await caches.keys())
                .filter(name => (name.startsWith('offline-cache-partner-') || name.startsWith('justina-dashboard-shell-')))
                .sort()
            """);
        Assert.NotEmpty(originalCacheNames);

        serveUpdatedManifest = true;
        await page.EvaluateAsync<bool>("""
            async () => {
                await (await navigator.serviceWorker.ready).update();
                return true;
            }
            """);
        await page.WaitForFunctionAsync("""
            async () => {
                const registration = await navigator.serviceWorker.getRegistration();
                return registration?.waiting?.state === 'installed';
            }
            """, options: new PageWaitForFunctionOptions { Timeout = 60_000 });

        Assert.Equal(
            updatedManifestVersion,
            await updatedManifestServed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.NotNull(updatedManifestVersion);
        var newCacheName = $"{ShellCachePrefix(baseUrlSetting)}{updatedManifestVersion}";
        var waitingSnapshotJson = await page.EvaluateAsync<string>("""
            async () => {
                const registration = await navigator.serviceWorker.ready;
                const cacheNames = (await caches.keys())
                    .filter(name => (name.startsWith('offline-cache-partner-') || name.startsWith('justina-dashboard-shell-')))
                    .sort();
                return JSON.stringify({
                    activeState: registration.active?.state ?? null,
                    waitingState: registration.waiting?.state ?? null,
                    cacheNames
                });
            }
            """);
        using var waitingSnapshot = JsonDocument.Parse(waitingSnapshotJson);
        Assert.Equal("activated", waitingSnapshot.RootElement.GetProperty("activeState").GetString());
        Assert.Equal("installed", waitingSnapshot.RootElement.GetProperty("waitingState").GetString());
        var cachesBeforeActivation = waitingSnapshot.RootElement.GetProperty("cacheNames")
            .EnumerateArray()
            .Select(name => name.GetString()!)
            .ToArray();
        Assert.Contains(newCacheName, cachesBeforeActivation);
        Assert.Equal(originalCacheNames, cachesBeforeActivation.Where(originalCacheNames.Contains).ToArray());

        // The published worker has no skipWaiting handler. Leave its controlled client so the waiting
        // worker can activate, then poll the same-origin Cache Storage from inherited about:blank.
        var blankNavigation = page.WaitForURLAsync(
            "about:blank",
            new PageWaitForURLOptions { WaitUntil = WaitUntilState.Commit, Timeout = 30_000 });
        await page.EvaluateAsync<bool>("() => { window.location.replace('about:blank'); return true; }");
        await blankNavigation;
        var blankStateJson = await page.EvaluateAsync<string>("""
            () => JSON.stringify({
                origin: location.origin,
                secureContext: isSecureContext,
                cacheStorageAvailable: typeof caches !== 'undefined',
                controllerUrl: navigator.serviceWorker?.controller?.scriptURL ?? null
            })
            """);
        using var blankState = JsonDocument.Parse(blankStateJson);
        Assert.Equal(baseUrl.GetLeftPart(UriPartial.Authority), blankState.RootElement.GetProperty("origin").GetString());
        Assert.True(blankState.RootElement.GetProperty("secureContext").GetBoolean());
        Assert.True(blankState.RootElement.GetProperty("cacheStorageAvailable").GetBoolean());
        Assert.Null(blankState.RootElement.GetProperty("controllerUrl").GetString());
        await page.WaitForFunctionAsync("""
            async ({ newCacheName, oldCacheNames, shellUrl }) => {
                const cacheNames = (await caches.keys())
                    .filter(name => (name.startsWith('offline-cache-partner-') || name.startsWith('justina-dashboard-shell-')));
                if (!cacheNames.includes(newCacheName)
                    || oldCacheNames.some(name => cacheNames.includes(name))) {
                    return false;
                }

                const shell = await (await caches.open(newCacheName)).match(shellUrl);
                return shell !== undefined;
            }
            """, new
        {
            newCacheName,
            oldCacheNames = originalCacheNames,
            shellUrl = new Uri(baseUrl, "index.html").AbsoluteUri
        }, new PageWaitForFunctionOptions { Timeout = 60_000 });

        var postActivationShell = await page.GotoAsync(
            baseUrl.AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(postActivationShell);
        Assert.Equal(200, postActivationShell.Status);
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");
        var activatedSnapshotJson = await page.EvaluateAsync<string>("""
            async () => {
                const registration = await navigator.serviceWorker.ready;
                const cacheNames = (await caches.keys())
                    .filter(name => (name.startsWith('offline-cache-partner-') || name.startsWith('justina-dashboard-shell-')))
                    .sort();
                const shell = await (await caches.open(cacheNames[0]))
                    .match(new URL('index.html', location.href).href);
                return JSON.stringify({
                    activeState: registration.active?.state ?? null,
                    waitingWorker: registration.waiting !== null,
                    activeScriptUrl: registration.active?.scriptURL ?? null,
                    cacheNames,
                    shellCached: shell !== undefined
                });
            }
            """);
        using var activatedSnapshot = JsonDocument.Parse(activatedSnapshotJson);
        var activated = activatedSnapshot.RootElement;
        Assert.Equal("activated", activated.GetProperty("activeState").GetString());
        Assert.False(activated.GetProperty("waitingWorker").GetBoolean());
        Assert.Equal(new Uri(baseUrl, "service-worker.js").AbsoluteUri, activated.GetProperty("activeScriptUrl").GetString());
        Assert.Equal(new[] { newCacheName }, activated.GetProperty("cacheNames").EnumerateArray().Select(name => name.GetString()!).ToArray());
        Assert.True(activated.GetProperty("shellCached").GetBoolean());
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "internal")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "partner")]
    public async Task Public_access_page_uses_only_its_origin_audience_login_method(
        string baseUrlSetting,
        string audience)
    {
        var baseUrl = new Uri(RequiredSetting(baseUrlSetting), UriKind.Absolute);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            RequiredSetting("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT"),
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });
        var page = await context.NewPageAsync();

        var response = await page.GotoAsync(
            new Uri(baseUrl, "login").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        if (string.Equals(audience, "internal", StringComparison.Ordinal))
        {
            await page.Locator("#internal-login-password").WaitForAsync();
            Assert.Equal(0, await page.Locator("#partner-email").CountAsync());
            Assert.Equal(0, await page.Locator("#partner-code").CountAsync());
        }
        else
        {
            await page.Locator("#partner-email").WaitForAsync();
            Assert.Equal(0, await page.Locator("#internal-login-password").CountAsync());
        }
    }

    private static bool IsPathUnder(string value, Uri origin, string pathSegment)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !string.Equals(uri.GetLeftPart(UriPartial.Authority), origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var normalizedPath = uri.AbsolutePath.Trim('/');
        return normalizedPath.Equals(pathSegment, StringComparison.OrdinalIgnoreCase)
            || normalizedPath.StartsWith(pathSegment + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string RequiredSetting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.False(string.IsNullOrWhiteSpace(value), $"The test runner must set {name}.");
        return value!;
    }
    private static string ShellCachePrefix(string baseUrlSetting) => baseUrlSetting switch
    {
        "JUSTINA_TEST_DASHBOARD_URL" => "justina-dashboard-shell-",
        "JUSTINA_TEST_PARTNER_URL" => "offline-cache-partner-",
        _ => throw new ArgumentOutOfRangeException(nameof(baseUrlSetting))
    };
}
