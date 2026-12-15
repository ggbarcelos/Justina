using System.Collections;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Features.Documents;
using Justina.Api.Features.OpenRouter;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.IntegrationTests.Features.Documents;

[Collection(AuthApiTestCollection.Name)]
public sealed class InitialDocumentTests
{
    private static readonly byte[] ValidPdf = System.Text.Encoding.ASCII.GetBytes(
        "%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");

    [Fact]
    public async Task Ai_result_and_usage_are_published_together_and_stale_attempts_cannot_publish()
    {
        var token = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, token);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, token);
        var admin = await factory.CreateUserAsync(emailConfirmed: true, token, administrator: true);
        Guid? attendanceId = null;
        Guid documentId = Guid.Empty;
        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, admin, token);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partner.PartnerId, token);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            using var upload = await UploadAsync(partner.Client, partner.CsrfToken, attendanceId.Value,
                "contract.pdf", "application/pdf", ValidPdf, token, kind: "bank_contract");
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
            using var body = JsonDocument.Parse(await upload.Content.ReadAsStringAsync(token));
            documentId = ReadDocumentId(body.RootElement);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var now = DateTimeOffset.UtcNow;
            await db.ContractExtractions.Where(row => row.DocumentId == documentId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ContractExtractionEntity.Processing)
                    .SetProperty(row => row.Attempt, 1).SetProperty(row => row.LeaseUntil, now.AddMinutes(2)), token);
            const string result = "{\"Extracted\":[],\"Pending\":[\"borrower\"]}";
            const string bacen = "{\"status\":\"sem_dado\"}";

            // Missing usage must roll back publication, even after the result update.
            await Assert.ThrowsAsync<InvalidOperationException>(() => ContractExtractionPublication.PublishAiAsync(
                db, documentId, 1, now, result, bacen, 0.01m, token));
            Assert.Equal(ContractExtractionEntity.Processing,
                (await db.ContractExtractions.AsNoTracking().SingleAsync(row => row.DocumentId == documentId, token)).Status);
            db.Add(new AiUsage(documentId, "extracao-dados-bancarios", "test/model", now, null, "pending"));
            await db.SaveChangesAsync(token);
            Assert.False(await ContractExtractionPublication.PublishAiAsync(db, documentId, 2, now, result, bacen, 0.01m, token));
            Assert.Equal("pending", (await db.Set<AiUsage>().AsNoTracking().SingleAsync(row => row.Id == documentId, token)).Status);
            Assert.True(await ContractExtractionPublication.PublishAiAsync(db, documentId, 1, now, result, bacen, 0.01m, token));
            var extraction = await db.ContractExtractions.AsNoTracking().SingleAsync(row => row.DocumentId == documentId, token);
            var usage = await db.Set<AiUsage>().AsNoTracking().SingleAsync(row => row.Id == documentId, token);
            Assert.Equal(ContractExtractionEntity.Ready, extraction.Status);
            Assert.NotNull(extraction.ResultJson);
            Assert.Equal("completed", usage.Status);
            Assert.Equal(0.01m, usage.CostUsd);
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            if (documentId != Guid.Empty)
            {
                await db.Set<AiUsage>().Where(row => row.Id == documentId).ExecuteDeleteAsync(token);
                await db.ContractExtractions.Where(row => row.DocumentId == documentId).ExecuteDeleteAsync(token);
            }
            if (attendanceId is Guid id) await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, token);
            await factory.DeleteUserAsync(admin.Id, token);
        }
    }

    [Fact]
    public async Task Bank_contract_upload_enqueues_one_extraction_and_scopes_the_result_to_internal_access()
    {
        var token = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, token);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, token);
        var admin = await factory.CreateUserAsync(emailConfirmed: true, token, administrator: true);
        Guid? attendanceId = null;
        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, admin, token);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partner.PartnerId, token);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            var key = Guid.NewGuid().ToString("N");
            using var upload = await UploadAsync(partner.Client, partner.CsrfToken, attendanceId.Value,
                "contract.pdf", "application/pdf", ValidPdf, token, key, "bank_contract");
            AssertDocumentStatus(upload, HttpStatusCode.Created, "bank contract upload");
            using var uploadBody = JsonDocument.Parse(await upload.Content.ReadAsStringAsync(token));
            var documentId = ReadDocumentId(uploadBody.RootElement);
            Assert.True(uploadBody.RootElement.GetProperty("isBankContract").GetBoolean());

            using var replay = await UploadAsync(partner.Client, partner.CsrfToken, attendanceId.Value,
                "contract.pdf", "application/pdf", ValidPdf, token, key, "bank_contract");
            AssertDocumentStatus(replay, HttpStatusCode.Created, "bank contract replay");
            using var changedKind = await UploadAsync(partner.Client, partner.CsrfToken, attendanceId.Value,
                "contract.pdf", "application/pdf", ValidPdf, token, key);
            AssertDocumentStatus(changedKind, HttpStatusCode.Conflict, "reusing the upload key for another category");
            Assert.Single(factory.ExternalTransport.Requests);

            var path = $"/api/v1/attendances/{attendanceId:D}/documents/{documentId:D}/contract-extraction";
            using var partnerRead = await partner.Client.GetAsync(path, token);
            AssertDocumentStatus(partnerRead, HttpStatusCode.Forbidden, "partner accessing internal extraction");
            using var otherAttendance = await client.GetAsync(
                $"/api/v1/attendances/{Guid.NewGuid():D}/documents/{documentId:D}/contract-extraction", token);
            AssertDocumentStatus(otherAttendance, HttpStatusCode.NotFound, "document outside the given attendance");
            using var internalRead = await client.GetAsync(path, token);
            AssertDocumentStatus(internalRead, HttpStatusCode.OK, "internal extraction lookup");
            Assert.True(internalRead.Headers.CacheControl?.NoStore);
            using var status = JsonDocument.Parse(await internalRead.Content.ReadAsStringAsync(token));
            Assert.Equal(ContractExtractionEntity.Pending, status.RootElement.GetProperty("status").GetString());

            var retryPath = $"{path}/retry";
            using var partnerRetry = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Post,
                retryPath, partner.CsrfToken, new { }, token);
            Assert.Equal(HttpStatusCode.Forbidden, partnerRetry.StatusCode);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var bacen = JsonSerializer.Serialize(new BacenRateResult("ok", 20769, "2026-12-01", "2026-10", 12.9m, BacenRateClient.Source, null));
                await db.ContractExtractions.Where(row => row.DocumentId == documentId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(row => row.Status, ContractExtractionEntity.Failed)
                        .SetProperty(row => row.BacenReferenceJson, bacen)
                        .SetProperty(row => row.FailureCode, "ai_not_authorized"), token);
            }
            using (var failedRead = await client.GetAsync(path, token))
            {
                Assert.Equal(HttpStatusCode.OK, failedRead.StatusCode);
                using var failedBody = JsonDocument.Parse(await failedRead.Content.ReadAsStringAsync(token));
                Assert.Equal(12.9m, failedBody.RootElement.GetProperty("bacenReference").GetProperty("taxa_percentual_aa").GetDecimal());
                Assert.Equal(JsonValueKind.Null, failedBody.RootElement.GetProperty("fields").ValueKind);
            }
            using var retry = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                retryPath, csrf, new { }, token);
            Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
            using (var queuedRead = await client.GetAsync(path, token))
            {
                using var queuedBody = JsonDocument.Parse(await queuedRead.Content.ReadAsStringAsync(token));
                Assert.Equal(JsonValueKind.Null, queuedBody.RootElement.GetProperty("bacenReference").ValueKind);
            }
            using var repeatRetry = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                retryPath, csrf, new { }, token);
            Assert.Equal(HttpStatusCode.Conflict, repeatRetry.StatusCode);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                await db.ContractExtractions.Where(row => row.DocumentId == documentId)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ContractExtractionEntity.Failed)
                        .SetProperty(row => row.FailureCode, "ai_not_authorized"), token);
                db.Add(new AiUsage(documentId, "extracao-dados-bancarios", "test/model", DateTimeOffset.UtcNow, null, "pending"));
                await db.SaveChangesAsync(token);
            }
            using var chargedRetry = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                retryPath, csrf, new { }, token);
            Assert.Equal(HttpStatusCode.Conflict, chargedRetry.StatusCode);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                await db.Set<AiUsage>().Where(item => item.Id == documentId).ExecuteDeleteAsync(token);
            }

            var fields = JsonSerializer.Serialize(new ContractFields(
                [new("contract_number", "00042-A", 2, "Número do contrato: 00042-A"), new("security_value", "privado", 1, "privado")],
                ["current_balance", "contract_amount"],
                new Dictionary<string, string> { ["contract_amount"] = "ambiguous" },
                Candidates: [new("contract_amount", "R$ 100.000,00", 2, "Valor contratado: R$ 100.000,00")]));
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var updated = await db.ContractExtractions.Where(row => row.DocumentId == documentId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(row => row.Status, ContractExtractionEntity.Ready)
                        .SetProperty(row => row.Attempt, 1)
                        .SetProperty(row => row.FailureCode, (string?)null)
                        .SetProperty(row => row.ResultJson, fields), token);
                Assert.Equal(1, updated);
            }
            using var ready = await client.GetAsync(path, token);
            AssertDocumentStatus(ready, HttpStatusCode.OK, "persisted extraction lookup");
            using var readyBody = JsonDocument.Parse(await ready.Content.ReadAsStringAsync(token));
            var extracted = readyBody.RootElement.GetProperty("fields").GetProperty("extracted")[0];
            Assert.Equal("00042-A", extracted.GetProperty("value").GetString());
            Assert.Equal(2, extracted.GetProperty("page").GetInt32());
            var candidate = readyBody.RootElement.GetProperty("fields").GetProperty("candidates")[0];
            Assert.Equal("R$ 100.000,00", candidate.GetProperty("value").GetString());
            Assert.Equal(2, candidate.GetProperty("page").GetInt32());
            var analysis = readyBody.RootElement.GetProperty("review").GetProperty("analysis");
            Assert.False(analysis.GetProperty("complete").GetBoolean());
            Assert.Contains(analysis.GetProperty("missingFields").EnumerateArray(), field => field.GetString() == "borrower");

            var reviewPath = $"{path}/review";
            using var missingSource = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, reviewPath, csrf,
                new { expectedRevision = 0, key = "borrower", value = "Tomador de teste" }, token);
            Assert.Equal(HttpStatusCode.BadRequest, missingSource.StatusCode);
            using var denied = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Put,
                reviewPath, partner.CsrfToken, new { expectedRevision = 0, key = "contract_number", value = "00043-A" }, token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

            using var corrected = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, reviewPath, csrf,
                new { expectedRevision = 0, key = "contract_number", value = "00043-A", source = "Conferência do PDF, página 2" }, token);
            Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
            using var correctedBody = JsonDocument.Parse(await corrected.Content.ReadAsStringAsync(token));
            Assert.Equal(1, correctedBody.RootElement.GetProperty("revision").GetInt32());

            using var stale = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, reviewPath, csrf,
                new { expectedRevision = 0, key = "contract_number", value = "00044-A", source = "Página 2" }, token);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var invalid = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, reviewPath, csrf,
                new { expectedRevision = 1, key = "unknown_field", value = "Teste" }, token);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var complement = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, reviewPath, csrf,
                new { expectedRevision = 1, key = "bacen_interest", value = "15,30%", source = "Série de referência de teste" }, token);
            Assert.Equal(HttpStatusCode.OK, complement.StatusCode);

            using var reopened = await client.GetAsync(path, token);
            using var reopenedBody = JsonDocument.Parse(await reopened.Content.ReadAsStringAsync(token));
            Assert.Equal("00042-A", reopenedBody.RootElement.GetProperty("fields").GetProperty("extracted")[0].GetProperty("value").GetString());
            Assert.Equal(2, reopenedBody.RootElement.GetProperty("review").GetProperty("revision").GetInt32());
            var reviewedFields = reopenedBody.RootElement.GetProperty("review").GetProperty("fields").EnumerateArray().ToArray();
            Assert.Equal(new[] { "00043-A", "15,30%" },
                reviewedFields.Select(field => field.GetProperty("value").GetString()).ToArray());

            var completePath = $"{reviewPath}/complete";
            var publishedPath = $"/api/v1/attendances/{attendanceId:D}/published-contract-review";
            using var hiddenReview = await partner.Client.GetAsync(publishedPath, token);
            Assert.Equal(HttpStatusCode.NotFound, hiddenReview.StatusCode);
            using var incomplete = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, completePath, csrf,
                new { expectedRevision = 2 }, token);
            Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
            using var staleConfirmed = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, completePath, csrf,
                new { expectedRevision = 1, confirmPending = true }, token);
            Assert.Equal(HttpStatusCode.Conflict, staleConfirmed.StatusCode);
            using var partnerComplete = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Post,
                completePath, partner.CsrfToken, new { expectedRevision = 2, confirmPending = true }, token);
            Assert.Equal(HttpStatusCode.Forbidden, partnerComplete.StatusCode);

            var revision = 2;
            foreach (var (fieldKey, value) in new (string, string)[]
            {
                ("institution", "Banco de teste"), ("borrower", "Tomador de teste"), ("contract_amount", "R$ 100.000,00"),
                ("contract_interest", "12% a.a."), ("interest_regime", "Taxa fixa"), ("notes", "Observação interna")
            })
            {
                using var updated = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, reviewPath, csrf,
                    new { expectedRevision = revision++, key = fieldKey, value, source = "Página 2" }, token);
                Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            }
            using var approved = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, completePath, csrf,
                new { expectedRevision = revision }, token);
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            using var approval = JsonDocument.Parse(await approved.Content.ReadAsStringAsync(token));
            Assert.True(approval.RootElement.GetProperty("completed").GetBoolean());
            using var repeated = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, completePath, csrf,
                new { expectedRevision = revision }, token);
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            using var locked = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, reviewPath, csrf,
                new { expectedRevision = revision + 1, key = "notes", value = "Alteração tardia" }, token);
            Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
            using var published = await partner.Client.GetAsync(publishedPath, token);
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            using var publishedBody = JsonDocument.Parse(await published.Content.ReadAsStringAsync(token));
            var publishedFields = publishedBody.RootElement.GetProperty("fields").EnumerateArray().ToArray();
            Assert.Contains(publishedFields, field => field.GetProperty("value").GetString() == "00043-A");
            Assert.DoesNotContain(publishedFields, field => field.GetProperty("key").GetString() == "notes" ||
                field.TryGetProperty("source", out _));
            await using var otherPartner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, token);
            using var foreign = await otherPartner.Client.GetAsync(publishedPath, token);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using var partnerDetail = await partner.Client.GetAsync($"/api/v1/attendances/{attendanceId:D}", token);
            using var partnerBody = JsonDocument.Parse(await partnerDetail.Content.ReadAsStringAsync(token));
            Assert.Equal("review_completed", partnerBody.RootElement.GetProperty("diagnosisStatus").GetString());

            var largerPdf = new byte[10 * 1024 * 1024 + 1];
            ValidPdf.CopyTo(largerPdf, 0);
            using var normalUpload = await UploadAsync(partner.Client, partner.CsrfToken, attendanceId.Value,
                "larger.pdf", "application/pdf", largerPdf, token);
            AssertDocumentStatus(normalUpload, HttpStatusCode.BadRequest, "regular PDF beyond 10 MiB");
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            using var contractUpload = await UploadAsync(partner.Client, partner.CsrfToken, attendanceId.Value,
                "larger.pdf", "application/pdf", largerPdf, token, kind: "bank_contract");
            AssertDocumentStatus(contractUpload, HttpStatusCode.Created, "bank contract beyond 10 MiB");
            using var secondBody = JsonDocument.Parse(await contractUpload.Content.ReadAsStringAsync(token));
            var secondId = ReadDocumentId(secondBody.RootElement);
            await using (var secondScope = factory.Services.CreateAsyncScope())
            {
                var db = secondScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                await db.ContractExtractions.Where(row => row.DocumentId == secondId)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ContractExtractionEntity.Ready)
                        .SetProperty(row => row.ResultJson, fields), token);
            }
            var secondComplete = $"/api/v1/attendances/{attendanceId:D}/documents/{secondId:D}/contract-extraction/review/complete";
            using var blockedSecond = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                secondComplete, csrf, new { expectedRevision = 0 }, token);
            Assert.Equal(HttpStatusCode.Conflict, blockedSecond.StatusCode);
            using var confirmed = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                secondComplete, csrf, new { expectedRevision = 0, confirmPending = true }, token);
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            using var confirmedBody = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync(token));
            Assert.True(confirmedBody.RootElement.GetProperty("completed").GetBoolean());
            Assert.False(confirmedBody.RootElement.GetProperty("analysis").GetProperty("complete").GetBoolean());
            using var publishedIncomplete = await partner.Client.GetAsync(publishedPath, token);
            using var publishedIncompleteBody = JsonDocument.Parse(await publishedIncomplete.Content.ReadAsStringAsync(token));
            Assert.True(publishedIncompleteBody.RootElement.GetProperty("hasPending").GetBoolean());
            Assert.DoesNotContain("privado", publishedIncompleteBody.RootElement.GetRawText());
            Assert.Single(publishedIncompleteBody.RootElement.GetProperty("others").EnumerateArray());
            var opinionPath = secondComplete[..^"/complete".Length];
            var opinionValue = JsonSerializer.Serialize(new
            {
                extension = new OpinionAnswer("yes", "justificativa privada"),
                reduction = new OpinionAnswer("no", "análise interna"),
                high_risk = new OpinionAnswer("no", "revisado"),
                medium_risk = new OpinionAnswer("yes", "revisado"),
                defense = new OpinionAnswer("yes", "revisado")
            });
            using var draft = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, opinionPath, csrf,
                new { expectedRevision = 1, key = "opinion_draft", value = opinionValue }, token);
            Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
            using var before = await partner.Client.GetAsync(publishedPath, token);
            Assert.DoesNotContain("Alongamento", await before.Content.ReadAsStringAsync(token));
            using var opinionApproval = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put, opinionPath, csrf,
                new { expectedRevision = 2, key = "opinion_approved", value = opinionValue }, token);
            Assert.Equal(HttpStatusCode.OK, opinionApproval.StatusCode);
            using var after = await partner.Client.GetAsync(publishedPath, token);
            using var report = JsonDocument.Parse(await after.Content.ReadAsStringAsync(token));
            Assert.Equal(5, report.RootElement.GetProperty("opinion").EnumerateObject().Count());
            Assert.DoesNotContain("privada", report.RootElement.GetRawText());

        }
        finally
        {
            if (attendanceId is Guid id)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var contractIds = db.ContractExtractions.Where(row => row.Document.AttendanceId == id).Select(row => row.DocumentId);
                await db.ContractReviewRevisions.Where(row => contractIds.Contains(row.DocumentId)).ExecuteDeleteAsync(token);
                await db.ContractExtractions.Where(row => row.Document.AttendanceId == id).ExecuteDeleteAsync(token);
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, token);
            }
            await factory.DeleteUserAsync(admin.Id, token);
        }
    }

    [Fact]
    public async Task Contract_review_ai_uses_only_selected_evidence_and_does_not_save_a_revision()
    {
        const string activity = "extracao-dados-bancarios";
        var token = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, token);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, token);
        var admin = await factory.CreateUserAsync(emailConfirmed: true, token, administrator: true);
        Guid? attendanceId = null;
        Guid? usageId = null;
        Guid? opinionUsageId = null;
        AiPrompt? originalPrompt = null;
        AiPrompt? originalOpinion = null;
        AiPrompt? originalReview = null;
        var configured = false;
        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, admin, token);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partner.PartnerId, token);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            using var upload = await UploadAsync(client, csrf, attendanceId.Value, "synthetic.pdf", "application/pdf",
                ValidPdf, token, kind: "bank_contract");
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
            using var body = JsonDocument.Parse(await upload.Content.ReadAsStringAsync(token));
            var documentId = ReadDocumentId(body.RootElement);
            var extractionPath = $"/api/v1/attendances/{attendanceId:D}/documents/{documentId:D}/contract-extraction";
            var path = $"{extractionPath}/review/suggestion";
            var request = new { operationId = Guid.NewGuid(), expectedRevision = 0, key = "collateral", candidates = new[] { 1 } };

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var fields = JsonSerializer.Serialize(new ContractFields([], ["collateral"], Candidates:
            [
                new("collateral", "Penhor", 2, "Penhor de safra"),
                new("collateral", "Hipoteca", 3, "Hipoteca do imóvel rural")
            ]));
            await db.ContractExtractions.Where(row => row.DocumentId == documentId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ContractExtractionEntity.Ready)
                    .SetProperty(row => row.ResultJson, fields), token);
            var prompt = await db.Set<AiPrompt>().FindAsync([activity], token);
            originalPrompt = prompt;
            // The administrative sample can be disabled while production uses the configured model.
            var configuredPrompt = new AiPrompt(activity, "test/extraction-only", "Prompt only for extraction", false);
            if (prompt is null) db.Add(configuredPrompt);
            else db.Entry(prompt).CurrentValues.SetValues(configuredPrompt);
            await db.SaveChangesAsync(token);
            configured = true;
            originalReview = await db.Set<AiPrompt>().AsNoTracking().SingleAsync(p => p.Activity == "revisao-propostas-contrato", token);
            var renamed = originalReview with { DisplayName = "Conferência de garantias", Model = "openai/gpt-6-luna", Prompt = "Revisar garantias." };
            using var savedReview = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Put,
                "/api/v1/openrouter/prompt", csrf, renamed, token);
            Assert.Equal(HttpStatusCode.NoContent, savedReview.StatusCode);
            Assert.Equal(renamed, await db.Set<AiPrompt>().AsNoTracking().SingleAsync(p => p.Activity == renamed.Activity, token));

            using var denied = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Post, path,
                partner.CsrfToken, request, token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var invalid = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, path, csrf,
                request with { candidates = [2] }, token);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var stale = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, path, csrf,
                request with { expectedRevision = 1 }, token);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Single(factory.ExternalTransport.Requests);

            const string output = """{"parts":[{"index":0,"text":"Hipoteca do imóvel rural"}]}""";
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    usage = new { cost = 0.017m },
                    choices = new[] { new { finish_reason = "stop", message = new { content = output } } }
                }))
            });
            using var suggested = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, path, csrf, request, token);
            Assert.Equal(HttpStatusCode.OK, suggested.StatusCode);
            Assert.True(suggested.Headers.CacheControl?.NoStore);
            using var suggestion = JsonDocument.Parse(await suggested.Content.ReadAsStringAsync(token));
            Assert.Equal("Hipoteca do imóvel rural", suggestion.RootElement.GetProperty("suggestion").GetProperty("value").GetString());
            Assert.Equal("Contrato · página 3", suggestion.RootElement.GetProperty("suggestion").GetProperty("source").GetString());
            using var replay = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, path, csrf, request, token);
            Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);

            var inference = Assert.Single(factory.ExternalTransport.Requests, item => item.Uri?.Host == "openrouter.ai");
            using var sent = JsonDocument.Parse(inference.Content);
            Assert.True(sent.RootElement.GetProperty("provider").GetProperty("zdr").GetBoolean());
            Assert.False(sent.RootElement.GetProperty("provider").GetProperty("allow_fallbacks").GetBoolean());
            Assert.Equal("openai/gpt-6-luna", sent.RootElement.GetProperty("model").GetString());
            Assert.StartsWith("Revisar garantias.", sent.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
            Assert.Equal("json_schema", sent.RootElement.GetProperty("response_format").GetProperty("type").GetString());
            using var content = JsonDocument.Parse(sent.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var selected = Assert.Single(content.RootElement.GetProperty("proposals").EnumerateArray());
            Assert.Equal("Hipoteca do imóvel rural", selected.GetProperty("evidence").GetString());
            Assert.False(await db.ContractReviewRevisions.AnyAsync(row => row.DocumentId == documentId, token));
            var charge = await db.Set<AiUsage>().SingleAsync(row => row.Activity == "revisao-propostas-contrato" &&
                row.CostUsd == 0.017m, token);
            usageId = charge.Id;
            Assert.Equal("completed", charge.Status);

            originalOpinion = await db.Set<AiPrompt>().AsNoTracking().SingleAsync(p => p.Activity == CommercialOpinion.Activity, token);
            Assert.Equal("openai/gpt-6-luna", originalOpinion.Model);
            Assert.Equal(CommercialOpinion.InitialPrompt, originalOpinion.Prompt);
            await db.Set<AiPrompt>().Where(p => p.Activity == CommercialOpinion.Activity)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Model, "test/opinion-only")
                    .SetProperty(p => p.Prompt, "Parecer personalizado"), token);
            var opinionRequest = request with { operationId = Guid.NewGuid(), key = "opinion_draft", candidates = [] };
            using var early = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, path, csrf, opinionRequest, token);
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
            using var completed = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                $"{extractionPath}/review/complete", csrf, new { expectedRevision = 0, confirmPending = true }, token);
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
            var pending = JsonSerializer.Serialize(new[] { "extension", "reduction", "high_risk", "medium_risk", "defense" }
                .ToDictionary(key => key, _ => new OpinionAnswer("pending", "Falta evidência")));
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    usage = new { cost = 0.018m },
                    choices = new[] { new { finish_reason = "stop", message = new { content = pending } } }
                }))
            });
            using var opinion = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post, path, csrf,
                opinionRequest with { expectedRevision = 1 }, token);
            Assert.Equal(HttpStatusCode.OK, opinion.StatusCode);
            Assert.Contains("pending", await opinion.Content.ReadAsStringAsync(token));
            var opinionCall = factory.ExternalTransport.Requests.Single(item => item.Uri?.Host == "openrouter.ai" &&
                System.Text.Encoding.UTF8.GetString(item.Content).Contains("test/opinion-only", StringComparison.Ordinal));
            using var opinionSent = JsonDocument.Parse(opinionCall.Content);
            var instructions = opinionSent.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
            Assert.StartsWith("Parecer personalizado", instructions);
            Assert.DoesNotContain("Prompt only for extraction", instructions);
            Assert.Contains("pending", instructions);
            opinionUsageId = await db.Set<AiUsage>().Where(row => row.Activity == "parecer-comercial" &&
                row.CostUsd == 0.018m).Select(row => row.Id).SingleAsync(token);
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            if (originalReview is not null)
            {
                db.Update(originalReview);
                await db.SaveChangesAsync(token);
            }
            if (originalOpinion is not null)
                await db.Set<AiPrompt>().Where(p => p.Activity == CommercialOpinion.Activity)
                    .ExecuteUpdateAsync(set => set.SetProperty(p => p.Model, originalOpinion.Model)
                        .SetProperty(p => p.Prompt, originalOpinion.Prompt), token);
            if (opinionUsageId.HasValue)
                await db.Set<AiUsage>().Where(row => row.Id == opinionUsageId).ExecuteDeleteAsync(token);
            if (usageId.HasValue)
                await db.Set<AiUsage>().Where(row => row.Id == usageId).ExecuteDeleteAsync(token);
            if (configured)
            {
                var prompt = await db.Set<AiPrompt>().FindAsync([activity], token);
                if (prompt is not null && originalPrompt is null) db.Remove(prompt);
                else if (prompt is not null && originalPrompt is not null) db.Entry(prompt).CurrentValues.SetValues(originalPrompt);
                await db.SaveChangesAsync(token);
            }
            if (attendanceId is Guid id)
            {
                var ids = db.ContractExtractions.Where(row => row.Document.AttendanceId == id).Select(row => row.DocumentId);
                await db.ContractReviewRevisions.Where(row => ids.Contains(row.DocumentId)).ExecuteDeleteAsync(token);
                await db.ContractExtractions.Where(row => row.Document.AttendanceId == id).ExecuteDeleteAsync(token);
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, token);
            }
            await factory.DeleteUserAsync(admin.Id, token);
        }
    }

    [Theory]
    [InlineData("administrator")]
    [InlineData("lawyer")]
    public async Task Initial_pdf_is_validated_uploaded_to_private_storage_and_retrieved_through_the_authorized_pipeline(
        string role)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(
            emailConfirmed: true,
            cancellationToken,
            administrator: role == "administrator");
        if (role == "lawyer")
        {
            await LeadFlowTestSupport.AssignRoleAsync(factory, user.Id, role, cancellationToken);
        }

        Guid? attendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));

            using var upload = await UploadAsync(
                client,
                csrf,
                attendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);

            AssertDocumentStatus(upload, HttpStatusCode.Created, "valid initial PDF upload");
            var uploadBody = await upload.Content.ReadAsStringAsync(cancellationToken);
            using var metadata = JsonDocument.Parse(uploadBody);
            var root = metadata.RootElement;
            var documentId = ReadDocumentId(root);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var cleanupIntent = await dbContext.DocumentObjectCleanupIntents
                    .SingleAsync(item => item.Id == documentId, cancellationToken);
                Assert.Equal(DocumentObjectCleanupEntity.CompletedState, cleanupIntent.State);
                Assert.Equal(0, cleanupIntent.AttemptCount);
                Assert.Null(cleanupIntent.LastFailureCategory);
            }

            Assert.True(root.TryGetProperty("itemId", out var itemId) is false || itemId.ValueKind == JsonValueKind.Null,
                "An initial PDF stays unclassified and has no checklist item.");
            Assert.False(root.TryGetProperty("publicUrl", out _));
            Assert.False(root.TryGetProperty("signedUrl", out _));
            Assert.DoesNotContain("server-only-test-key", uploadBody, StringComparison.Ordinal);

            var storageUpload = Assert.Single(factory.ExternalTransport.Requests);
            Assert.Equal(HttpMethod.Post, storageUpload.Method);
            Assert.Contains("/object/private-documents/", storageUpload.Uri!.AbsolutePath, StringComparison.Ordinal);
            Assert.Equal("false", Assert.Single(storageUpload.Headers["x-upsert"]));
            Assert.Equal(ValidPdf, storageUpload.Content);

            using var listing = await client.GetAsync(
                $"/api/v1/attendances/{attendanceId.Value:D}/documents",
                cancellationToken);
            AssertDocumentStatus(listing, HttpStatusCode.OK, "authorized initial document listing");
            Assert.True(listing.Headers.CacheControl?.NoStore == true);
            var listingBody = await listing.Content.ReadAsStringAsync(cancellationToken);
            Assert.Contains(documentId.ToString("D"), listingBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sufficient", listingBody, StringComparison.OrdinalIgnoreCase);

            var retrieved = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(ValidPdf)
            };
            retrieved.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            factory.ExternalTransport.EnqueueResponse(retrieved);

            using var download = await client.GetAsync(
                $"/api/v1/attendances/{attendanceId.Value:D}/documents/{documentId:D}/content",
                cancellationToken);

            AssertDocumentStatus(download, HttpStatusCode.OK, "authorized initial PDF retrieval");
            Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
            Assert.True(download.Headers.CacheControl?.NoStore == true);
            Assert.Equal(ValidPdf, await download.Content.ReadAsByteArrayAsync(cancellationToken));
            var requests = factory.ExternalTransport.Requests.ToArray();
            Assert.Equal(2, requests.Length);
            Assert.Equal(HttpMethod.Get, requests[1].Method);
            Assert.Contains("/object/private-documents/", requests[1].Uri!.AbsolutePath, StringComparison.Ordinal);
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
    public async Task Internal_role_outside_the_approved_matrix_cannot_upload_or_read_documents()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken, administrator: false);
        await LeadFlowTestSupport.AssignRoleAsync(factory, user.Id, "commercial", cancellationToken);

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            var attendanceId = Guid.NewGuid();
            var documentId = Guid.NewGuid();

            using var upload = await UploadAsync(
                client,
                csrf,
                attendanceId,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);
            using var listing = await client.GetAsync(
                $"/api/v1/attendances/{attendanceId:D}/documents",
                cancellationToken);
            using var download = await client.GetAsync(
                $"/api/v1/attendances/{attendanceId:D}/documents/{documentId:D}/content",
                cancellationToken);

            AssertDocumentStatus(upload, HttpStatusCode.Forbidden, "commercial internal document upload");
            AssertDocumentStatus(listing, HttpStatusCode.Forbidden, "commercial internal document listing");
            AssertDocumentStatus(download, HttpStatusCode.Forbidden, "commercial internal document retrieval");
            Assert.Empty(factory.ExternalTransport.Requests);
        }
        finally
        {
            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Partner_contact_can_upload_and_read_only_own_attendance_pdfs_with_active_grants()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, cancellationToken);
        var internalUser = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? otherPartnerId = null;
        Guid? otherAttendanceId = null;
        Guid? ownAttendanceId = null;
        Guid? documentId = null;

        try
        {
            using var internalClient = factory.CreateInternalClient();
            var internalCsrf = await AccessEndpointTestSupport.LoginInternalAsync(
                internalClient,
                internalUser,
                cancellationToken);
            otherPartnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            otherAttendanceId = await LeadFlowTestSupport.RegisterLeadAsync(
                internalClient,
                internalCsrf,
                otherPartnerId.Value,
                cancellationToken);

            using var createOwnLead = await AccessEndpointTestSupport.SendJsonAsync(
                partner.Client,
                HttpMethod.Post,
                "/api/v1/leads",
                partner.CsrfToken,
                LeadFlowTestSupport.ValidLeadRequest(partner.PartnerId),
                cancellationToken);
            AssertDocumentStatus(createOwnLead, HttpStatusCode.Created, "partner creates own attendance with active grant");
            using (var leadBody = JsonDocument.Parse(await createOwnLead.Content.ReadAsStringAsync(cancellationToken)))
            {
                ownAttendanceId = leadBody.RootElement.GetProperty("attendanceId").GetGuid();
            }

            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            using var upload = await UploadAsync(
                partner.Client,
                partner.CsrfToken,
                ownAttendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);
            AssertDocumentStatus(upload, HttpStatusCode.Created, "partner PDF upload with active grant");
            using (var uploadBody = JsonDocument.Parse(await upload.Content.ReadAsStringAsync(cancellationToken)))
            {
                documentId = ReadDocumentId(uploadBody.RootElement);
            }

            using var listing = await partner.Client.GetAsync(
                $"/api/v1/attendances/{ownAttendanceId.Value:D}/documents",
                cancellationToken);
            AssertDocumentStatus(listing, HttpStatusCode.OK, "partner reads own attendance documents with active grant");
            using (var listingBody = JsonDocument.Parse(await listing.Content.ReadAsStringAsync(cancellationToken)))
            {
                Assert.Contains(
                    listingBody.RootElement.EnumerateArray(),
                    item => ReadDocumentId(item) == documentId.Value);
            }

            var storageResponse = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(ValidPdf)
            };
            storageResponse.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            factory.ExternalTransport.EnqueueResponse(storageResponse);
            using var download = await partner.Client.GetAsync(
                $"/api/v1/attendances/{ownAttendanceId.Value:D}/documents/{documentId.Value:D}/content",
                cancellationToken);
            AssertDocumentStatus(download, HttpStatusCode.OK, "partner downloads own private PDF with active grant");
            Assert.Equal(ValidPdf, await download.Content.ReadAsByteArrayAsync(cancellationToken));

            using var foreignUpload = await UploadAsync(
                partner.Client,
                partner.CsrfToken,
                otherAttendanceId.Value,
                "foreign.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);
            using var foreignListing = await partner.Client.GetAsync(
                $"/api/v1/attendances/{otherAttendanceId.Value:D}/documents",
                cancellationToken);
            using var foreignDownload = await partner.Client.GetAsync(
                $"/api/v1/attendances/{otherAttendanceId.Value:D}/documents/{documentId.Value:D}/content",
                cancellationToken);
            AssertDocumentStatus(foreignUpload, HttpStatusCode.NotFound, "partner upload to another partner attendance");
            AssertDocumentStatus(foreignListing, HttpStatusCode.NotFound, "partner list another partner attendance");
            AssertDocumentStatus(foreignDownload, HttpStatusCode.NotFound, "partner download from another partner attendance");

            await LeadFlowTestSupport.RemoveContactGrantAsync(
                factory,
                partner,
                LeadFlowTestSupport.DocumentUploadGrant,
                cancellationToken);
            using var uploadWithoutGrant = await UploadAsync(
                partner.Client,
                partner.CsrfToken,
                ownAttendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);
            AssertDocumentStatus(uploadWithoutGrant, HttpStatusCode.Forbidden, "partner upload after active grant removal");

            await LeadFlowTestSupport.RemoveContactGrantAsync(
                factory,
                partner,
                LeadFlowTestSupport.DocumentReadGrant,
                cancellationToken);
            using var listingWithoutGrant = await partner.Client.GetAsync(
                $"/api/v1/attendances/{ownAttendanceId.Value:D}/documents",
                cancellationToken);
            using var downloadWithoutGrant = await partner.Client.GetAsync(
                $"/api/v1/attendances/{ownAttendanceId.Value:D}/documents/{documentId.Value:D}/content",
                cancellationToken);
            AssertDocumentStatus(listingWithoutGrant, HttpStatusCode.Forbidden, "partner document listing after active grant removal");
            AssertDocumentStatus(downloadWithoutGrant, HttpStatusCode.Forbidden, "partner document download after active grant removal");
            Assert.Equal(2, factory.ExternalTransport.Requests.Count);
        }
        finally
        {
            if (ownAttendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, ownAttendanceId.Value, cancellationToken);
            }

            if (otherAttendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, otherAttendanceId.Value, cancellationToken);
            }

            if (otherPartnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, otherPartnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(internalUser.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Idempotency_key_cannot_replay_a_document_into_a_different_attendance()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        Guid? firstAttendanceId = null;
        Guid? secondAttendanceId = null;
        Guid? partnerId = null;

        try
        {
            using var client = factory.CreateInternalClient();
            var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
            partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
            firstAttendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);
            secondAttendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId.Value, cancellationToken);
            var idempotencyKey = Guid.NewGuid().ToString("N");
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));

            using var firstUpload = await UploadAsync(
                client,
                csrf,
                firstAttendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken,
                idempotencyKey);
            AssertDocumentStatus(firstUpload, HttpStatusCode.Created, "first upload for idempotency key");
            using var firstBody = JsonDocument.Parse(await firstUpload.Content.ReadAsStringAsync(cancellationToken));
            var firstDocumentId = ReadDocumentId(firstBody.RootElement);

            using var replay = await UploadAsync(
                client,
                csrf,
                secondAttendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken,
                idempotencyKey);
            AssertDocumentStatus(replay, HttpStatusCode.Conflict, "idempotency key reused for another attendance");
            var replayBody = await replay.Content.ReadAsStringAsync(cancellationToken);
            Assert.DoesNotContain(firstDocumentId.ToString("D"), replayBody, StringComparison.OrdinalIgnoreCase);
            Assert.Single(factory.ExternalTransport.Requests);
        }
        finally
        {
            if (firstAttendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, firstAttendanceId.Value, cancellationToken);
            }

            if (secondAttendanceId is not null)
            {
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, secondAttendanceId.Value, cancellationToken);
            }

            if (partnerId is not null)
            {
                await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId.Value, cancellationToken);
            }

            await factory.DeleteUserAsync(user.Id, cancellationToken);
        }
    }

    [Fact]
    public async Task Invalid_pdf_is_rejected_without_calling_storage_or_creating_document_metadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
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
            var documentsBefore = await CountDocumentsAsync(factory, cancellationToken);

            using var response = await UploadAsync(
                client,
                csrf,
                attendanceId.Value,
                "not-a-pdf.pdf",
                "application/pdf",
                System.Text.Encoding.UTF8.GetBytes("this is not a PDF"),
                cancellationToken);

            AssertDocumentStatus(response, HttpStatusCode.BadRequest, "invalid PDF signature");
            Assert.Empty(factory.ExternalTransport.Requests);
            var documentsAfter = await CountDocumentsAsync(factory, cancellationToken);
            Assert.True(documentsBefore is not null && documentsAfter is not null,
                "T028 test-first expectation: DocumentEntity must be mapped to verify no metadata row was written.");
            Assert.Equal(documentsBefore, documentsAfter);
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
    public async Task Storage_failure_returns_503_and_reconciles_without_a_document_row()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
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
            var documentsBefore = await CountDocumentsAsync(factory, cancellationToken);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

            using var response = await UploadAsync(
                client,
                csrf,
                attendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);

            AssertDocumentStatus(response, HttpStatusCode.ServiceUnavailable, "private Storage failure");
            var storageRequest = Assert.Single(factory.ExternalTransport.Requests);
            Assert.Equal(HttpMethod.Post, storageRequest.Method);
            var documentsAfter = await CountDocumentsAsync(factory, cancellationToken);
            Assert.True(documentsBefore is not null && documentsAfter is not null,
                "T028 test-first expectation: DocumentEntity must be mapped to verify Storage-failure reconciliation.");
            Assert.Equal(documentsBefore, documentsAfter);
            var cleanupId = ReadCleanupId(factory.ExternalTransport.Requests.Single());
            await using var cleanupScope = factory.Services.CreateAsyncScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var cleanupIntent = await cleanupDb.DocumentObjectCleanupIntents
                .SingleAsync(item => item.Id == cleanupId, cancellationToken);
            Assert.Equal(DocumentObjectCleanupEntity.PendingState, cleanupIntent.State);
            Assert.Equal("upload_failed", cleanupIntent.LastFailureCategory);
            Assert.Equal(0, cleanupIntent.AttemptCount);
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
    public async Task Database_failure_after_private_upload_deletes_the_orphaned_object_and_metadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory(failDocumentSaveAfterUpload: true);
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
            var documentsBefore = await CountDocumentsAsync(factory, cancellationToken);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.NoContent));

            using var response = await UploadAsync(
                client,
                csrf,
                attendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);

            Assert.True(
                response.StatusCode != HttpStatusCode.NotFound,
                "T029 tests-first baseline: the initial-document route is not mapped yet (404); reconciliation assertions require the route to exist.");
            Assert.False(
                response.IsSuccessStatusCode,
                "A private object without a persisted document link must never be acknowledged as a successful upload.");
            var failureBody = await response.Content.ReadAsStringAsync(cancellationToken);
            Assert.DoesNotContain("initial.pdf", failureBody, StringComparison.OrdinalIgnoreCase);
            var requests = factory.ExternalTransport.Requests.ToArray();
            Assert.Equal(2, requests.Length);
            Assert.Equal(HttpMethod.Post, requests[0].Method);
            Assert.Equal(HttpMethod.Delete, requests[1].Method);
            const string uploadObjectPathPrefix = "/storage/v1/object/private-documents/";
            var uploadObjectPath = requests[0].Uri!.AbsolutePath;
            Assert.StartsWith(uploadObjectPathPrefix, uploadObjectPath, StringComparison.Ordinal);
            var uploadedObjectKey = Uri.UnescapeDataString(uploadObjectPath[uploadObjectPathPrefix.Length..]);
            Assert.Equal("/storage/v1/object/private-documents", requests[1].Uri!.AbsolutePath);
            using (var deleteBody = JsonDocument.Parse(requests[1].Content))
            {
                Assert.Equal(new[] { "prefixes" }, deleteBody.RootElement.EnumerateObject().Select(property => property.Name));
                Assert.Equal(
                    new[] { uploadedObjectKey },
                    deleteBody.RootElement.GetProperty("prefixes").EnumerateArray().Select(prefix => prefix.GetString()));
            }
            Assert.True(factory.StorageState.UploadSucceeded);
            Assert.True(factory.StorageState.DeleteSucceeded);

            var documentsAfter = await CountDocumentsAsync(factory, cancellationToken);
            Assert.True(documentsBefore is not null && documentsAfter is not null,
                "T028 test-first expectation: DocumentEntity must be mapped to verify failed-link reconciliation.");
            Assert.Equal(documentsBefore, documentsAfter);
            var cleanupId = ReadCleanupId(factory.ExternalTransport.Requests.Single(request => request.Method == HttpMethod.Post));
            await using var cleanupScope = factory.Services.CreateAsyncScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var cleanupIntent = await cleanupDb.DocumentObjectCleanupIntents
                .SingleAsync(item => item.Id == cleanupId, cancellationToken);
            Assert.Equal(DocumentObjectCleanupEntity.CompletedState, cleanupIntent.State);
            Assert.Equal(1, cleanupIntent.AttemptCount);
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
    public async Task Failed_orphan_delete_is_durably_retried_and_metadata_is_checked_before_each_delete()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory(failDocumentSaveAfterUpload: true);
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
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

            using var response = await UploadAsync(
                client,
                csrf,
                attendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);

            AssertDocumentStatus(response, HttpStatusCode.ServiceUnavailable, "orphan cleanup scheduled after delete failure");
            var cleanupId = ReadCleanupId(factory.ExternalTransport.Requests.Single(request => request.Method == HttpMethod.Post));
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var cleanupIntent = await dbContext.DocumentObjectCleanupIntents
                    .SingleAsync(item => item.Id == cleanupId, cancellationToken);
                Assert.Equal(DocumentObjectCleanupEntity.PendingState, cleanupIntent.State);
                Assert.Equal(1, cleanupIntent.AttemptCount);
                Assert.Equal("delete_failed", cleanupIntent.LastFailureCategory);
                Assert.True(cleanupIntent.NextAttemptAt > DateTimeOffset.UtcNow);
                Assert.False(await dbContext.Documents.AnyAsync(cancellationToken));

                // Simulate a second worker run after the persisted backoff interval.
                await dbContext.Database.ExecuteSqlAsync($"""
                    UPDATE justina.document_object_cleanup_intents
                    SET next_attempt_at = {DateTimeOffset.UtcNow.AddSeconds(-1)}
                    WHERE id = {cleanupId}
                    """, cancellationToken);
            }

            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.NoContent));
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var cleanupHandler = scope.ServiceProvider.GetRequiredService<DocumentObjectCleanupHandler>();
                Assert.True(await cleanupHandler.ProcessOneAsync(cleanupId, cancellationToken));
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var cleanupIntent = await dbContext.DocumentObjectCleanupIntents
                    .SingleAsync(item => item.Id == cleanupId, cancellationToken);
                Assert.Equal(DocumentObjectCleanupEntity.CompletedState, cleanupIntent.State);
                Assert.Equal(2, cleanupIntent.AttemptCount);
                Assert.Null(cleanupIntent.NextAttemptAt);
                Assert.False(await dbContext.Documents.AnyAsync(cancellationToken));
            }

            var requests = factory.ExternalTransport.Requests.ToArray();
            Assert.Equal(3, requests.Length);
            Assert.Equal(HttpMethod.Delete, requests[1].Method);
            Assert.Equal(HttpMethod.Delete, requests[2].Method);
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
    public async Task Cleanup_retries_stop_at_the_bounded_attempt_limit_with_durable_exhausted_state()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory(failDocumentSaveAfterUpload: true);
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
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

            using var response = await UploadAsync(
                client,
                csrf,
                attendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);

            AssertDocumentStatus(response, HttpStatusCode.ServiceUnavailable, "initial cleanup failure before bounded retries");
            var cleanupId = ReadCleanupId(factory.ExternalTransport.Requests.Single(request => request.Method == HttpMethod.Post));
            for (var expectedAttempt = 2; expectedAttempt <= DocumentObjectCleanupEntity.MaximumAttempts; expectedAttempt++)
            {
                await using (var scope = factory.Services.CreateAsyncScope())
                {
                    var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                    await dbContext.Database.ExecuteSqlAsync($"""
                        UPDATE justina.document_object_cleanup_intents
                        SET next_attempt_at = {DateTimeOffset.UtcNow.AddSeconds(-1)}, revision = revision + 1
                        WHERE id = {cleanupId}
                        """, cancellationToken);
                }

                factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                await using var workerScope = factory.Services.CreateAsyncScope();
                var cleanupHandler = workerScope.ServiceProvider.GetRequiredService<DocumentObjectCleanupHandler>();
                Assert.True(await cleanupHandler.ProcessOneAsync(cleanupId, cancellationToken));
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var cleanupIntent = await dbContext.DocumentObjectCleanupIntents
                    .SingleAsync(item => item.Id == cleanupId, cancellationToken);
                Assert.Equal(DocumentObjectCleanupEntity.ExhaustedState, cleanupIntent.State);
                Assert.Equal(DocumentObjectCleanupEntity.MaximumAttempts, cleanupIntent.AttemptCount);
                Assert.Equal("retry_limit_reached", cleanupIntent.LastFailureCategory);
                Assert.Null(cleanupIntent.NextAttemptAt);

                var cleanupHandler = scope.ServiceProvider.GetRequiredService<DocumentObjectCleanupHandler>();
                Assert.False(await cleanupHandler.ProcessOneAsync(cleanupId, cancellationToken));
            }

            Assert.Equal(DocumentObjectCleanupEntity.MaximumAttempts + 1, factory.ExternalTransport.Requests.Count);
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
    public async Task Reconciliation_completes_an_intent_without_deleting_a_committed_document_object()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory();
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
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));

            using var upload = await UploadAsync(
                client,
                csrf,
                attendanceId.Value,
                "initial.pdf",
                "application/pdf",
                ValidPdf,
                cancellationToken);

            AssertDocumentStatus(upload, HttpStatusCode.Created, "valid initial PDF upload before reconciliation check");
            using var body = JsonDocument.Parse(await upload.Content.ReadAsStringAsync(cancellationToken));
            var documentId = ReadDocumentId(body.RootElement);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                await dbContext.Database.ExecuteSqlAsync($"""
                    UPDATE justina.document_object_cleanup_intents
                    SET state = 'pending', next_attempt_at = {DateTimeOffset.UtcNow.AddSeconds(-1)}, revision = revision + 1
                    WHERE id = {documentId}
                    """, cancellationToken);
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var cleanupHandler = scope.ServiceProvider.GetRequiredService<DocumentObjectCleanupHandler>();
                Assert.False(await cleanupHandler.ProcessOneAsync(documentId, cancellationToken));
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                var cleanupIntent = await dbContext.DocumentObjectCleanupIntents.SingleAsync(item => item.Id == documentId, cancellationToken);
                Assert.Equal(DocumentObjectCleanupEntity.CompletedState, cleanupIntent.State);
                Assert.True(await dbContext.Documents.AnyAsync(item => item.Id == documentId, cancellationToken));
            }

            Assert.Single(factory.ExternalTransport.Requests);
            Assert.Equal(HttpMethod.Post, factory.ExternalTransport.Requests.Single().Method);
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

    private static async Task<HttpResponseMessage> UploadAsync(
        HttpClient client,
        string csrf,
        Guid attendanceId,
        string fileName,
        string contentType,
        byte[] bytes,
        CancellationToken cancellationToken,
        string? idempotencyKey = null,
        string? kind = null)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);
        if (kind is not null)
            content.Add(new StringContent(kind), "kind");
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/attendances/{attendanceId:D}/documents")
        {
            Content = content
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString("N"));
        return await client.SendAsync(request, cancellationToken);
    }

    private static Guid ReadDocumentId(JsonElement response)
    {
        if (response.TryGetProperty("documentId", out var documentId))
        {
            return documentId.GetGuid();
        }

        return response.GetProperty("id").GetGuid();
    }

    private static Guid ReadCleanupId(ExternalHttpRequest request) =>
        Guid.Parse(Path.GetFileNameWithoutExtension(request.Uri!.AbsolutePath));

    private static async Task<int?> CountDocumentsAsync(
        JustinaWebApplicationFactory factory,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var entityType = dbContext.Model.GetEntityTypes().SingleOrDefault(entity => entity.ClrType.Name == "DocumentEntity");
        if (entityType is null)
        {
            return null;
        }

        var setMethod = typeof(DbContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(candidate => candidate.Name == "Set"
                && candidate.IsGenericMethodDefinition
                && candidate.GetParameters().Length == 0);
        var set = (IEnumerable)setMethod.MakeGenericMethod(entityType.ClrType).Invoke(dbContext, null)!;
        return set.Cast<object>().Count();
    }

    private static void AssertDocumentStatus(HttpResponseMessage response, HttpStatusCode expected, string operation)
    {
        Assert.True(
            response.StatusCode == expected,
            $"T029 document contract: {operation} expected {(int)expected}, observed {(int)response.StatusCode}. A 404 is the expected tests-first missing-route baseline; 5xx responses identify a handler/fixture error.");
    }
}

