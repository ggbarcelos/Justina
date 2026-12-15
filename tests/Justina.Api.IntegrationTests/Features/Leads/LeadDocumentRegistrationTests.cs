using System.IO.Compression;
using System.Xml.Linq;
using Justina.Api.Features.Documents;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Api.IntegrationTests.Features.Leads;

[Collection(AuthApiTestCollection.Name)]
public sealed class LeadDocumentRegistrationTests
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF\n");

    [Fact]
    public async Task Partner_registration_requires_a_contract_and_retries_the_whole_submission_without_duplicates()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory(useHistoricalCrmFixtures: false);
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        await using var anotherPartner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        Guid? attendanceId = null;
        var key = Guid.NewGuid().ToString("N");

        try
        {
            using var missing = await RegisterAsync(partner, key, includeContract: false, ct);
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            using var validation = JsonDocument.Parse(await missing.Content.ReadAsStringAsync(ct));
            Assert.True(validation.RootElement.GetProperty("errors").TryGetProperty("contract", out _));
            Assert.Empty(factory.ExternalTransport.Requests);

            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            using var failed = await RegisterAsync(partner, key, includeContract: true, ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            using var emptyQueue = await partner.Client.GetAsync("/api/v1/attendances", ct);
            using var empty = JsonDocument.Parse(await emptyQueue.Content.ReadAsStringAsync(ct));
            Assert.Equal(0, empty.RootElement.GetProperty("totalCount").GetInt32());

            for (var i = 0; i < 3; i++)
                factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));

            using var created = await RegisterAsync(partner, key, includeContract: true, ct);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var result = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            attendanceId = result.RootElement.GetProperty("attendanceId").GetGuid();

            using var replayed = await RegisterAsync(partner, key, includeContract: true, ct);
            Assert.Equal(HttpStatusCode.Created, replayed.StatusCode);
            using var replay = JsonDocument.Parse(await replayed.Content.ReadAsStringAsync(ct));
            Assert.Equal(attendanceId, replay.RootElement.GetProperty("attendanceId").GetGuid());
            Assert.Equal(5, factory.ExternalTransport.Requests.Count);

            var path = $"/api/v1/attendances/{attendanceId:D}";
            using var documents = await partner.Client.GetAsync($"{path}/documents", ct);
            Assert.Equal(HttpStatusCode.OK, documents.StatusCode);
            using var listed = JsonDocument.Parse(await documents.Content.ReadAsStringAsync(ct));
            Assert.Equal(new[] { "bank_contract", "other", "statement" },
                listed.RootElement.EnumerateArray().Select(row => row.GetProperty("category").GetString()).Order().ToArray());
            using var detail = await partner.Client.GetAsync(path, ct);
            using var detailBody = JsonDocument.Parse(await detail.Content.ReadAsStringAsync(ct));
            Assert.Equal(ContractExtractionEntity.Pending, detailBody.RootElement.GetProperty("diagnosisStatus").GetString());
            using var foreign = await anotherPartner.Client.GetAsync($"{path}/documents", ct);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            using var oldMeeting = await AccessEndpointTestSupport.SendJsonAsync(partner.Client, HttpMethod.Post,
                $"{path}/meeting-request", partner.CsrfToken, new { expectedVersion = 1 }, ct);
            Assert.Equal(HttpStatusCode.NotFound, oldMeeting.StatusCode);
        }
        finally
        {
            if (attendanceId is Guid id)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                await db.ContractExtractions.Where(row => row.Document.AttendanceId == id).ExecuteDeleteAsync(ct);
                await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
            }
        }
    }

    [Fact]
    public async Task Batch_isolated_by_contract_exports_only_matched_balances_and_deletes_all_objects()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new InitialDocumentTestFactory(useHistoricalCrmFixtures: false);
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, ct);
        await using var partner = await LeadFlowTestSupport.CreatePartnerAccountAsync(factory, ct);
        var admin = await factory.CreateUserAsync(emailConfirmed: true, ct);
        using var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, admin, ct);
        for (var i = 0; i < 9; i++)
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.Created));

        var key = Guid.NewGuid().ToString("N");
        using var created = await RegisterAsync(partner, key, true, ct, 7);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
        var id = body.RootElement.GetProperty("attendanceId").GetGuid();
        var path = $"/api/v1/attendances/{id:D}";
        try
        {
            using var replay = await RegisterAsync(partner, key, true, ct, 7);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal(9, factory.ExternalTransport.Requests.Count);
            using var denied = await partner.Client.GetAsync($"{path}/contracts.xlsx", ct);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var docs = await db.Documents.Where(d => d.AttendanceId == id).Select(d => d.Id).ToArrayAsync(ct);
            var jobs = await db.ContractExtractions.Include(e => e.Document).Where(e => docs.Contains(e.DocumentId))
                .OrderBy(e => e.DocumentId).ToArrayAsync(ct);
            Assert.Equal(8, jobs.Length);
            var index = 0;
            foreach (var job in jobs)
            {
                var statement = job.Document.Category == "statement";
                job.Status = ContractExtractionEntity.Ready;
                job.ResultJson = JsonSerializer.Serialize(new ContractFields([
                    new("contract_number", statement ? "003" : (++index).ToString("D3"), 1, "Número"),
                    new("borrower", "=1+2", 1, "Nome"),
                    new("current_balance", statement ? "R$ 450,00" : "R$ 999,00", 1, "Saldo")], []));
            }
            await db.SaveChangesAsync(ct);
            var contracts = jobs.Where(j => j.Document.Category == "bank_contract").ToArray();
            using var first = await client.GetAsync($"{path}/documents/{contracts[0].DocumentId}/contract-extraction", ct);
            using var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync(ct));
            Assert.True(firstJson.RootElement.GetProperty("canEdit").GetBoolean());
            db.ContractReviewRevisions.Add(new ContractReviewRevision(contracts[^1].DocumentId, 1,
                admin.AdminUserId, DateTimeOffset.UtcNow, "[]", completed: true));
            await db.SaveChangesAsync(ct);
            using var detail = await partner.Client.GetAsync(path, ct);
            using var detailJson = JsonDocument.Parse(await detail.Content.ReadAsStringAsync(ct));
            Assert.Equal("ready_for_review", detailJson.RootElement.GetProperty("diagnosisStatus").GetString());
            using var blocked = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                $"{path}/contracts.xlsx", csrf, new { }, ct);
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            foreach (var contract in contracts.SkipLast(1))
                db.ContractReviewRevisions.Add(new ContractReviewRevision(contract.DocumentId, 1,
                    admin.AdminUserId, DateTimeOffset.UtcNow, JsonSerializer.Serialize(new ContractReviewField[] {
                        new("notes", "Retornar amanhã", null), new("institution", "Banco revisado", "Página 1")
                    }), completed: true));
            await db.SaveChangesAsync(ct);
            using var absent = await client.GetAsync($"{path}/contracts.xlsx", ct);
            Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
            using var saved = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                $"{path}/contracts.xlsx", csrf, new { }, ct);
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            using var repeated = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Post,
                $"{path}/contracts.xlsx", csrf, new { }, ct);
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            using var list = await client.GetAsync($"{path}/documents?review=true", ct);
            list.EnsureSuccessStatusCode();
            var items = JsonSerializer.Deserialize<InitialDocumentResponse[]>(await list.Content.ReadAsStringAsync(ct), JsonSerializerOptions.Web)!;
            Assert.Equal(7, items.Count(d => d.ReviewCompleted && d.WorkbookAvailable && d.ContractNumber is not null));
            var upload = factory.ExternalTransport.Requests.Last();
            Assert.EndsWith(".xlsx", upload.Uri!.AbsolutePath);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new ByteArrayContent(upload.Content) });
            using var export = await client.GetAsync($"{path}/contracts.xlsx", ct);
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            using var zip = new ZipArchive(new MemoryStream(await export.Content.ReadAsByteArrayAsync(ct)));
            using var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var xml = XDocument.Load(sheet);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            Assert.Empty(xml.Descendants(ns + "f"));
            var rows = xml.Descendants(ns + "row").Skip(1).ToArray();
            Assert.Equal(7, rows.Length);
            foreach (var row in rows)
            {
                var cells = row.Elements(ns + "c").Select(c => c.Value).ToArray();
                Assert.Equal(17, cells.Length);
                Assert.Equal("=1+2", cells[0]);
                Assert.Equal(cells[1] == "003" ? "R$ 450,00" : "", cells[9]);
            }
            Assert.Single(rows, r => r.Value.Contains("R$ 450,00"));
            Assert.NotNull(zip.GetEntry("xl/styles.xml"));
            using var auditSheet = zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
            var audit = XDocument.Load(auditSheet);
            Assert.Contains("Pendências da revisão", audit.Root!.Value);
            Assert.Contains("Valor originalmente contratado", audit.Root.Value);
            Assert.Contains("Banco revisado", xml.Root!.Value);
            using var decisions = zip.GetEntry("xl/worksheets/sheet3.xml")!.Open();
            Assert.Contains("Retornar amanhã", XDocument.Load(decisions).Root!.Value);
            using var deleted = await AccessEndpointTestSupport.SendJsonAsync(client, HttpMethod.Delete,
                $"{path}/lead?expectedVersion=1", csrf, new { }, ct);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.False(await db.Documents.AnyAsync(d => docs.Contains(d.Id), ct));
            Assert.False(await db.ContractExtractions.AnyAsync(e => docs.Contains(e.DocumentId), ct));
            var cleanup = scope.ServiceProvider.GetRequiredService<DocumentObjectCleanupHandler>();
            foreach (var documentId in docs)
            {
                factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.NoContent));
                Assert.True(await cleanup.ProcessOneAsync(documentId, ct));
            }
            var workbook = await db.DocumentObjectCleanupIntents.AsNoTracking()
                .SingleAsync(i => i.ObjectKey.StartsWith($"consolidacoes/{id:N}/"), ct);
            factory.ExternalTransport.EnqueueResponse(new HttpResponseMessage(HttpStatusCode.NoContent));
            Assert.True(await cleanup.ProcessOneAsync(workbook.Id, ct));
            Assert.Equal(21, factory.ExternalTransport.Requests.Count);
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            await db.ContractExtractions.Where(row => row.Document.AttendanceId == id).ExecuteDeleteAsync(ct);
            await LeadFlowTestSupport.DeleteLeadRecordsAsync(factory, id, ct);
        }
    }

    private static async Task<HttpResponseMessage> RegisterAsync(
        PartnerApiTestAccount partner, string key, bool includeContract, CancellationToken cancellationToken, int count = 1)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(new
        {
            name = "Pessoa de teste", contact = "(11) 5555-0100", email = "lead@example.test", reason = "Análise contratual",
            partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm", source = "referral"
        })), "lead");
        if (includeContract)
            for (var i = 0; i < count; i++) AddPdf("contract");
        AddPdf("statement");
        AddPdf("other");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/leads") { Content = form };
        request.Headers.Add("X-CSRF-Token", partner.CsrfToken);
        request.Headers.Add("Idempotency-Key", key);
        return await partner.Client.SendAsync(request, cancellationToken);

        void AddPdf(string category)
        {
            var part = new ByteArrayContent(Pdf);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(part, category, $"{category}.pdf");
        }
    }
}
