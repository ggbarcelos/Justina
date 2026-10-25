using System.Net;
using System.Net.Http.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class NoClientAccessTests
{
    [Theory]
    [InlineData("POST", "/api/v1/clients")]
    [InlineData("POST", "/api/v1/clients/register")]
    [InlineData("POST", "/api/v1/client/register")]
    [InlineData("POST", "/api/v1/auth/client/register")]
    [InlineData("POST", "/api/v1/auth/client-access/request")]
    [InlineData("POST", "/api/v1/auth/client-access/verify")]
    [InlineData("POST", "/api/v1/client/access")]
    [InlineData("GET", "/api/v1/client/access")]
    [InlineData("POST", "/api/v1/client/rescue")]
    [InlineData("POST", "/api/v1/attendances/00000000-0000-0000-0000-000000000099/client-access")]
    [InlineData("POST", "/api/v1/client-access/rescue")]
    [InlineData("GET", "/api/v1/client/journey")]
    [InlineData("GET", "/api/v1/client-access/00000000000000000000000000000001")]
    public async Task No_client_registration_access_rescue_or_journey_route_is_mapped(
        string method,
        string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new JustinaWebApplicationFactory();
        using var client = factory.CreateInternalClient();
        string? csrf = null;

        if (method != "GET")
        {
            var tokenResponse = await client.GetFromJsonAsync<CsrfTokenResponse>(
                "/api/v1/auth/csrf",
                cancellationToken);
            Assert.False(string.IsNullOrWhiteSpace(tokenResponse?.Token),
                "The real HTTP test host must issue its normal anonymous CSRF token before route probing.");
            csrf = tokenResponse!.Token;
        }

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET")
        {
            request.Content = JsonContent.Create(new { name = "client final" });
            request.Headers.Add("X-CSRF-Token", csrf!);
        }

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.True(
            response.StatusCode == HttpStatusCode.NotFound,
            $"Client-final access is removed from the initial contract, so {method} {path} must remain unmapped (404); observed {(int)response.StatusCode}.");
    }

    [Fact]
    public void Persistence_model_contains_no_client_access_grant_or_client_session()
    {
        var apiAssembly = typeof(JustinaDbContext).Assembly;
        var prohibitedTypes = apiAssembly.GetTypes()
            .Where(type => type.Name.Contains("ClientAccessGrant", StringComparison.OrdinalIgnoreCase)
                || type.Name.Contains("ClientAccessSession", StringComparison.OrdinalIgnoreCase))
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(prohibitedTypes);

        var options = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql("Host=localhost;Database=justina_model_only;Username=justina;Password=unused")
            .Options;
        using var context = new JustinaDbContext(options);
        var mappedNames = context.Model.GetEntityTypes()
            .Select(entity => $"{entity.ClrType.Name} {entity.GetTableName()}")
            .Where(name => name.Contains("ClientAccessGrant", StringComparison.OrdinalIgnoreCase)
                || name.Contains("ClientAccessSession", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(mappedNames);
    }

    [Fact]
    public void AuthSession_rejects_a_client_audience_instead_of_issuing_a_client_session()
    {
        var createdAt = DateTimeOffset.UtcNow;

        var exception = Assert.Throws<ArgumentException>(() => new AuthSession(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "client",
            createdAt,
            createdAt.AddHours(1)));

        Assert.Equal("audience", exception.ParamName);
    }
}
