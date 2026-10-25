using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Documents;

/// <summary>
/// Test-first HTTP contract for checklist, classification and checklist-linked documents in T052/T054-T056.
/// Initial PDF upload is covered by T029; this suite adds linked-document metadata and content retrieval.
/// </summary>
[Collection(AuthApiTestCollection.Name)]
public sealed class DocumentsTests
{
    [Theory]
    [InlineData("GET", "/api/v1/checklist-templates")]
    [InlineData("POST", "/api/v1/checklist-templates")]
    [InlineData("POST", "/api/v1/checklist-templates/dd2a0e8b-523f-4c2d-9c19-311754a2d122/versions/1/approval")]
    [InlineData("POST", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/checklist")]
    [InlineData("PATCH", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/checklist/items/2ddde5f0-763f-4a11-b669-d47c445a5dd9")]
    [InlineData("POST", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/checklist/send")]
    [InlineData("POST", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/documents")]
    [InlineData("GET", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/documents")]
    [InlineData("PATCH", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/documents/8f379d31-f2aa-45cb-a805-ff71085f2c83")]
    [InlineData("GET", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/documents/8f379d31-f2aa-45cb-a805-ff71085f2c83/content")]
    public async Task Every_documents_contract_route_requires_a_valid_session(
        string method,
        string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        var csrf = await GetCsrfAsync(client, cancellationToken);

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PATCH")
        {
            request.Headers.Add("X-CSRF-Token", csrf);
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request, cancellationToken);

        AssertContractStatus(response, HttpStatusCode.Unauthorized, $"anonymous {method} {path}");
    }

    [Theory]
    [InlineData("POST", "/api/v1/checklist-templates")]
    [InlineData("POST", "/api/v1/checklist-templates/dd2a0e8b-523f-4c2d-9c19-311754a2d122/versions/1/approval")]
    [InlineData("POST", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/checklist")]
    [InlineData("PATCH", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/checklist/items/2ddde5f0-763f-4a11-b669-d47c445a5dd9")]
    [InlineData("POST", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/checklist/send")]
    [InlineData("POST", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/documents")]
    [InlineData("PATCH", "/api/v1/attendances/6bc4a3a2-2e2d-4c11-81cc-e6e362e21711/documents/8f379d31-f2aa-45cb-a805-ff71085f2c83")]
    public async Task Document_mutations_reject_missing_csrf_before_body_parsing(
        string method,
        string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        using var client = factory.CreateInternalClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request, cancellationToken);

        AssertContractStatus(response, HttpStatusCode.BadRequest, $"missing CSRF for {method} {path}");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("A valid CSRF token is required.", body.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Checklist_template_routes_require_the_persisted_administrator_role()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(
            emailConfirmed: true,
            cancellationToken,
            administrator: false);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);

            using var list = await client.GetAsync("/api/v1/checklist-templates", cancellationToken);
            AssertContractStatus(list, HttpStatusCode.Forbidden, "list checklist templates without administrator role");

            using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/checklist-templates")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { })
            };
            createRequest.Headers.Add("X-CSRF-Token", csrf);
            using var create = await client.SendAsync(createRequest, cancellationToken);
            AssertContractStatus(create, HttpStatusCode.Forbidden, "create checklist template without administrator role");

            using var approvalRequest = new HttpRequestMessage(
                HttpMethod.Post,
                "/api/v1/checklist-templates/dd2a0e8b-523f-4c2d-9c19-311754a2d122/versions/1/approval")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { })
            };
            approvalRequest.Headers.Add("X-CSRF-Token", csrf);
            using var approval = await client.SendAsync(approvalRequest, cancellationToken);
            AssertContractStatus(approval, HttpStatusCode.Forbidden, "approve checklist template without administrator role");
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Draft_can_be_adjusted_and_sent_once_with_one_durable_notice_intent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;
        var serviceCode = $"test-service-{Guid.NewGuid():N}";

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);

            var draft = await CreateApprovedChecklistDraftAsync(
                client,
                attendanceId.Value,
                serviceCode,
                csrf,
                cancellationToken);
            var draftVersion = draft.Version;
            var itemId = draft.ItemId;

            using var adjustmentRequest = new HttpRequestMessage(
                HttpMethod.Patch,
                $"/api/v1/attendances/{attendanceId.Value:D}/checklist/items/{itemId:D}")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    adjustment = "Bank statement for the last three months",
                    reason = "Clarify the requested period",
                    expectedVersion = draftVersion
                })
            };
            adjustmentRequest.Headers.Add("X-CSRF-Token", csrf);
            using var adjusted = await client.SendAsync(adjustmentRequest, cancellationToken);
            AssertContractStatus(adjusted, HttpStatusCode.OK, "adjust authorized checklist draft item");
            using var adjustedBody = JsonDocument.Parse(await adjusted.Content.ReadAsStringAsync(cancellationToken));
            var adjustedVersion = adjustedBody.RootElement.GetProperty("version").GetInt64();
            Assert.True(adjustedVersion > draftVersion);

            using var staleAdjustmentRequest = new HttpRequestMessage(
                HttpMethod.Patch,
                $"/api/v1/attendances/{attendanceId.Value:D}/checklist/items/{itemId:D}")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    adjustment = "Stale edit",
                    reason = "Must not overwrite a newer draft revision",
                    expectedVersion = draftVersion
                })
            };
            staleAdjustmentRequest.Headers.Add("X-CSRF-Token", csrf);
            using var staleAdjustment = await client.SendAsync(staleAdjustmentRequest, cancellationToken);
            AssertContractStatus(staleAdjustment, HttpStatusCode.Conflict, "reject a stale checklist edit");

            var intentsBeforeSend = await GetExternalIntentsForAttendanceAsync(
                factory,
                attendanceId.Value,
                cancellationToken);
            using var staleSend = await SendChecklistAsync(
                client,
                attendanceId.Value,
                draftVersion,
                Guid.NewGuid().ToString("N"),
                csrf,
                cancellationToken);
            AssertContractStatus(staleSend, HttpStatusCode.Conflict, "reject sending a stale checklist revision");
            Assert.Equal(intentsBeforeSend, await GetExternalIntentsForAttendanceAsync(
                factory,
                attendanceId.Value,
                cancellationToken));

            var idempotencyKey = Guid.NewGuid().ToString("N");
            using var firstSend = await SendChecklistAsync(
                client,
                attendanceId.Value,
                adjustedVersion,
                idempotencyKey,
                csrf,
                cancellationToken);
            AssertContractStatus(firstSend, HttpStatusCode.OK, "publish the current checklist revision");
            using var firstBody = JsonDocument.Parse(await firstSend.Content.ReadAsStringAsync(cancellationToken));
            var firstRoot = firstBody.RootElement;
            Assert.Equal("sent", firstRoot.GetProperty("publicationState").GetString());
            var sentVersion = firstRoot.GetProperty("version").GetInt64();
            var sentAt = firstRoot.GetProperty("sentAt").GetString();
            Assert.False(string.IsNullOrWhiteSpace(sentAt));
            Assert.False(string.IsNullOrWhiteSpace(firstRoot.GetProperty("notificationStatus").GetString()));
            Assert.Equal(adjustedVersion, sentVersion);
            var intentsAfterSend = await GetExternalIntentsForAttendanceAsync(
                factory,
                attendanceId.Value,
                cancellationToken);
            Assert.Equal(intentsBeforeSend.Count + 1, intentsAfterSend.Count);
            var createdIntent = Assert.Single(intentsAfterSend.Except(intentsBeforeSend));
            Assert.Equal(sentVersion, createdIntent.ResourceVersion);
            var expectedIdempotencyKeyHash = Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)));
            Assert.Equal(expectedIdempotencyKeyHash, createdIntent.IdempotencyKeyHash);

            using var replay = await SendChecklistAsync(
                client,
                attendanceId.Value,
                adjustedVersion,
                idempotencyKey,
                csrf,
                cancellationToken);
            AssertContractStatus(replay, HttpStatusCode.OK, "replay the same checklist send request");
            using var replayBody = JsonDocument.Parse(await replay.Content.ReadAsStringAsync(cancellationToken));
            var replayRoot = replayBody.RootElement;
            Assert.Equal(sentVersion, replayRoot.GetProperty("version").GetInt64());
            Assert.Equal("sent", replayRoot.GetProperty("publicationState").GetString());
            Assert.Equal(sentAt, replayRoot.GetProperty("sentAt").GetString());
            Assert.Equal(
                firstRoot.GetProperty("notificationStatus").GetString(),
                replayRoot.GetProperty("notificationStatus").GetString());
            Assert.Equal(intentsAfterSend, await GetExternalIntentsForAttendanceAsync(
                factory,
                attendanceId.Value,
                cancellationToken));
        }
        finally
        {
            if (attendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Uploaded_checklist_document_is_linked_received_listed_and_streamed_from_private_storage()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;
        Guid? documentId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);
            var draft = await CreateApprovedChecklistDraftAsync(
                client,
                attendanceId.Value,
                $"test-service-{Guid.NewGuid():N}",
                csrf,
                cancellationToken);
            var itemId = draft.ItemId;
            var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            using (var multipart = new MultipartFormDataContent())
            {
                var file = new ByteArrayContent(pdf);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                multipart.Add(file, "file", "checklist.pdf");
                multipart.Add(new StringContent(itemId.ToString("D")), "itemId");
                using var upload = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"/api/v1/attendances/{attendanceId.Value:D}/documents")
                {
                    Content = multipart
                };
                upload.Headers.Add("X-CSRF-Token", csrf);
                upload.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
                using var uploaded = await client.SendAsync(upload, cancellationToken);
                AssertContractStatus(uploaded, HttpStatusCode.Created, "upload PDF for checklist item");
                using var uploadBody = JsonDocument.Parse(await uploaded.Content.ReadAsStringAsync(cancellationToken));
                var uploadRoot = uploadBody.RootElement;
                documentId = uploadRoot.TryGetProperty("documentId", out var id)
                    ? id.GetGuid()
                    : uploadRoot.GetProperty("id").GetGuid();
                Assert.Equal(itemId, uploadRoot.GetProperty("itemId").GetGuid());
                Assert.Equal("received", uploadRoot.GetProperty("state").GetString());
                Assert.False(uploadRoot.TryGetProperty("publicUrl", out _));
                Assert.False(uploadRoot.TryGetProperty("signedUrl", out _));
            }

            using var listing = await client.GetAsync(
                $"/api/v1/attendances/{attendanceId.Value:D}/documents",
                cancellationToken);
            AssertContractStatus(listing, HttpStatusCode.OK, "list checklist-linked document");
            using (var body = JsonDocument.Parse(await listing.Content.ReadAsStringAsync(cancellationToken)))
            {
                var entry = Assert.Single(body.RootElement.EnumerateArray());
                Assert.Equal(documentId, entry.GetProperty("documentId").GetGuid());
                Assert.Equal(itemId, entry.GetProperty("itemId").GetGuid());
                Assert.Equal("received", entry.GetProperty("state").GetString());
                Assert.DoesNotContain("sufficient", body.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
            }

            var storageResponse = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pdf)
            };
            storageResponse.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            factory.ExternalTransport.EnqueueResponse(storageResponse);
            using var download = await client.GetAsync(
                $"/api/v1/attendances/{attendanceId.Value:D}/documents/{documentId.Value:D}/content",
                cancellationToken);

            AssertContractStatus(download, HttpStatusCode.OK, "download checklist-linked private PDF");
            Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
            Assert.Equal(pdf, await download.Content.ReadAsByteArrayAsync(cancellationToken));
            var storageRequests = factory.ExternalTransport.Requests.ToArray();
            Assert.Equal(2, storageRequests.Length);
            Assert.Equal(HttpMethod.Post, storageRequests[0].Method);
            Assert.Equal(HttpMethod.Get, storageRequests[1].Method);
            Assert.Contains("/object/private-documents/", storageRequests[1].Uri!.AbsolutePath, StringComparison.Ordinal);
        }
        finally
        {
            if (attendanceId is not null)
            {
                if (documentId is not null)
                {
                    await using var scope = factory.Services.CreateAsyncScope();
                    var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                    await dbContext.Documents.Where(document => document.Id == documentId.Value)
                        .ExecuteDeleteAsync(cancellationToken);
                }

                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Initial_document_can_be_classified_to_a_checklist_item_without_claiming_sufficiency()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;
        Guid? documentId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);
            var draft = await CreateApprovedChecklistDraftAsync(
                client,
                attendanceId.Value,
                $"test-service-{Guid.NewGuid():N}",
                csrf,
                cancellationToken);
            var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));

            using (var multipart = new MultipartFormDataContent())
            {
                var file = new ByteArrayContent(pdf);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                multipart.Add(file, "file", "initial.pdf");
                using var upload = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"/api/v1/attendances/{attendanceId.Value:D}/documents")
                {
                    Content = multipart
                };
                upload.Headers.Add("X-CSRF-Token", csrf);
                upload.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
                using var uploaded = await client.SendAsync(upload, cancellationToken);
                AssertContractStatus(uploaded, HttpStatusCode.Created, "upload an initial unclassified PDF");
                using var uploadBody = JsonDocument.Parse(await uploaded.Content.ReadAsStringAsync(cancellationToken));
                var uploadRoot = uploadBody.RootElement;
                documentId = uploadRoot.TryGetProperty("documentId", out var id)
                    ? id.GetGuid()
                    : uploadRoot.GetProperty("id").GetGuid();
                Assert.True(
                    !uploadRoot.TryGetProperty("itemId", out var itemId) || itemId.ValueKind == JsonValueKind.Null,
                    "An initial PDF remains unclassified until an internal user links it to a checklist item.");
                Assert.Equal("received", uploadRoot.GetProperty("state").GetString());
            }

            using var classifyRequest = new HttpRequestMessage(
                HttpMethod.Patch,
                $"/api/v1/attendances/{attendanceId.Value:D}/documents/{documentId.Value:D}")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    itemId = draft.ItemId,
                    reason = "Match the initial upload to the approved checklist",
                    expectedVersion = 1
                })
            };
            classifyRequest.Headers.Add("X-CSRF-Token", csrf);
            using var classified = await client.SendAsync(classifyRequest, cancellationToken);
            AssertContractStatus(classified, HttpStatusCode.OK, "classify an initial document");
            using var classifiedBody = JsonDocument.Parse(await classified.Content.ReadAsStringAsync(cancellationToken));
            var classifiedRoot = classifiedBody.RootElement;
            Assert.Equal(draft.ItemId, classifiedRoot.GetProperty("itemId").GetGuid());
            Assert.Equal("classified", classifiedRoot.GetProperty("state").GetString());
            Assert.DoesNotContain("sufficient", classifiedRoot.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (attendanceId is not null)
            {
                if (documentId is not null)
                {
                    await using var scope = factory.Services.CreateAsyncScope();
                    var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                    await dbContext.Documents.Where(document => document.Id == documentId.Value)
                        .ExecuteDeleteAsync(cancellationToken);
                }

                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Sending_without_a_generated_draft_conflicts_without_persisting_a_notification_intent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);
            var intentsBefore = await GetExternalIntentsForAttendanceAsync(
                factory,
                attendanceId.Value,
                cancellationToken);

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/v1/attendances/{attendanceId.Value:D}/checklist/send")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { expectedVersion = 1 })
            };
            request.Headers.Add("X-CSRF-Token", csrf);
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var response = await client.SendAsync(request, cancellationToken);

            AssertContractStatus(response, HttpStatusCode.Conflict, "send without an approved checklist draft");
            Assert.Equal(intentsBefore, await GetExternalIntentsForAttendanceAsync(
                factory,
                attendanceId.Value,
                cancellationToken));
        }
        finally
        {
            if (attendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, attendanceId.Value, cancellationToken);
            }

            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var response = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(response?.Token));
        return response!.Token;
    }

    private static async Task<ChecklistDraftInfo> CreateApprovedChecklistDraftAsync(
        HttpClient client,
        Guid attendanceId,
        string serviceCode,
        string csrf,
        CancellationToken cancellationToken)
    {
        // Proposed test-first shape from the T052 checklist API contract.
        using var createTemplateRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/checklist-templates")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                service = serviceCode,
                items = new[] { new { name = "Bank statement" } }
            })
        };
        createTemplateRequest.Headers.Add("X-CSRF-Token", csrf);
        using var createdTemplate = await client.SendAsync(createTemplateRequest, cancellationToken);
        AssertContractStatus(createdTemplate, HttpStatusCode.Created, "create service checklist template");
        using var templateBody = JsonDocument.Parse(await createdTemplate.Content.ReadAsStringAsync(cancellationToken));
        var templateRoot = templateBody.RootElement;
        var templateId = templateRoot.TryGetProperty("templateId", out var templateIdElement)
            ? templateIdElement.GetGuid()
            : templateRoot.GetProperty("id").GetGuid();
        var approvedVersion = templateRoot.TryGetProperty("version", out var versionElement)
            ? versionElement.GetInt64()
            : 1L;

        using var approveRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/checklist-templates/{templateId:D}/versions/{approvedVersion}/approval")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { })
        };
        approveRequest.Headers.Add("X-CSRF-Token", csrf);
        using var approval = await client.SendAsync(approveRequest, cancellationToken);
        AssertContractStatus(approval, HttpStatusCode.OK, "approve checklist template version");

        using var createDraftRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/attendances/{attendanceId:D}/checklist")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                service = serviceCode,
                version = approvedVersion
            })
        };
        createDraftRequest.Headers.Add("X-CSRF-Token", csrf);
        using var draft = await client.SendAsync(createDraftRequest, cancellationToken);
        AssertContractStatus(draft, HttpStatusCode.Created, "create internal checklist draft");
        using var draftBody = JsonDocument.Parse(await draft.Content.ReadAsStringAsync(cancellationToken));
        var draftRoot = draftBody.RootElement;
        Assert.Equal("draft", draftRoot.GetProperty("publicationState").GetString());
        var itemId = Assert.Single(draftRoot.GetProperty("items").EnumerateArray())
            .GetProperty("itemId").GetGuid();

        return new ChecklistDraftInfo(draftRoot.GetProperty("version").GetInt64(), itemId);
    }

    private static async Task<HttpResponseMessage> SendChecklistAsync(
        HttpClient client,
        Guid attendanceId,
        long expectedVersion,
        string idempotencyKey,
        string csrf,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/attendances/{attendanceId:D}/checklist/send")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { expectedVersion })
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey);

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<IReadOnlyList<ExternalIntentSnapshot>> GetExternalIntentsForAttendanceAsync(
        JustinaWebApplicationFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations
            .Where(operation => operation.AttendanceId == attendanceId)
            .OrderBy(operation => operation.Id)
            .Select(operation => new ExternalIntentSnapshot(
                operation.Id,
                operation.ResourceVersion,
                operation.ResourceType,
                operation.Action,
                operation.OperationType,
                operation.IdempotencyKeyHash))
            .ToListAsync(cancellationToken);
    }

    private static void AssertContractStatus(HttpResponseMessage response, HttpStatusCode expected, string operation)
    {
        Assert.True(
            response.StatusCode == expected,
            $"T052 contract: {operation} expected {(int)expected}, observed {(int)response.StatusCode}. A 404 indicates a missing checklist/classification route; a 5xx indicates a handler or fixture failure.");
    }

    private sealed record ChecklistDraftInfo(long Version, Guid ItemId);

    private sealed record ExternalIntentSnapshot(
        Guid Id,
        long ResourceVersion,
        string ResourceType,
        string Action,
        string OperationType,
        string IdempotencyKeyHash);
}
