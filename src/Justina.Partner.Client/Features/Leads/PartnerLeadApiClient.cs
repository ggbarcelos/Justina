using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace Justina.Partner.Client.Features.Leads;

internal sealed class PartnerLeadApiClient(HttpClient http)
{
    private const string Api = "api/v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<PartnerLeadApiResult<PartnerAttendancePage>> ListAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{Api}/attendances?page={page}&pageSize={pageSize}");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<PartnerAttendancePage>(JsonOptions, cancellationToken).ConfigureAwait(false) : null;
        return new(response.StatusCode, body, new Dictionary<string, string[]>());
    }

    public async Task<PartnerLeadApiResult<PartnerAttendanceDetail>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{Api}/attendances/{id:D}");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<PartnerAttendanceDetail>(JsonOptions, cancellationToken).ConfigureAwait(false) : null;
        return new(response.StatusCode, body, new Dictionary<string, string[]>());
    }

    public async Task<PartnerLeadApiResult<PartnerLeadCreated>> CreateAsync(
        PartnerLeadRequest payload,
        IReadOnlyList<IBrowserFile> contracts,
        IReadOnlyList<IBrowserFile> statements,
        IReadOnlyList<IBrowserFile> other,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var csrf = await GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = CreateRequest(HttpMethod.Post, $"{Api}/leads");
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(JsonSerializer.Serialize(payload, JsonOptions)), "lead");
        foreach (var contract in contracts)
            AddFile(contract, "contract", PartnerLeadPage.MaximumBankContractBytes);
        foreach (var file in statements) AddFile(file, "statement", PartnerLeadPage.MaximumPdfBytes);
        foreach (var file in other) AddFile(file, "other", PartnerLeadPage.MaximumPdfBytes);
        request.Content = content;
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);

        void AddFile(IBrowserFile file, string field, long maximum)
        {
            var part = new StreamContent(file.OpenReadStream(maximum, cancellationToken));
            part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            content.Add(part, field, file.Name);
        }
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<PartnerLeadCreated>(JsonOptions, cancellationToken).ConfigureAwait(false)
            : null;
        return new PartnerLeadApiResult<PartnerLeadCreated>(response.StatusCode, body,
            response.IsSuccessStatusCode ? new Dictionary<string, string[]>() : await ReadErrorsAsync(response, cancellationToken).ConfigureAwait(false));
    }

    public async Task<PartnerLeadApiResult<PartnerLeadActionResult>> UpdateAsync(Guid attendanceId, PartnerLeadEditRequest payload, CancellationToken cancellationToken)
    {
        var csrf = await GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = CreateRequest(HttpMethod.Put, $"{Api}/attendances/{attendanceId:D}/lead");
        request.Content = JsonContent.Create(payload, options: JsonOptions);
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<PartnerLeadActionResult>(JsonOptions, cancellationToken).ConfigureAwait(false) : null;
        return new(response.StatusCode, body, response.IsSuccessStatusCode ? new Dictionary<string, string[]>() : await ReadErrorsAsync(response, cancellationToken).ConfigureAwait(false));
    }

    public async Task<PublishedContractReview?> GetPublishedReviewAsync(Guid attendanceId, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{Api}/attendances/{attendanceId:D}/published-contract-review");
        using var response = await http.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<PublishedContractReview>(JsonOptions, cancellationToken)
            : null;
    }

    public async Task<IReadOnlyList<PartnerDocument>?> ListDocumentsAsync(Guid attendanceId, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{Api}/attendances/{attendanceId:D}/documents");
        using var response = await http.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<PartnerDocument[]>(JsonOptions, cancellationToken)
            : null;
    }

    public async Task<PartnerLeadApiResult<PartnerLeadDocumentUploaded>> UploadInitialPdfAsync(
        Guid attendanceId,
        IBrowserFile file,
        string idempotencyKey,
        bool isBankContract,
        CancellationToken cancellationToken)
    {
        var csrf = await GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
        using var content = new MultipartFormDataContent();
        var maximum = isBankContract ? PartnerLeadPage.MaximumBankContractBytes : PartnerLeadPage.MaximumPdfBytes;
        await using var fileStream = file.OpenReadStream(maximum, cancellationToken);
        using var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        content.Add(streamContent, "file", file.Name);
        if (isBankContract)
            content.Add(new StringContent("bank_contract"), "kind");

        using var request = CreateRequest(HttpMethod.Post, $"{Api}/attendances/{attendanceId:D}/documents");
        request.Content = content;
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<PartnerLeadDocumentUploaded>(JsonOptions, cancellationToken).ConfigureAwait(false)
            : null;
        return new PartnerLeadApiResult<PartnerLeadDocumentUploaded>(response.StatusCode, body,
            response.IsSuccessStatusCode ? new Dictionary<string, string[]>() : await ReadErrorsAsync(response, cancellationToken).ConfigureAwait(false));
    }

    private async Task<string> GetCsrfTokenAsync(CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{Api}/auth/csrf");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException("The security token could not be loaded.");
        }

        var csrf = await response.Content.ReadFromJsonAsync<CsrfResponse>(JsonOptions, cancellationToken).ConfigureAwait(false);
        return !string.IsNullOrWhiteSpace(csrf?.Token)
            ? csrf.Token
            : throw new HttpRequestException("The security token was not returned.");
    }

    private static async Task<Dictionary<string, string[]>> ReadErrorsAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (document.RootElement.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Object)
            {
                return errors.EnumerateObject().ToDictionary(
                    item => item.Name,
                    item => item.Value.ValueKind == JsonValueKind.Array
                        ? item.Value.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                            .Select(value => value.GetString() ?? string.Empty).ToArray()
                        : Array.Empty<string>(),
                    StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
            // A status without a validation problem is shown as a general error by the page.
        }

        return new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        request.SetBrowserRequestMode(BrowserRequestMode.SameOrigin);
        request.SetBrowserRequestCredentials(BrowserRequestCredentials.SameOrigin);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        return request;
    }

    private sealed record CsrfResponse(string Token);
}

