using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests;

public sealed class PublishedPwaSmokeTests
{
    [Theory]
    [InlineData("JUSTINA_TEST_DASHBOARD_URL")]
    [InlineData("JUSTINA_TEST_PARTNER_URL")]
    public async Task Published_pwa_serves_shell_manifest_and_service_worker(string baseUrlSetting)
    {
        var browserEndpoint = RequiredSetting("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        var baseUrl = new Uri(RequiredSetting(baseUrlSetting), UriKind.Absolute);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(
            browserEndpoint,
            new BrowserTypeConnectOptions { Timeout = 45_000 });
        await using var context = await browser.NewContextAsync(
            new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "pt-BR" });
        var page = await context.NewPageAsync();

        var shell = await page.GotoAsync(
            baseUrl.AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.NotNull(shell);
        Assert.Equal(200, shell.Status);

        var html = await shell.TextAsync();
        Assert.Contains("<html", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("manifest.webmanifest", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("serviceWorker.register", html, StringComparison.OrdinalIgnoreCase);

        var manifest = await context.APIRequest.GetAsync(new Uri(baseUrl, "manifest.webmanifest").AbsoluteUri);
        Assert.Equal(200, manifest.Status);
        Assert.Contains("name", await manifest.TextAsync(), StringComparison.OrdinalIgnoreCase);

        var worker = await context.APIRequest.GetAsync(new Uri(baseUrl, "service-worker.js").AbsoluteUri);
        Assert.Equal(200, worker.Status);
        var workerText = await worker.TextAsync();
        Assert.Contains("service-worker-assets.js", workerText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("notifications/open", workerText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("notificationId", workerText, StringComparison.OrdinalIgnoreCase);

        var assetManifest = await context.APIRequest.GetAsync(new Uri(baseUrl, "service-worker-assets.js").AbsoluteUri);
        Assert.Equal(200, assetManifest.Status);
        Assert.Contains("assets", await assetManifest.TextAsync(), StringComparison.OrdinalIgnoreCase);
    }

    private static string RequiredSetting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.False(string.IsNullOrWhiteSpace(value), $"The test runner must set {name}.");
        return value!;
    }
}
