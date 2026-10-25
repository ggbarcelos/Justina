using System.Net;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.IntegrationTests.Infrastructure;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class TemplateEndpointsTests
{
    [Theory]
    [InlineData("GET", "/api/v1/contract-templates")]
    [InlineData("GET", "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001/versions")]
    [InlineData("GET", "/api/v1/opinion-templates")]
    [InlineData("GET", "/api/v1/opinion-templates/00000000-0000-0000-0000-000000000001/versions")]
    [InlineData("POST", "/api/v1/contract-templates")]
    [InlineData("POST", "/api/v1/opinion-templates")]
    [InlineData("POST", "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001/versions")]
    [InlineData("POST", "/api/v1/opinion-templates/00000000-0000-0000-0000-000000000001/versions")]
    [InlineData("POST", "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001/versions/1/approval")]
    [InlineData("POST", "/api/v1/opinion-templates/00000000-0000-0000-0000-000000000001/versions/1/approval")]
    [InlineData("PATCH", "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001")]
    [InlineData("PATCH", "/api/v1/opinion-templates/00000000-0000-0000-0000-000000000001")]
    public async Task Template_routes_require_an_internal_session(string method, string path)
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        if (method != "GET")
        {
            using var csrfResponse = await client.GetAsync("/api/v1/auth/csrf", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, csrfResponse.StatusCode);
            using var csrfDocument = JsonDocument.Parse(
                await csrfResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            var csrfToken = csrfDocument.RootElement.GetProperty("token").GetString();
            Assert.False(string.IsNullOrWhiteSpace(csrfToken));
            client.DefaultRequestHeaders.Add("X-CSRF-Token", csrfToken);
        }

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.True(
            response.StatusCode == HttpStatusCode.Unauthorized,
            $"T022 has not mapped {method} {path} yet; the current 404 is the deferred test-first result.");
    }

    [Fact]
    public async Task An_internal_session_without_the_administrator_role_cannot_read_template_history()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run template role authorization tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(
            emailConfirmed: true,
            cancellationToken: cancellationToken,
            administrator: false);

        try
        {
            using var client = factory.CreateInternalClient();
            _ = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            using var response = await client.GetAsync(
                "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001/versions",
                cancellationToken);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Template_mutation_checks_csrf_before_parsing_the_json_body()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/contract-templates")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A valid CSRF token is required.", await AccessEndpointTestSupport.ReadProblemTitleAsync(
            response, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("POST", "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001/versions")]
    [InlineData("POST", "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001/versions/1/approval")]
    [InlineData("PATCH", "/api/v1/contract-templates/00000000-0000-0000-0000-000000000001")]
    [InlineData("POST", "/api/v1/opinion-templates/00000000-0000-0000-0000-000000000001/versions")]
    [InlineData("POST", "/api/v1/opinion-templates/00000000-0000-0000-0000-000000000001/versions/1/approval")]
    [InlineData("PATCH", "/api/v1/opinion-templates/00000000-0000-0000-0000-000000000001")]
    public async Task Template_version_and_patch_commands_check_csrf_before_parsing_the_json_body(
        string method,
        string path)
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("A valid CSRF token is required.", await AccessEndpointTestSupport.ReadProblemTitleAsync(
            response, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("contract-templates", "Standard Contract", "contract")]
    [InlineData("opinion-templates", "Standard Opinion", "opinion")]
    public async Task Templates_append_approved_versions_and_protect_metadata_with_expected_revision(
        string collection,
        string name,
        string type)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run model template route tests.");
        await factory.MigrateAsync(cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? createdTemplateId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            var collectionPath = $"/api/v1/{collection}";

            using var listResponse = await client.GetAsync(collectionPath, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
            Assert.Equal("no-store", listResponse.Headers.CacheControl?.ToString());

            using var missingHistoryResponse = await client.GetAsync(
                $"{collectionPath}/00000000-0000-0000-0000-000000000001/versions",
                cancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, missingHistoryResponse.StatusCode);

            using var invalidVersion = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"{collectionPath}/00000000-0000-0000-0000-000000000001/versions",
                csrf,
                new { content = "", service = "general", type, expectedVersion = 1 },
                cancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, invalidVersion.StatusCode);

            using var createResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                collectionPath,
                csrf,
                new { name, description = $"{type} template metadata" },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var created = await ReadTemplateAsync(createResponse, cancellationToken);
            createdTemplateId = created.Id;

            using var emptyVersion = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"{collectionPath}/{created.Id:D}/versions",
                csrf,
                new { content = "", service = "general", type, expectedVersion = created.Revision },
                cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, emptyVersion.StatusCode);

            using var firstVersionResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"{collectionPath}/{created.Id:D}/versions",
                csrf,
                new
                {
                    content = $"{name} version one",
                    service = "general",
                    type,
                    expectedVersion = created.Revision
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Created, firstVersionResponse.StatusCode);
            using var firstVersionDocument = JsonDocument.Parse(
                await firstVersionResponse.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(1, firstVersionDocument.RootElement.GetProperty("version").GetInt32());

            using var staleVersionResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"{collectionPath}/{created.Id:D}/versions",
                csrf,
                new
                {
                    content = $"{name} stale version",
                    service = "general",
                    type,
                    expectedVersion = created.Revision
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, staleVersionResponse.StatusCode);

            using var approvalResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"{collectionPath}/{created.Id:D}/versions/1/approval",
                csrf,
                new { },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, approvalResponse.StatusCode);

            using var invalidApproval = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"{collectionPath}/{created.Id:D}/versions/999/approval",
                csrf,
                new { },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, invalidApproval.StatusCode);

            using var staleMetadataUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"{collectionPath}/{created.Id:D}",
                csrf,
                new { name = "Stale metadata", expectedVersion = created.Revision - 1 },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, staleMetadataUpdate.StatusCode);

            using var approvedContentUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"{collectionPath}/{created.Id:D}/versions/1",
                csrf,
                new { content = "tampered approved content", expectedVersion = created.Revision },
                cancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, approvedContentUpdate.StatusCode);

            var currentRevision = await ReadCurrentRevisionAsync(client, collectionPath, created.Id, cancellationToken);
            using var metadataUpdate = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"{collectionPath}/{created.Id:D}",
                csrf,
                new { name = $"{name} revised metadata", description = "Metadata may change after approval.", expectedVersion = currentRevision },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, metadataUpdate.StatusCode);

            var revisionAfterMetadataUpdate = await ReadCurrentRevisionAsync(
                client, collectionPath, created.Id, cancellationToken);

            using var secondVersionResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Post,
                $"{collectionPath}/{created.Id:D}/versions",
                csrf,
                new
                {
                    artifactReference = $"private/{type}/standard-v2",
                    service = "general",
                    type,
                    expectedVersion = revisionAfterMetadataUpdate
                },
                cancellationToken);
            Assert.Equal(HttpStatusCode.Created, secondVersionResponse.StatusCode);
            using var secondVersionDocument = JsonDocument.Parse(
                await secondVersionResponse.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(2, secondVersionDocument.RootElement.GetProperty("version").GetInt32());

            var revisionAfterSecondVersion = await ReadCurrentRevisionAsync(
                client, collectionPath, created.Id, cancellationToken);

            using var deactivateResponse = await AccessEndpointTestSupport.SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"{collectionPath}/{created.Id:D}",
                csrf,
                new { active = false, expectedVersion = revisionAfterSecondVersion },
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, deactivateResponse.StatusCode);

            using var historyResponse = await client.GetAsync(
                $"{collectionPath}/{created.Id:D}/versions",
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
            Assert.Equal("no-store", historyResponse.Headers.CacheControl?.ToString());
            using var historyDocument = JsonDocument.Parse(
                await historyResponse.Content.ReadAsStringAsync(cancellationToken));
            var history = historyDocument.RootElement.EnumerateArray().ToArray();
            Assert.Equal(2, history.Length);
            Assert.Equal(1, history[0].GetProperty("version").GetInt32());
            Assert.Equal("approved", history[0].GetProperty("state").GetString());
            Assert.Equal($"{name} version one", history[0].GetProperty("content").GetString());
            Assert.Equal(user.AdminUserId, history[0].GetProperty("createdByUserId").GetGuid());
            Assert.Equal(user.AdminUserId, history[0].GetProperty("approvedByUserId").GetGuid());
            Assert.Equal(2, history[1].GetProperty("version").GetInt32());
            Assert.Equal("draft", history[1].GetProperty("state").GetString());
            Assert.Equal($"private/{type}/standard-v2", history[1].GetProperty("artifactReference").GetString());

            var savedVersions = await ReadVersionsAsync(factory, created.Id, cancellationToken);
            Assert.Collection(
                savedVersions,
                first =>
                {
                    Assert.Equal(1, first.Version);
                    Assert.Equal("approved", first.State);
                    Assert.Equal($"{name} version one", first.Content);
                    Assert.Equal("general", first.Service);
                    Assert.Equal(type, first.Type);
                },
                second =>
                {
                    Assert.Equal(2, second.Version);
                    Assert.Equal("draft", second.State);
                    Assert.Null(second.Content);
                    Assert.Equal($"private/{type}/standard-v2", second.ArtifactReference);
                });

            var savedTemplate = await ReadTemplateStateAsync(client, collectionPath, created.Id, cancellationToken);
            Assert.False(savedTemplate.Active);
            Assert.Equal(revisionAfterSecondVersion + 1, savedTemplate.Revision);
        }
        finally
        {
            if (createdTemplateId is { } templateId)
            {
                await DeleteTemplateAsync(factory, templateId, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    private static async Task<(Guid Id, long Revision)> ReadTemplateAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return (
            document.RootElement.GetProperty("id").GetGuid(),
            document.RootElement.GetProperty("revision").GetInt64());
    }

    private static async Task<long> ReadCurrentRevisionAsync(
        HttpClient client,
        string collectionPath,
        Guid templateId,
        CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(collectionPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var templates = document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().ToArray()
            : document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        return templates.Single(template => template.GetProperty("id").GetGuid() == templateId)
            .GetProperty("revision")
            .GetInt64();
    }

    private static async Task<TemplateVersionSnapshot[]> ReadVersionsAsync(
        JustinaWebApplicationFactory factory,
        Guid templateId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.TemplateVersions.AsNoTracking()
            .Where(version => version.TemplateId == templateId)
            .OrderBy(version => version.Version)
            .Select(version => new TemplateVersionSnapshot(
                version.Version,
                version.Service,
                version.Type,
                version.Content,
                version.ArtifactReference,
                version.State))
            .ToArrayAsync(cancellationToken);
    }

    private static async Task<(bool Active, long Revision)> ReadTemplateStateAsync(
        HttpClient client,
        string collectionPath,
        Guid templateId,
        CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(collectionPath, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var templates = document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().ToArray()
            : document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        var template = templates.Single(item => item.GetProperty("id").GetGuid() == templateId);
        return (template.GetProperty("active").GetBoolean(), template.GetProperty("revision").GetInt64());
    }

    private static async Task DeleteTemplateAsync(
        JustinaWebApplicationFactory factory,
        Guid templateId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM justina.template_versions WHERE template_id = {templateId}",
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM justina.template_definitions WHERE id = {templateId}",
            cancellationToken);
    }

    private sealed record TemplateVersionSnapshot(
        int Version,
        string Service,
        string Type,
        string? Content,
        string? ArtifactReference,
        string State);
}
