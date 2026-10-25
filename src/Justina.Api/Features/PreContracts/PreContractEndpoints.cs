using Justina.Api.Infrastructure.Http;
using Microsoft.AspNetCore.Mvc;

namespace Justina.Api.Features.PreContracts;

public static class PreContractEndpoints
{
    public static IEndpointRouteBuilder MapPreContractEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiDefaults.ApiV1Prefix).WithTags("Pre-contracts");

        group.MapGet("/attendances/{attendanceId:guid}/pre-contract/{version:int}", async (
                Guid attendanceId,
                int version,
                HttpContext context,
                [FromServices] PreContractReviewQueryHandler handler,
                CancellationToken cancellationToken) =>
                await handler.GetReviewAsync(context, attendanceId, version, cancellationToken).ConfigureAwait(false))
            .RequireAuthorization();

        group.MapPost("/attendances/{attendanceId:guid}/pre-contract", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] ResumePreContractRequest request,
                [FromServices] GeneratePreContractHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ResumeAsync(context, attendanceId, request, cancellationToken).ConfigureAwait(false))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        return endpoints;
    }
}