internal sealed class InitialDocumentTestFactory : JustinaWebApplicationFactory
{
    private readonly HttpClient storageHttpClient;
    private readonly IPrivateStorageClient storageClient;

    public InitialDocumentTestFactory(bool failDocumentSaveAfterUpload = false, bool useHistoricalCrmFixtures = true)
        : base(useHistoricalCrmFixtures)
    {
        StorageState = new PrivateStorageTestState();
        storageHttpClient = CreateExternalHttpClient();
        var innerStorageClient = new PrivateStorageClient(
            storageHttpClient,
            new Uri("https://storage.justina.test/storage/v1"),
            "server-only-test-key",
            "private-documents");
        storageClient = new TrackingPrivateStorageClient(innerStorageClient, StorageState);
        FailDocumentSaveAfterUpload = failDocumentSaveAfterUpload;
    }

    public PrivateStorageTestState StorageState { get; }

    private bool FailDocumentSaveAfterUpload { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Documents:ClassifierRole"] = "administrator",
                ["Storage:DocumentsBucket"] = "private-documents",
                ["OpenRouter:ApiKey"] = "synthetic-openrouter-key"
            }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPrivateStorageClient>();
            services.AddSingleton(storageClient);
            services.AddHttpClient("OpenRouterInference").ConfigurePrimaryHttpMessageHandler(() => ExternalTransport);
            if (FailDocumentSaveAfterUpload)
            {
                services.AddSingleton(StorageState);
                services.AddSingleton<ISaveChangesInterceptor, FailDocumentSaveAfterUploadInterceptor>();
                services.AddDbContext<JustinaDbContext>((serviceProvider, options) =>
                    options.AddInterceptors(serviceProvider.GetServices<ISaveChangesInterceptor>()));
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            storageHttpClient.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class PrivateStorageTestState
{
    public bool UploadSucceeded { get; set; }

    public bool DeleteSucceeded { get; set; }
}

internal sealed class TrackingPrivateStorageClient(
    IPrivateStorageClient inner,
    PrivateStorageTestState state) : IPrivateStorageClient
{
    public async Task UploadAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        await inner.UploadAsync(objectKey, content, contentType, cancellationToken);
        state.UploadSucceeded = true;
    }

    public Task<PrivateStorageDownload> DownloadAsync(string objectKey, CancellationToken cancellationToken = default) =>
        inner.DownloadAsync(objectKey, cancellationToken);

    public async Task DeleteAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        await inner.DeleteAsync(objectKey, cancellationToken);
        state.DeleteSucceeded = true;
    }
}

internal sealed class FailDocumentSaveAfterUploadInterceptor(PrivateStorageTestState state) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        ThrowIfDocumentMetadataIsBeingSaved(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDocumentMetadataIsBeingSaved(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void ThrowIfDocumentMetadataIsBeingSaved(DbContext? context)
    {
        if (state.UploadSucceeded
            && context?.ChangeTracker.Entries().Any(entry =>
                entry.Metadata.ClrType.Name == "DocumentObjectCleanupEntity"
                && entry.State == EntityState.Added) == true)
        {
            throw new InvalidOperationException("Cleanup intent must be persisted before private Storage upload.");
        }

        if (state.UploadSucceeded
            && context?.ChangeTracker.Entries().Any(entry =>
                entry.Metadata.ClrType.Name == "DocumentEntity"
                && entry.State is EntityState.Added or EntityState.Modified) == true)
        {
            throw new InvalidOperationException("Simulated document metadata persistence failure after Storage upload.");
        }
    }
}
