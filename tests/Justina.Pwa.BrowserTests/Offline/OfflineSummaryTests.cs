using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Offline;

/// <summary>
/// T061 retains an anonymous Cache API boundary that works before or after the route is
/// implemented. T062 owns the exact 401/no-store response contract; T065/T066 own the
/// production store and authenticated consent/lifecycle behavior.
/// </summary>
public sealed class OfflineSummaryTests
{
    private const string OfflineSecret = "CobaltRiver! 7 Lanterns @ Dawn";
    private const string SummaryText = "private-test-payload-must-only-exist-as-ciphertext";

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL")]
    [InlineData("JUSTINA_TEST_PARTNER_URL")]
    public async Task Anonymous_browser_cannot_read_offline_summaries(string baseUrlSetting)
    {
        var baseUrlValue = Environment.GetEnvironmentVariable(baseUrlSetting);
        var browserEndpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(baseUrlValue) || string.IsNullOrWhiteSpace(browserEndpoint),
            $"Set {baseUrlSetting} and JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT to run anonymous offline-summary browser coverage.");

        var baseUrl = new Uri(baseUrlValue!, UriKind.Absolute);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            browserEndpoint!,
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });
        var page = await context.NewPageAsync();

        var shell = await page.GotoAsync(
            baseUrl.AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(shell);
        Assert.Equal(200, shell.Status);

        // Make this page controlled so the request also exercises the published worker's
        // Cache API boundary, not just the network response.
        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");

        var result = await page.EvaluateAsync<JsonElement>("""
            async () => {
              const response = await fetch('/api/v1/offline-summaries', {
                credentials: 'include',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
              });
              return {
                status: response.status,
                body: await response.text(),
                cachedSummaryApiUrls: (await Promise.all((await caches.keys()).map(async name => {
                  const cache = await caches.open(name);
                  return (await cache.keys())
                    .map(request => request.url)
                    .filter(url => new URL(url).pathname === '/api/v1/offline-summaries');
                }))).flat()
              };
            }
            """);

        var status = result.GetProperty("status").GetInt32();
        Assert.True(status is 401 or 404,
            $"The anonymous route should deny access when implemented, or remain absent until T062; received {status}.");
        var body = result.GetProperty("body").GetString() ?? string.Empty;
        foreach (var field in new[]
        {
            "localAlias",
            "pendingCount",
            "permissionsVersion",
            "syncedAt",
            "expiresAt",
            "attendanceId"
        })
        {
            Assert.False(body.Contains(field, StringComparison.OrdinalIgnoreCase),
                $"An anonymous response must not contain offline-summary field '{field}'.");
        }

        Assert.Empty(result.GetProperty("cachedSummaryApiUrls").EnumerateArray());
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "Dashboard")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "Partner")]
    public async Task Offline_summary_store_encrypts_persisted_data_and_keeps_the_secret_in_memory(
        string baseUrlSetting,
        string clientName)
    {
        var (page, context, browser, playwright) = await OpenConfiguredOriginAsync(baseUrlSetting);
        using (playwright)
        await using (browser)
        await using (context)
        {
            var sourcePath = GetStoreScriptPath(clientName);
            await page.AddScriptTagAsync(new PageAddScriptTagOptions
            {
                Content = await File.ReadAllTextAsync(sourcePath)
            });

            var result = await page.EvaluateAsync<JsonElement>("""
                async ({ secret, privateText }) => {
                  const store = window.JustinaOfflineSummaryStore;
                  await store.setUserNamespace('internal-user-id-opaque-91');
                  await store.clear();
                  store.setSecret(secret);
                  const apiResponse = {
                    permissionsVersion: 'partner-revision-token-opaque-4',
                    syncedAt: '2026-10-23T12:00:00.000Z',
                    expiresAt: '2026-10-24T12:00:00.000Z',
                    items: [{
                      localAlias: 'case-alias-7d249e',
                      stage: 'documents',
                      status: 'awaiting_documents',
                      pendingCount: 2,
                      privateNote: privateText
                    }]
                  };
                  const summary = apiResponse.items[0];
                  const originalConsole = { ...console };
                  const logs = [];
                  for (const method of ['debug', 'info', 'log', 'warn', 'error']) {
                    console[method] = (...values) => logs.push(values.map(String).join(' '));
                  }
                  await store.put(summary, {
                    permissionsVersion: apiResponse.permissionsVersion,
                    syncedAt: apiResponse.syncedAt,
                    expiresAt: apiResponse.expiresAt
                  });
                  const databases = await indexedDB.databases();
                  const databaseName = store.databaseName;
                  const db = await new Promise((resolve, reject) => {
                    const request = indexedDB.open(databaseName);
                    request.onsuccess = () => resolve(request.result);
                    request.onerror = () => reject(request.error);
                  });
                  const persisted = await new Promise((resolve, reject) => {
                    const request = db.transaction(store.objectStoreName, 'readonly')
                      .objectStore(store.objectStoreName).getAll();
                    request.onsuccess = () => resolve(request.result);
                    request.onerror = () => reject(request.error);
                  });
                  db.close();
                  const decrypted = await store.get(summary.localAlias);
                  store.lock();
                  let lockedReadRejected = false;
                  try { await store.get(summary.localAlias); }
                  catch { lockedReadRejected = true; }
                  store.setSecret(secret);
                  const decryptedAfterUnlock = await store.get(summary.localAlias);
                  for (const method of ['debug', 'info', 'log', 'warn', 'error']) {
                    console[method] = originalConsole[method];
                  }
                  const persistentText = JSON.stringify({
                    localStorage: Object.entries(localStorage),
                    sessionStorage: Object.entries(sessionStorage),
                    persisted
                  });
                  const stored = persisted[0];
                  return {
                    origin: location.origin,
                    userIdentifier: 'internal-user-id-opaque-91',
                    databaseName,
                    knownDatabase: databases.some(database => database.name === databaseName),
                    objectStoreName: store.objectStoreName,
                    persisted,
                    decrypted,
                    decryptedAfterUnlock,
                    lockedReadRejected,
                    logs,
                    secretInPersistentStorage: persistentText.includes(secret),
                    plaintextInPersistentStorage: persistentText.includes(privateText),
                    envelopeKeys: Object.keys(stored).sort(),
                    ciphertext: stored.ciphertext,
                    envelopeVersion: stored.version,
                  };
                }
                """, new { secret = OfflineSecret, privateText = SummaryText });

            Assert.True(result.GetProperty("knownDatabase").GetBoolean());
            var origin = result.GetProperty("origin").GetString()!;
            Assert.StartsWith("justina-offline-summaries-v1-", result.GetProperty("databaseName").GetString());
            Assert.Contains(Uri.EscapeDataString(origin), result.GetProperty("databaseName").GetString());
            Assert.DoesNotContain(result.GetProperty("userIdentifier").GetString()!, result.GetProperty("databaseName").GetString());
            Assert.Equal("summaries", result.GetProperty("objectStoreName").GetString());
            Assert.False(result.GetProperty("secretInPersistentStorage").GetBoolean());
            Assert.False(result.GetProperty("plaintextInPersistentStorage").GetBoolean());
            Assert.True(result.GetProperty("lockedReadRejected").GetBoolean());
            Assert.Empty(result.GetProperty("logs").EnumerateArray());
            Assert.Equal(1, result.GetProperty("envelopeVersion").GetInt32());
            Assert.NotEqual(SummaryText, result.GetProperty("ciphertext").GetString());
            Assert.Equal(
                new[] { "ciphertext", "createdAt", "format", "iterations", "iv", "kdf", "key", "salt", "version" },
                result.GetProperty("envelopeKeys").EnumerateArray().Select(value => value.GetString()).ToArray());

            var decrypted = result.GetProperty("decrypted");
            Assert.Equal("case-alias-7d249e", decrypted.GetProperty("localAlias").GetString());
            Assert.Equal("documents", decrypted.GetProperty("stage").GetString());
            Assert.Equal("awaiting_documents", decrypted.GetProperty("status").GetString());
            Assert.Equal(2, decrypted.GetProperty("pendingCount").GetInt32());
            Assert.Equal("partner-revision-token-opaque-4", decrypted.GetProperty("permissionsVersion").GetString());
            Assert.False(decrypted.TryGetProperty("privateNote", out _));
            Assert.Equal("case-alias-7d249e", result.GetProperty("decryptedAfterUnlock").GetProperty("localAlias").GetString());
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "Dashboard")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "Partner")]
    public async Task Offline_summary_store_separates_user_databases_without_persisting_the_identifier(
        string baseUrlSetting,
        string clientName)
    {
        var (page, context, browser, playwright) = await OpenConfiguredOriginAsync(baseUrlSetting);
        using (playwright)
        await using (browser)
        await using (context)
        {
            var storeScript = await File.ReadAllTextAsync(GetStoreScriptPath(clientName));
            await page.AddScriptTagAsync(new PageAddScriptTagOptions { Content = storeScript });
            var result = await page.EvaluateAsync<JsonElement>("""
                async ({ script, secret }) => {
                  const first = window.JustinaOfflineSummaryStore;
                  const firstIdentifier = 'private-user-identifier-a-55d3';
                  await first.setUserNamespace(firstIdentifier);
                  first.setSecret(secret);
                  await first.put({
                    localAlias: 'same-local-alias',
                    stage: 'review',
                    status: 'pending',
                    pendingCount: 1,
                    syncedAt: '2026-10-23T12:00:00.000Z',
                    expiresAt: '2026-10-24T12:00:00.000Z',
                    permissionsVersion: 'revision-token-opaque-9'
                  });
                  const firstDatabase = first.databaseName;

                  const scriptElement = document.createElement('script');
                  scriptElement.textContent = script;
                  document.head.appendChild(scriptElement);
                  const second = window.JustinaOfflineSummaryStore;
                  const secondIdentifier = 'private-user-identifier-b-8a21';
                  await second.setUserNamespace(secondIdentifier);
                  second.setSecret(secret);
                  const secondDatabase = second.databaseName;
                  const secondUserRead = await second.get('same-local-alias');
                  const firstUserRead = await first.get('same-local-alias');
                  return {
                    firstDatabase,
                    secondDatabase,
                    firstIdentifierInDatabase: firstDatabase.includes(firstIdentifier),
                    secondIdentifierInDatabase: secondDatabase.includes(secondIdentifier),
                    namesDiffer: firstDatabase !== secondDatabase,
                    secondUserCannotReadFirstUsersSummary: secondUserRead === null,
                    firstUserCanReadOwnSummary: firstUserRead?.localAlias === 'same-local-alias',
                    rawIdentifiersPersisted: JSON.stringify(await indexedDB.databases())
                      .includes(firstIdentifier) || JSON.stringify(await indexedDB.databases()).includes(secondIdentifier)
                  };
                }
                """, new { script = storeScript, secret = OfflineSecret });

            Assert.True(result.GetProperty("namesDiffer").GetBoolean());
            Assert.True(result.GetProperty("secondUserCannotReadFirstUsersSummary").GetBoolean());
            Assert.True(result.GetProperty("firstUserCanReadOwnSummary").GetBoolean());
            Assert.False(result.GetProperty("firstIdentifierInDatabase").GetBoolean());
            Assert.False(result.GetProperty("secondIdentifierInDatabase").GetBoolean());
            Assert.False(result.GetProperty("rawIdentifiersPersisted").GetBoolean());
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "Dashboard")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "Partner")]
    public async Task Offline_summary_store_rejects_weak_secret_and_accepts_a_strong_secret(
        string baseUrlSetting,
        string clientName)
    {
        var (page, context, browser, playwright) = await OpenConfiguredOriginAsync(baseUrlSetting);
        using (playwright)
        await using (browser)
        await using (context)
        {
            await page.AddScriptTagAsync(new PageAddScriptTagOptions
            {
                Content = await File.ReadAllTextAsync(GetStoreScriptPath(clientName))
            });
            var result = await page.EvaluateAsync<JsonElement>("""
                () => {
                  const store = window.JustinaOfflineSummaryStore;
                  let weakRejected = false;
                  let validationMessage = '';
                  try { store.setSecret('Password123!'); }
                  catch (error) { weakRejected = true; validationMessage = String(error?.message ?? error); }
                  let strongAccepted = true;
                  try { store.setSecret('CobaltRiver! 7 Lanterns @ Dawn'); }
                  catch { strongAccepted = false; }
                  return { weakRejected, validationMessage, strongAccepted };
                }
                """);

            Assert.True(result.GetProperty("weakRejected").GetBoolean());
            Assert.Contains("20 characters", result.GetProperty("validationMessage").GetString());
            Assert.Contains("3 types", result.GetProperty("validationMessage").GetString());
            Assert.True(result.GetProperty("strongAccepted").GetBoolean());
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "Dashboard")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "Partner")]
    public async Task Offline_summary_store_rejects_a_wrong_secret_without_exposing_data(
        string baseUrlSetting,
        string clientName)
    {
        var (page, context, browser, playwright) = await OpenConfiguredOriginAsync(baseUrlSetting);
        using (playwright)
        await using (browser)
        await using (context)
        {
            await page.AddScriptTagAsync(new PageAddScriptTagOptions
            {
                Content = await File.ReadAllTextAsync(GetStoreScriptPath(clientName))
            });
            var result = await page.EvaluateAsync<JsonElement>("""
                async ({ secret, wrongSecret, privateText }) => {
                  const store = window.JustinaOfflineSummaryStore;
                  await store.setUserNamespace('partner-user-id-opaque-12');
                  await store.clear();
                  store.setSecret(secret);
                  await store.put({
                    localAlias: 'wrong-secret-case',
                    stage: 'review',
                    status: 'in_progress',
                    pendingCount: 1,
                    syncedAt: '2026-10-23T12:00:00.000Z',
                    expiresAt: '2026-10-24T12:00:00.000Z',
                    permissionsVersion: 'internal-role-hash-opaque-v2',
                    privateNote: privateText
                  });
                  store.setSecret(wrongSecret);
                  try {
                    await store.get('wrong-secret-case');
                    return { rejected: false, error: '', secretInError: false, plaintextInError: false };
                  } catch (error) {
                    const message = String(error?.message ?? error);
                    return {
                      rejected: true,
                      error: message,
                      secretInError: message.includes(secret) || message.includes(wrongSecret),
                      plaintextInError: message.includes(privateText)
                    };
                  }
                }
                """, new { secret = OfflineSecret, wrongSecret = "DifferentStrongPhrase# 5 Magnolia", privateText = SummaryText });

            Assert.True(result.GetProperty("rejected").GetBoolean());
            Assert.Equal("Unable to decrypt offline summary.", result.GetProperty("error").GetString());
            Assert.False(result.GetProperty("secretInError").GetBoolean());
            Assert.False(result.GetProperty("plaintextInError").GetBoolean());
        }
    }

    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL", "Dashboard")]
    [InlineData("JUSTINA_TEST_PARTNER_URL", "Partner")]
    public async Task Offline_summary_store_fails_safely_when_indexed_db_quota_is_exceeded(
        string baseUrlSetting,
        string clientName)
    {
        var (page, context, browser, playwright) = await OpenConfiguredOriginAsync(baseUrlSetting);
        using (playwright)
        await using (browser)
        await using (context)
        {
            await page.AddScriptTagAsync(new PageAddScriptTagOptions
            {
                Content = await File.ReadAllTextAsync(GetStoreScriptPath(clientName))
            });
            var result = await page.EvaluateAsync<JsonElement>("""
                async ({ secret, privateText }) => {
                  const store = window.JustinaOfflineSummaryStore;
                  await store.setUserNamespace('internal-user-id-opaque-35');
                  await store.clear();
                  store.setSecret(secret);
                  const originalPut = IDBObjectStore.prototype.put;
                  IDBObjectStore.prototype.put = function () {
                    throw new DOMException('Quota exceeded', 'QuotaExceededError');
                  };
                  try {
                    await store.put({
                      localAlias: 'quota-case',
                      stage: 'review',
                      status: 'pending',
                      pendingCount: 1,
                      syncedAt: '2026-10-23T12:00:00.000Z',
                      expiresAt: '2026-10-24T12:00:00.000Z',
                      permissionsVersion: 'internal-role-hash-opaque-v1',
                      privateNote: privateText
                    });
                    return { rejected: false, error: '', secretInError: false, plaintextInError: false };
                  } catch (error) {
                    const message = String(error?.message ?? error);
                    return {
                      rejected: true,
                      error: message,
                      secretInError: message.includes(secret),
                      plaintextInError: message.includes(privateText)
                    };
                  } finally {
                    IDBObjectStore.prototype.put = originalPut;
                  }
                }
                """, new { secret = OfflineSecret, privateText = SummaryText });

            Assert.True(result.GetProperty("rejected").GetBoolean());
            Assert.Equal("Offline summary could not be saved.", result.GetProperty("error").GetString());
            Assert.False(result.GetProperty("secretInError").GetBoolean());
            Assert.False(result.GetProperty("plaintextInError").GetBoolean());
        }
    }

    private static async Task<(IPage Page, IBrowserContext Context, IBrowser Browser, IPlaywright Playwright)> OpenConfiguredOriginAsync(
        string baseUrlSetting)
    {
        var baseUrlValue = Environment.GetEnvironmentVariable(baseUrlSetting);
        var browserEndpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(baseUrlValue) || string.IsNullOrWhiteSpace(browserEndpoint),
            $"Set {baseUrlSetting} and JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT to run offline-summary store browser coverage.");

        var playwright = await Playwright.CreateAsync();
        IBrowser? browser = null;
        IBrowserContext? context = null;
        try
        {
            browser = await playwright.Chromium.ConnectAsync(
                browserEndpoint!,
                new BrowserTypeConnectOptions { Timeout = 45_000 });
            context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });
            var page = await context.NewPageAsync();
            IResponse? response;
            try
            {
                response = await page.GotoAsync(
                    new Uri(baseUrlValue!, UriKind.Absolute).AbsoluteUri,
                    new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 15_000 });
            }
            catch (PlaywrightException exception)
            {
                await context.DisposeAsync();
                await browser.DisposeAsync();
                playwright.Dispose();
                Assert.Skip($"Browser endpoint or {baseUrlSetting} is unavailable: {exception.GetType().Name}.");
                throw;
            }

            if (response is null || !response.Ok)
            {
                var status = response?.Status.ToString() ?? "no response";
                await context.DisposeAsync();
                await browser.DisposeAsync();
                playwright.Dispose();
                Assert.Skip($"Configured browser endpoint {baseUrlSetting} did not serve a shell ({status}).");
            }

            return (page, context, browser, playwright);
        }
        catch
        {
            if (context is not null) await context.DisposeAsync();
            if (browser is not null) await browser.DisposeAsync();
            playwright.Dispose();
            throw;
        }
    }

    private static string GetStoreScriptPath(string clientName)
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        var start = new DirectoryInfo(AppContext.BaseDirectory);
        foreach (var directory in new[] { current, start })
        {
            for (var candidate = directory; candidate is not null; candidate = candidate.Parent)
            {
                if (File.Exists(Path.Combine(candidate.FullName, "Justina.slnx")))
                {
                    var clientFolder = clientName == "Dashboard" ? "Justina.Dashboard.Client" : "Justina.Partner.Client";
                    var path = Path.Combine(candidate.FullName, "src", clientFolder, "wwwroot", "js", "offline-summary-store.js");
                    Assert.True(File.Exists(path), $"Expected production offline-summary store at {path}.");
                    return path;
                }
            }
        }

        throw new DirectoryNotFoundException("Could not locate the Justina repository root for production browser assets.");
    }
}