internal sealed record PartnerLeadRequest(string Name, string Contact, string Email, string Reason, string Source, string PartyKind, string TaxIdentifier, string? LegalName, string Temperature);
internal sealed record PartnerLeadCreated(Guid AttendanceId, string Status, string Stage, Guid? AssignedTo, long Version);
internal sealed record PartnerLeadDocumentUploaded(Guid DocumentId, Guid AttendanceId, DateTimeOffset UploadedAt, string State);
internal sealed record PartnerLeadApiResult<T>(HttpStatusCode StatusCode, T? Value, IReadOnlyDictionary<string, string[]> Errors)
{
    public bool IsSuccess => (int)StatusCode is >= 200 and < 300;
}

internal sealed record PartnerAttendancePage(IReadOnlyList<PartnerAttendanceItem> Items, int Page, int PageSize, int TotalCount);
internal sealed record PartnerAttendanceItem(Guid Id, string Stage, string Status, string Temperature);
internal sealed record PartnerAttendanceDetail(Guid Id, string Stage, string Status, string Temperature, string NextAction, DateTimeOffset? NextActionAt, DateTimeOffset? CreatedAt, long Version, string MeetingRequestStatus, DateTimeOffset? MeetingRequestedAt, DateTimeOffset? MeetingScheduledAt, string? MeetingTimeZoneId, string? MeetingUrl, PartnerAttendanceLead Lead, bool IsDeleted, string DiagnosisStatus = "awaiting_contract");
internal sealed record PartnerAttendanceLead(string Name, string Contact, string Email, string Reason, string Source, string PartyKind, string? TaxIdentifier, string? LegalName, DateTimeOffset CreatedAt);
internal sealed record PartnerLeadEditRequest(string Name, string Contact, string Email, string Reason, string Source, long ExpectedVersion);
internal sealed record PartnerLeadActionResult(Guid AttendanceId, long Version);

internal sealed record PartnerDocument(Guid DocumentId, string Category, bool IsBankContract, DateTimeOffset UploadedAt);

internal sealed record PublishedContractReview(DateTimeOffset CompletedAt, IReadOnlyList<PublishedContractField> Fields, bool HasPending = false,
    Dictionary<string, string>? Opinion = null, PublishedContractReview[]? Others = null);
internal sealed record PublishedContractField(string Key, string Value);
