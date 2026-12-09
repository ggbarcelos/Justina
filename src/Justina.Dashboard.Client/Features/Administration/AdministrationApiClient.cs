using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Justina.Dashboard.Client.Features.Administration;

/// <summary>
/// Dashboard-only adapter for the administration HTTP contracts. Shared UI components receive
/// display models and callbacks; they never issue requests or depend on this adapter.
/// </summary>
internal sealed class AdministrationApiClient(HttpClient http)
{
    private const string Api = "/api/v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public Task<AccessCatalogDto?> GetAccessCatalogAsync(Guid? partnerId = null, CancellationToken cancellationToken = default)
    {
        var query = partnerId is null ? string.Empty : $"?partnerId={Uri.EscapeDataString(partnerId.Value.ToString())}";
        return GetAsync<AccessCatalogDto>($"{Api}/access/catalog{query}", cancellationToken);
    }

    public Task<PagedResponseDto<InternalUserDto>?> GetInternalUsersAsync(int page, CancellationToken cancellationToken = default) =>
        GetAsync<PagedResponseDto<InternalUserDto>>($"{Api}/users?page={page}&pageSize=50", cancellationToken);

    public Task<InternalUserDto?> CreateInternalUserAsync(string name, string email, string[] profiles, CancellationToken cancellationToken = default, string? level = null) =>
        SendJsonAsync<object, InternalUserDto>(HttpMethod.Post, $"{Api}/users", new { name, email, profiles, level }, cancellationToken);

    public Task<AdministrativeAccessDto?> GetAdministrativeAccessAsync() =>
        GetAsync<AdministrativeAccessDto>($"{Api}/users/administrative-access", default);

    public Task<JsonElement> SetAdministrativeAccessAsync(Guid id, long expectedRevision, string level) =>
        SendJsonAsync<object, JsonElement>(HttpMethod.Put, $"{Api}/users/{id:D}/administrative-access", new { expectedRevision, level }, default);

    public Task<InternalUserDto?> PatchInternalUserAsync(Guid id, long expectedRevision, string? name, string? state, CancellationToken cancellationToken = default) =>
        SendJsonAsync<object, InternalUserDto>(HttpMethod.Patch, $"{Api}/users/{id:D}", new { expectedRevision, name, state }, cancellationToken);

    public Task<InternalUserProfilesDto?> SetInternalUserProfilesAsync(Guid id, long expectedRevision, string[] profiles, CancellationToken cancellationToken = default) =>
        SendJsonAsync<object, InternalUserProfilesDto>(HttpMethod.Put, $"{Api}/users/{id:D}/profiles", new { expectedRevision, profiles }, cancellationToken);

    public Task<InternalActivationDto?> ResendInternalActivationAsync(Guid id, long expectedRevision, CancellationToken cancellationToken = default) =>
        SendJsonAsync<object, InternalActivationDto>(HttpMethod.Post, $"{Api}/users/{id:D}/activation", new { expectedRevision }, cancellationToken);

    public Task<PartnerDto?> CreatePartnerAsync(CreatePartnerRequestDto request, CancellationToken cancellationToken = default) =>
        SendJsonAsync<CreatePartnerRequestDto, PartnerDto>(HttpMethod.Post, $"{Api}/partners", request, cancellationToken);

    public async Task<IReadOnlyList<PartnerDto>?> GetPartnersAsync(CancellationToken cancellationToken = default)
    {
        var page = await GetAsync<PagedResponseDto<PartnerDto>>($"{Api}/partners?page=1&pageSize=100", cancellationToken)
            .ConfigureAwait(false);
        return page?.Items;
    }

    public async Task<IReadOnlyList<ContactDto>?> GetContactsAsync(Guid partnerId, CancellationToken cancellationToken = default)
    {
        var page = await GetAsync<PagedResponseDto<ContactDto>>(
            $"{Api}/partners/{partnerId:D}/contacts?page=1&pageSize=100",
            cancellationToken).ConfigureAwait(false);
        return page?.Items;
    }

    public Task<PartnerDto?> PatchPartnerAsync(Guid partnerId, PatchPartnerRequestDto request, CancellationToken cancellationToken = default) =>
        SendJsonAsync<PatchPartnerRequestDto, PartnerDto>(HttpMethod.Patch, $"{Api}/partners/{partnerId:D}", request, cancellationToken);

