using System.Net;
using System.Net.Http.Json;
using Justina.Dashboard.Client.Features.Administration;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Justina.AdminCore.ReferenceHostTests;

public sealed class InternalUsersRenderingTests
{
    [Fact]
    public async Task Reference_host_renders_internal_users_and_portuguese_states()
    {
        using var factory = new WebApplicationFactory<global::Program>().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddSingleton(new HttpClient(new StubHandler()) { BaseAddress = new Uri("https://reference.invalid/") });
            services.AddScoped<NavigationManager, TestNavigationManager>();
        }));
        using var scope = factory.Services.CreateScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => WebUtility.HtmlDecode(
            (await renderer.RenderComponentAsync<InternalUsersPage>(ParameterView.Empty)).ToHtmlString()));
        Assert.Contains("Equipe interna", html);
        Assert.Contains("Pessoa sintética", html);
        Assert.Contains("Convite pendente", html);
        Assert.Contains("Enviar convite", html);
        if (Environment.GetEnvironmentVariable("JUSTINA_REFERENCE_HTML_PATH") is { Length: > 0 } outputPath)
            await File.WriteAllTextAsync(outputPath, "<!doctype html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><link rel=\"stylesheet\" href=\"/css/reference-host.css\"><link rel=\"stylesheet\" href=\"/Justina.Dashboard.Client.styles.css\"></head><body><div class=\"site-shell\"><main>" + html + "</main></div></body></html>", TestContext.Current.CancellationToken);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { items = new[] { new { id = Guid.NewGuid(), name = "Pessoa sintética", email = "test@example.test", state = "invited", revision = 1, profiles = Array.Empty<string>(), isAdministrator = false } }, totalCount = 1, page = 1, pageSize = 50 })
            });
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://reference.invalid/", "https://reference.invalid/administration/users");
    }
}
