using Justina.Api.Infrastructure.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace Justina.Api.Features.OfflineSummaries;

public sealed record OfflineSummaryItem(string LocalAlias, string Stage, string Status, int PendingCount);

public sealed record OfflineSummaryResponse(
    string PermissionsVersion,
    DateTimeOffset SyncedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<OfflineSummaryItem> Items);

public sealed record ClientPolicyResponse(string MinimumDashboardVersion, string MinimumPartnerVersion);

public static class OfflineSummaryEndpoints
{
    public static IEndpointRouteBuilder MapOfflineSummaryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiDefaults.ApiV1Prefix).WithTags("Offline summaries");
        group.MapGet("/offline-summaries", GetAsync).RequireAuthorization();
        group.MapGet("/client-policy", GetClientPolicy);
        return endpoints;
    }

    private static Task<IResult> GetAsync(
        HttpContext context,
        [FromServices] GetOfflineSummariesHandler handler,
        CancellationToken cancellationToken) =>
        handler.ExecuteAsync(context, cancellationToken);

    private static IResult GetClientPolicy(IConfiguration configuration) => Results.Ok(new ClientPolicyResponse(
        ClientVersionFilter.ReadMinimumVersion(configuration, "ClientPolicy:MinimumDashboardVersion"),
        ClientVersionFilter.ReadMinimumVersion(configuration, "ClientPolicy:MinimumPartnerVersion")));
}
