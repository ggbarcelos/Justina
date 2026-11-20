using System.Net;
using System.Net.Http.Json;
using Justina.Dashboard.Client.Features.Administration;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Justina.AdminCore.ReferenceHostTests;

public sealed class TemplatePageLocalizationTests
{
    [Fact]
    public async Task Reference_host_renders_template_versions_with_portuguese_states()
    {
        var templateId = Guid.NewGuid();
        using var factory = CreateHost(new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/versions", StringComparison.Ordinal))
                return Json(new[]
                {
                    new { templateId, version = 1, service = "Consulta", type = "Contrato", state = "approved", createdAt = DateTimeOffset.UtcNow, approvedAt = (DateTimeOffset?)DateTimeOffset.UtcNow, templateRevision = 2, content = "Conteúdo", artifactReference = (string?)null, createdByUserId = Guid.NewGuid(), approvedByUserId = (Guid?)Guid.NewGuid() },
                    new { templateId, version = 2, service = "Consulta", type = "Contrato", state = "draft", createdAt = DateTimeOffset.UtcNow, approvedAt = (DateTimeOffset?)null, templateRevision = 2, content = "Rascunho", artifactReference = (string?)null, createdByUserId = Guid.NewGuid(), approvedByUserId = (Guid?)null }
                });
            if (path.EndsWith("/contract-templates", StringComparison.Ordinal))
                return Json(new[] { new { id = templateId, name = "Modelo de teste", description = "Descrição", active = true, revision = 2, createdAt = DateTimeOffset.UtcNow, updatedAt = DateTimeOffset.UtcNow } });
            return Json(Array.Empty<object>());
        }));

        var html = await RenderAsync(factory);

        Assert.Contains("Biblioteca de modelos", html);
        Assert.Contains("Modelo de teste", html);
        Assert.Contains("Aprovada", html);
        Assert.Contains("Rascunho", html);
        Assert.Contains("Aprovar versão", html);
        Assert.DoesNotContain(">approved<", html);
        Assert.DoesNotContain(">draft<", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Sua sessão terminou")]
    [InlineData(HttpStatusCode.Forbidden, "Esta conta não tem permissão")]
    [InlineData(HttpStatusCode.InternalServerError, "Não foi possível concluir a solicitação")]
    public async Task Reference_host_renders_safe_portuguese_errors(HttpStatusCode status, string expected)
    {
        using var factory = CreateHost(new StubHandler(_ => new HttpResponseMessage(status)
        {
            Content = JsonContent.Create(new { title = "Internal technical message" })
        }));

        var html = await RenderAsync(factory);

        Assert.Contains("Não foi possível carregar os modelos", html);
        Assert.Contains(expected, html);
        Assert.DoesNotContain("Internal technical message", html);
    }

    private static WebApplicationFactory<global::Program> CreateHost(HttpMessageHandler handler) =>
        new WebApplicationFactory<global::Program>().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://reference.invalid/") });
            services.AddScoped<NavigationManager, TestNavigationManager>();
        }));

    private static async Task<string> RenderAsync(WebApplicationFactory<global::Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var result = await renderer.RenderComponentAsync<TemplatePage>(ParameterView.Empty);
            return WebUtility.HtmlDecode(result.ToHtmlString());
        });
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://reference.invalid/", "https://reference.invalid/administration/templates");
    }
}
