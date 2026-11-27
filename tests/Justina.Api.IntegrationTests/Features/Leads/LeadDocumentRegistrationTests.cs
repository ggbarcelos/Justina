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

    private static async Task<HttpResponseMessage> RegisterAsync(
        PartnerApiTestAccount partner, string key, bool includeContract, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(new
        {
            name = "Pessoa de teste", contact = "(11) 5555-0100", email = "lead@example.test", reason = "Análise contratual",
            partyKind = "individual", taxIdentifier = "52998224725", temperature = "warm", source = "referral"
        })), "lead");
        if (includeContract)
            AddPdf("contract");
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