    public Task<ContactDto?> PatchContactAsync(Guid partnerId, Guid contactId, PatchContactRequestDto request, CancellationToken cancellationToken = default) =>
        SendJsonAsync<PatchContactRequestDto, ContactDto>(
            HttpMethod.Patch,
            $"{Api}/partners/{partnerId:D}/contacts/{contactId:D}",
            request,
            cancellationToken);

    public Task<ContactPreviewDto?> PreviewContactAsync(
        Guid partnerId,
        PreviewContactRequestDto request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<PreviewContactRequestDto, ContactPreviewDto>(
            HttpMethod.Post,
            $"{Api}/partners/{partnerId:D}/contacts/preview",
            request,
            cancellationToken);

    public Task<ContactDto?> CreateContactAsync(
        Guid partnerId,
        CreateContactRequestDto request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<CreateContactRequestDto, ContactDto>(
            HttpMethod.Post,
            $"{Api}/partners/{partnerId:D}/contacts",
            request,
            cancellationToken);

    public Task<IReadOnlyList<TemplateDto>?> GetTemplatesAsync(string route, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<TemplateDto>>($"{Api}/{route}", cancellationToken);

    public Task<IReadOnlyList<TemplateVersionDto>?> GetTemplateVersionsAsync(
        string route,
        Guid templateId,
        CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<TemplateVersionDto>>($"{Api}/{route}/{templateId:D}/versions", cancellationToken);

    public Task<TemplateDto?> CreateTemplateAsync(
        string route,
        CreateTemplateRequestDto request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<CreateTemplateRequestDto, TemplateDto>(HttpMethod.Post, $"{Api}/{route}", request, cancellationToken);

    public Task<TemplateVersionDto?> CreateTemplateVersionAsync(
        string route,
        Guid templateId,
        CreateTemplateVersionRequestDto request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<CreateTemplateVersionRequestDto, TemplateVersionDto>(
            HttpMethod.Post,
            $"{Api}/{route}/{templateId:D}/versions",
            request,
            cancellationToken);

    public Task<TemplateVersionDto?> ApproveTemplateVersionAsync(
        string route,
        Guid templateId,
        int version,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<object, TemplateVersionDto>(
            HttpMethod.Post,
            $"{Api}/{route}/{templateId:D}/versions/{version}/approval",
            new { },
            cancellationToken);

    public Task<TemplateDto?> PatchTemplateAsync(
        string route,
        Guid templateId,
        PatchTemplateRequestDto request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<PatchTemplateRequestDto, TemplateDto>(
            HttpMethod.Patch,
            $"{Api}/{route}/{templateId:D}",
            request,
            cancellationToken);

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private async Task<TResponse?> SendJsonAsync<TRequest, TResponse>(
        HttpMethod method,
        string path,
        TRequest body,
        CancellationToken cancellationToken)
    {
        var token = await GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body, options: JsonOptions)
        };
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", token);
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return default;
        }

        return await response.Content.ReadFromJsonAsync<TResponse>(JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetCsrfTokenAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Api}/auth/csrf");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        var csrf = await response.Content.ReadFromJsonAsync<CsrfTokenDto>(JsonOptions, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(csrf?.Token))
        {
            throw new AdministrationApiException(0, "The security token could not be loaded.", Array.Empty<string>());
        }

        return csrf!.Token;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var errors = new List<string>();
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Your session has ended. Sign in again to continue.",
            HttpStatusCode.Forbidden => "This account cannot manage administration settings.",
            HttpStatusCode.Conflict => "The information changed on the server. Reload it and review before trying again.",
            _ => "The request could not be completed. Review the fields and try again."
        };

        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (document.RootElement.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(title.GetString()))
            {
                message = title.GetString()!;
            }

            if (document.RootElement.TryGetProperty("errors", out var fieldErrors) && fieldErrors.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in fieldErrors.EnumerateObject())
                {
                    if (field.Value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var item in field.Value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        {
                            errors.Add($"{field.Name}: {item.GetString()}");
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Keep the status-specific message when the host returns a non-JSON failure.
        }

        throw new AdministrationApiException((int)response.StatusCode, message, errors.AsReadOnly());
    }
}

internal sealed class AdministrationApiException(int statusCode, string message, IReadOnlyList<string> validationErrors)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public IReadOnlyList<string> ValidationErrors { get; } = validationErrors;
}

internal sealed record CsrfTokenDto(string Token);
internal sealed record PermissionGrantDto(string ModuleKey, string ResourceKey, string ActionKey);
internal sealed record PermissionAdjustmentDto(PermissionGrantDto Grant, bool IsGranted);
internal sealed record AccessSetupDto(Guid? AccessLevelId, int? Version, PermissionAdjustmentDto[] Adjustments, string[] VisibleMenus);
internal sealed record CreatePartnerRequestDto(
    string Kind,
    string Name,
    string? Cpf,
    string? Cnpj,
    PartnerAddressDto Address,
    PermissionGrantDto[] MaximumScope);
internal sealed record PatchPartnerRequestDto(
    long ExpectedRevision,
    string? Name,
    string? Cpf,
    string? Cnpj,
    PartnerAddressDto? Address,
    string? State,
    PermissionGrantDto[]? MaximumScope);
internal sealed record PartnerAddressDto(string Street, string City, string State);
internal sealed record CreateContactRequestDto(string Name, string Email, AccessSetupDto AccessSetup);
internal sealed record PreviewContactRequestDto(string Name, string Email, long ExpectedPartnerRevision, AccessSetupDto AccessSetup);
internal sealed record PatchContactRequestDto(
    long ExpectedRevision,
    long? ExpectedAssignmentRevision,
    string? Name,
    string? Email,
    string? State,
    AccessSetupDto? AccessSetup);
internal sealed record PagedResponseDto<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);
internal sealed record InternalUserDto(Guid Id, string Name, string Email, string State, long Revision, IReadOnlyList<string>? Profiles = null, bool IsAdministrator = false, bool IsSuperadmin = false, bool IsBootstrap = false);
internal sealed record AdministrativeAccessDto(bool CanManage);
internal sealed record InternalUserProfilesDto(Guid Id, IReadOnlyList<string> Profiles, long Revision);
internal sealed record InternalActivationDto(Guid Id, string State, long Revision);
internal sealed record PartnerDto(
    Guid Id,
    string Kind,
    string Name,
    string? Cpf,
    string? Cnpj,
    PartnerAddressDto Address,
    string State,
    IReadOnlyList<PermissionGrantDto> MaximumScope,
    long AccessRevision);
internal sealed record AccessCatalogDto(
    Guid? PartnerId,
    IReadOnlyList<AccessLevelDto> Levels,
    IReadOnlyList<CatalogModuleDto> Modules,
    IReadOnlyList<CatalogResourceDto> Resources,
    IReadOnlyList<AccessActionDto> Actions,
    IReadOnlyList<CatalogMenuDto> Menus);
internal sealed record AccessLevelDto(Guid Id, string Name, int Version, IReadOnlyList<PermissionGrantDto> Grants, IReadOnlyList<string> VisibleMenus);
internal sealed record CatalogModuleDto(string Key, string DisplayName);
internal sealed record CatalogResourceDto(string ModuleKey, string Key, string DisplayName);
internal sealed record AccessActionDto(PermissionGrantDto Grant, string DisplayName, bool IsEnabled, bool IsPartnerAssignable, bool IsWithinMaximumScope);
internal sealed record CatalogMenuDto(string Key, string DisplayName, bool IsEnabled);
internal sealed record ContactPreviewDto(string Name, string Email, EffectiveAccessDto EffectiveAccess);
internal sealed record ContactDto(Guid Id, Guid PartnerId, string Name, string Email, string State, long AccessRevision, EffectiveAccessDto EffectiveAccess);
internal sealed record EffectiveAccessDto(
    Guid? AccessLevelId,
    int? SelectedLevelVersion,
    long? AssignmentRevision,
    IReadOnlyList<PermissionGrantDto> Grants,
    IReadOnlyList<string> VisibleMenus,
    bool HasEffectiveGrants,
    bool CanActivate,
    bool CanAuthenticate,
    long PartnerAccessRevision,
    IReadOnlyList<PermissionGrantDto>? SnapshotGrants = null);
internal sealed record CreateTemplateRequestDto(string Name, string? Description);
internal sealed record CreateTemplateVersionRequestDto(string? Content, string? ArtifactReference, string Service, string Type, long ExpectedVersion);
internal sealed record PatchTemplateRequestDto(string? Name, string? Description, bool? Active, long? ExpectedVersion);
internal sealed record TemplateDto(Guid Id, string Name, string? Description, bool Active, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
internal sealed record TemplateVersionDto(
    Guid TemplateId,
    int Version,
    string Service,
    string Type,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt,
    long TemplateRevision,
    string? Content,
    string? ArtifactReference,
    Guid CreatedByUserId,
    Guid? ApprovedByUserId);
