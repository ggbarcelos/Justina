using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.OfflineSummaries;

[Collection(AuthApiTestCollection.Name)]
public sealed class OfflineSummaryEndpointsTests
{
    private const string OfflineSummariesPath = "/api/v1/offline-summaries";
    private const string ClientPolicyPath = "/api/v1/client-policy";
    private const string MinimumClientVersion = "1.0.0";

    [Theory]
    [InlineData(PublicAudience.Internal)]
    [InlineData(PublicAudience.Partner)]
    public async Task Offline_summary_requires_online_session_and_is_never_cacheable(PublicAudience audience)
    {
        using var factory = new OfflineSummaryTestFactory();
        using var client = factory.CreateAudienceClient(audience);

        using var response = await client.GetAsync(OfflineSummariesPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Client_policy_is_anonymous_minimal_and_never_cacheable()
    {
        using var factory = new OfflineSummaryTestFactory();
        using var client = factory.CreateInternalClient();

        using var response = await client.GetAsync(ClientPolicyPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(
            ["minimumDashboardVersion", "minimumPartnerVersion"],
            document.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal(MinimumClientVersion, document.RootElement.GetProperty("minimumDashboardVersion").GetString());
        Assert.Equal(MinimumClientVersion, document.RootElement.GetProperty("minimumPartnerVersion").GetString());
    }

    [Theory]
    [InlineData(PublicAudience.Internal, "minimumDashboardVersion")]
    [InlineData(PublicAudience.Partner, "minimumPartnerVersion")]
    public async Task Command_from_client_below_its_audience_minimum_returns_426_problem_details(
        PublicAudience audience,
        string minimumVersionField)
    {
        using var factory = new OfflineSummaryTestFactory();
        using var client = factory.CreateAudienceClient(audience);
        await AddCsrfTokenAsync(client, TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Remove(ClientVersionFilter.HeaderName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/leads")
        {
            Content = JsonContent.Create(new { name = "must not be processed" })
        };
        request.Headers.Add(ClientVersionFilter.HeaderName, "0.9.9");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal((HttpStatusCode)426, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(426, document.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("client_version_too_old", document.RootElement.GetProperty("code").GetString());
        Assert.Equal(MinimumClientVersion, document.RootElement.GetProperty("minimumVersion").GetString());
        Assert.Equal(minimumVersionField, document.RootElement.GetProperty("audienceMinimumVersionField").GetString());
    }

    [Theory]
    [InlineData(PublicAudience.Internal, false)]
    [InlineData(PublicAudience.Internal, true)]
    [InlineData(PublicAudience.Partner, false)]
    [InlineData(PublicAudience.Partner, true)]
    public async Task Public_command_rejects_missing_or_duplicate_client_version_header(
        PublicAudience audience,
        bool duplicateHeader)
    {
        using var factory = new OfflineSummaryTestFactory();
        using var client = factory.CreateAudienceClient(audience);
        await AddCsrfTokenAsync(client, TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Remove(ClientVersionFilter.HeaderName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/leads")
        {
            Content = JsonContent.Create(new { name = "must not be processed" })
        };
        if (duplicateHeader)
        {
            request.Headers.TryAddWithoutValidation(
                ClientVersionFilter.HeaderName,
                ["1.0.0", "1.0.0"]);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(400, document.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("invalid_client_version", document.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Summary_contains_only_fr047_fields_stable_alias_and_exact_24_hour_expiry_then_revalidates_revocation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new OfflineSummaryTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await using var account = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, cancellationToken);
        var attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(
            account.Client,
            account.CsrfToken,
            account.PartnerId,
            cancellationToken);
        string initialPermissionsVersion;

        using var firstResponse = await account.Client.GetAsync(OfflineSummariesPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal("no-store", firstResponse.Headers.CacheControl?.ToString());
        var firstJson = await firstResponse.Content.ReadAsStringAsync(cancellationToken);
        using var firstDocument = JsonDocument.Parse(firstJson);
        var first = firstDocument.RootElement;
        Assert.Equal(
            ["expiresAt", "items", "permissionsVersion", "syncedAt"],
            first.EnumerateObject().Select(property => property.Name).Order().ToArray());
        initialPermissionsVersion = first.GetProperty("permissionsVersion").GetString()!;
        var syncedAt = first.GetProperty("syncedAt").GetDateTimeOffset();
        Assert.Equal(syncedAt.AddHours(24), first.GetProperty("expiresAt").GetDateTimeOffset());
        var item = Assert.Single(first.GetProperty("items").EnumerateArray());
        Assert.Equal(
            ["localAlias", "pendingCount", "stage", "status"],
            item.EnumerateObject().Select(property => property.Name).Order().ToArray());
        var alias = item.GetProperty("localAlias").GetString();
        Assert.False(string.IsNullOrWhiteSpace(alias));
        Assert.Equal(AttendanceStates.New, item.GetProperty("stage").GetString());
        Assert.Equal(AttendanceStates.AwaitingAssignment, item.GetProperty("status").GetString());
        Assert.Equal(0, item.GetProperty("pendingCount").GetInt32());
        Assert.DoesNotContain(attendanceId.ToString("D"), firstJson, StringComparison.OrdinalIgnoreCase);

        using var secondResponse = await account.Client.GetAsync(OfflineSummariesPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        using var secondDocument = JsonDocument.Parse(await secondResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(alias, Assert.Single(secondDocument.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("localAlias").GetString());

        var previousRevision = ParsePartnerRevision(initialPermissionsVersion, index: 3);
        await LeadFlowTestSupport.RemoveContactGrantAsync(
            factory,
            account,
            LeadFlowTestSupport.LeadReadGrant,
            cancellationToken);
        var currentPermissionsVersion = await ReadCurrentPartnerPermissionsVersionAsync(
            factory,
            account.IdentityUserId,
            account.PartnerId,
            cancellationToken);
        Assert.True(ParsePartnerRevision(currentPermissionsVersion, index: 3) > previousRevision);

        using var revokedResponse = await account.Client.GetAsync(OfflineSummariesPath, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, revokedResponse.StatusCode);
        var revokedBody = await revokedResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.DoesNotContain(alias!, revokedBody, StringComparison.Ordinal);
    }

    private static async Task<string> ReadCurrentPartnerPermissionsVersionAsync(
        JustinaWebApplicationFactory factory,
        Guid userId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var dbContext = services.GetRequiredService<JustinaDbContext>();
        var user = await dbContext.Users.SingleAsync(item => item.Id == userId, cancellationToken);
        var adapter = services.GetRequiredService<HostIdentityAdapter>();
        var identity = await adapter.ReadActivePartnerIdentityAsync(user, partnerId, cancellationToken);
        Assert.NotNull(identity);
        return identity.PermissionsVersion;
    }

    private static long ParsePartnerRevision(string version, int index)
    {
        var parts = version.Split(':');
        Assert.Equal(4, parts.Length);
        return long.Parse(parts[index], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task AddCsrfTokenAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.NotNull(csrf?.Token);
        client.DefaultRequestHeaders.Add("X-CSRF-Token", csrf.Token);
    }
}

internal sealed class OfflineSummaryTestFactory : JustinaWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OfflineSummaries:AliasKey"] = "test-only-offline-summary-alias-key-with-adequate-length",
                ["ClientPolicy:MinimumDashboardVersion"] = MinimumVersion,
                ["ClientPolicy:MinimumPartnerVersion"] = MinimumVersion
            }));
    }

    private const string MinimumVersion = "1.0.0";
}
