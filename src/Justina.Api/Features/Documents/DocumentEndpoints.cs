using Justina.Api.Features.Access;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.Features.Documents;

public static class DocumentEndpoints
{
    private const string StorageHttpClientName = "Justina.PrivateStorage";

    public static IServiceCollection AddDocumentFeature(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<InitialDocumentHandler>();
        services.AddScoped<ContractReviewHandler>();
        services.AddScoped<SuggestContractReviewField>();
        services.AddScoped<DocumentObjectCleanupHandler>();

        var baseUrl = configuration["Storage:BaseUrl"];
        var serviceKey = configuration["Storage:ServiceKey"];
        var bucket = configuration["Storage:DocumentsBucket"];
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var storageUrl)
            && (storageUrl.Scheme == Uri.UriSchemeHttp || storageUrl.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(serviceKey)
            && !string.IsNullOrWhiteSpace(bucket))
        {
            services.AddHttpClient(StorageHttpClientName);
            services.TryAddScoped<IPrivateStorageClient>(serviceProvider => new PrivateStorageClient(
                serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(StorageHttpClientName),
                storageUrl,
                serviceKey,
                bucket));
        }
        else
        {
            services.TryAddScoped<IPrivateStorageClient, UnavailablePrivateStorageClient>();
        }

        return services;
    }

    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiDefaults.ApiV1Prefix).WithTags("Documents");

        group.MapPost("/attendances/{attendanceId:guid}/documents", async (
                Guid attendanceId,
                HttpContext context,
                [FromServices] InitialDocumentHandler handler,
                CancellationToken cancellationToken) =>
                await handler.UploadAsync(context, attendanceId, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapGet("/attendances/{attendanceId:guid}/contracts.xlsx",
            (Guid attendanceId, HttpContext context, [FromServices] InitialDocumentHandler handler, CancellationToken ct) =>
                handler.ExportContractsAsync(context, attendanceId, ct))
            .RequireAuthorization();

        group.MapPost("/attendances/{attendanceId:guid}/contracts.xlsx",
            (Guid attendanceId, HttpContext context, [FromServices] InitialDocumentHandler handler, CancellationToken ct) =>
                handler.ExportContractsAsync(context, attendanceId, ct))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapGet("/attendances/{attendanceId:guid}/documents", async (
                Guid attendanceId,
                HttpContext context,
                [FromServices] InitialDocumentHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ListAsync(context, attendanceId, cancellationToken))
            .RequireAuthorization();

        group.MapGet("/attendances/{attendanceId:guid}/documents/{documentId:guid}/content", async (
                Guid attendanceId,
                Guid documentId,
                HttpContext context,
                [FromServices] InitialDocumentHandler handler,
                CancellationToken cancellationToken) =>
                await handler.DownloadAsync(context, attendanceId, documentId, cancellationToken))
            .RequireAuthorization();

        group.MapGet("/attendances/{attendanceId:guid}/documents/{documentId:guid}/contract-extraction", async (
                Guid attendanceId,
                Guid documentId,
                HttpContext context,
                [FromServices] InitialDocumentHandler handler,
                CancellationToken cancellationToken) =>
                await handler.GetContractExtractionAsync(context, attendanceId, documentId, cancellationToken))
            .RequireAuthorization();

        group.MapPost("/attendances/{attendanceId:guid}/documents/{documentId:guid}/contract-extraction/retry", async (
                Guid attendanceId, Guid documentId, HttpContext context,
                [FromServices] InitialDocumentHandler handler, CancellationToken cancellationToken) =>
                await handler.RetryContractExtractionAsync(context, attendanceId, documentId, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPut("/attendances/{attendanceId:guid}/documents/{documentId:guid}/contract-extraction/review", async (
                Guid attendanceId,
                Guid documentId,
                HttpContext context,
                [FromBody] SaveContractReviewFieldRequest request,
                [FromServices] ContractReviewHandler handler,
                CancellationToken cancellationToken) =>
                await handler.SaveFieldAsync(context, attendanceId, documentId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/attendances/{attendanceId:guid}/documents/{documentId:guid}/contract-extraction/review/suggestion", async (
                Guid attendanceId, Guid documentId, HttpContext context,
                [FromBody] SuggestContractReviewFieldRequest request,
                [FromServices] SuggestContractReviewField handler,
                CancellationToken cancellationToken) =>
                await handler.ExecuteAsync(context, attendanceId, documentId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/attendances/{attendanceId:guid}/documents/{documentId:guid}/contract-extraction/review/complete",
            (Guid attendanceId, Guid documentId, HttpContext context, [FromBody] CompleteContractReviewRequest request,
                [FromServices] ContractReviewHandler handler, CancellationToken cancellationToken) =>
                handler.CompleteAsync(context, attendanceId, documentId, request.ExpectedRevision, request.ConfirmPending, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        AttendanceChecklistEndpoints.Map(group);
        return endpoints;
    }
}

internal sealed class UnavailablePrivateStorageClient : IPrivateStorageClient
{
    private static HttpRequestException NotConfigured() => new("Private document Storage is not configured.");

    public Task UploadAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default) =>
        Task.FromException(NotConfigured());

    public Task<PrivateStorageDownload> DownloadAsync(string objectKey, CancellationToken cancellationToken = default) =>
        Task.FromException<PrivateStorageDownload>(NotConfigured());

    public Task DeleteAsync(string objectKey, CancellationToken cancellationToken = default) =>
        Task.FromException(NotConfigured());
}
