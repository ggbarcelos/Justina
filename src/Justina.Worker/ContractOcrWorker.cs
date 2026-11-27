using System.Text.Json;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Justina.Worker;

internal sealed class ContractOcrWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ContractOcrWorker> logger)
    : BackgroundService
{
    private const int MaximumAttempts = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await ProcessNextAsync(
                    scope.ServiceProvider.GetRequiredService<JustinaDbContext>(),
                    scope.ServiceProvider.GetRequiredService<IPrivateStorageClient>(),
                    scope.ServiceProvider.GetRequiredService<IConfiguration>(),
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                logger.LogWarning("Contract extraction worker iteration failed.");
            }
        }
    }

    private async Task ProcessNextAsync(
        JustinaDbContext db, IPrivateStorageClient storage, IConfiguration configuration, CancellationToken stoppingToken)
    {
        var now = clock.GetUtcNow();
        var expired = db.ContractExtractions.Where(row =>
            row.Status == ContractExtractionEntity.Processing && row.LeaseUntil <= now);
        await expired.Where(row => row.Attempt >= MaximumAttempts)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, ContractExtractionEntity.Failed)
                .SetProperty(row => row.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(row => row.FailureCode, "attempts_exhausted"), stoppingToken);

        var eligible = db.ContractExtractions.Where(row => row.Status == ContractExtractionEntity.Pending ||
            (row.Status == ContractExtractionEntity.Processing && row.LeaseUntil <= now && row.Attempt < MaximumAttempts));
        var job = await eligible.AsNoTracking()
            .OrderBy(row => row.Document.UploadedAt).ThenBy(row => row.DocumentId)
            .Select(row => new
            {
                row.DocumentId, row.Attempt, row.Document.AttendanceId, row.Document.BucketName,
                row.Document.ObjectKey, row.Document.SizeBytes, row.Document.Sha256Checksum
            })
            .FirstOrDefaultAsync(stoppingToken);
        if (job is null) return;

        var attempt = job.Attempt + 1;
        var acquired = await eligible.Where(row => row.DocumentId == job.DocumentId && row.Attempt == job.Attempt)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, ContractExtractionEntity.Processing)
                .SetProperty(row => row.Attempt, attempt)
                .SetProperty(row => row.LeaseUntil, now.AddMinutes(10)), stoppingToken);
        if (acquired != 1) return;

        string? failure = null;
        string? result = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        try
        {
            if (!await db.Attendances.AnyAsync(row => row.Id == job.AttendanceId && !row.IsDeleted, deadline.Token))
                throw new ContractOcrException("attendance_unavailable");
            if (!string.Equals(job.BucketName, configuration["Storage:DocumentsBucket"]?.Trim(), StringComparison.Ordinal))
                throw new ContractOcrException("storage_bucket_unavailable");

            await using var download = await storage.DownloadAsync(job.ObjectKey, deadline.Token);
            result = JsonSerializer.Serialize(await LocalContractOcr.ReadAsync(
                download.Content, job.SizeBytes, job.Sha256Checksum, DateOnly.FromDateTime(now.Date), deadline.Token));
        }
        catch (ContractOcrException exception)
        {
            failure = exception.Code;
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            failure = "processing_timeout";
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested &&
            exception is IOException or HttpRequestException)
        {
            failure = "document_unavailable";
        }

        var owned = db.ContractExtractions.Where(row => row.DocumentId == job.DocumentId &&
            row.Status == ContractExtractionEntity.Processing && row.Attempt == attempt &&
            row.LeaseUntil > clock.GetUtcNow());
        if (failure == "document_unavailable" && attempt < MaximumAttempts)
        {
            await owned.ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseUntil,
                clock.GetUtcNow().AddSeconds(30)), stoppingToken);
            return;
        }

        var status = result is null ? ContractExtractionEntity.Failed : ContractExtractionEntity.Ready;
        await owned.ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Status, status)
            .SetProperty(row => row.LeaseUntil, (DateTimeOffset?)null)
            .SetProperty(row => row.ResultJson, result)
            .SetProperty(row => row.FailureCode, failure), stoppingToken);
    }
}
