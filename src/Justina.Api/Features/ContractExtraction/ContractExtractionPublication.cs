using Justina.Api.Features.OpenRouter;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.ContractExtraction;

/// <summary>Publishes a validated result and its AI usage as one database transaction.</summary>
public static class ContractExtractionPublication
{
    public static async Task<bool> PublishAiAsync(JustinaDbContext db, Guid documentId, int attempt,
        DateTimeOffset now, string result, string bacenJson, decimal? cost, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.ContractExtractions.Where(row => row.DocumentId == documentId &&
                row.Status == ContractExtractionEntity.Processing && row.Attempt == attempt && row.LeaseUntil > now)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ContractExtractionEntity.Ready)
                .SetProperty(row => row.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(row => row.ResultJson, result)
                .SetProperty(row => row.BacenReferenceJson, bacenJson)
                .SetProperty(row => row.FailureCode, (string?)null), ct);
        if (updated != 1) return false;

        var usageUpdated = await db.Set<AiUsage>().Where(row => row.Id == documentId && row.Status == "pending")
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.CostUsd, cost)
                .SetProperty(row => row.Status, "completed"), ct);
        if (usageUpdated != 1) throw new InvalidOperationException("The pending AI usage record is unavailable.");
        await transaction.CommitAsync(ct);
        return true;
    }
}
