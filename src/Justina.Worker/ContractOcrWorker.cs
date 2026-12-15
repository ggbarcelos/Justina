using System.Text.Json;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Justina.Api.Features.Access;
using Justina.Api.Features.OpenRouter;
using Justina.AdminCore.Administration;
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
                    scope.ServiceProvider.GetRequiredService<JustinaPartnerAccessAuthorizationPolicy>(),
                    scope.ServiceProvider.GetRequiredService<OpenRouterContractClient>(),
                    scope.ServiceProvider.GetRequiredService<BacenRateClient>(),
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
        JustinaDbContext db, IPrivateStorageClient storage, IConfiguration configuration,
        JustinaPartnerAccessAuthorizationPolicy permissions, OpenRouterContractClient ai, BacenRateClient bacen, CancellationToken stoppingToken)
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
                row.Document.Category, row.DocumentId, row.Attempt, row.Document.AttendanceId, row.Document.BucketName,
                row.Document.ObjectKey, row.Document.SizeBytes, row.Document.Sha256Checksum, row.Document.UploadedByUserId
            })
            .FirstOrDefaultAsync(stoppingToken);
        if (job is null) return;

        var attempt = job.Attempt + 1;
        var acquired = await eligible.Where(row => row.DocumentId == job.DocumentId && row.Attempt == job.Attempt)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, ContractExtractionEntity.Processing)
                .SetProperty(row => row.Attempt, attempt)
                .SetProperty(row => row.BacenReferenceJson, (string?)null)
                .SetProperty(row => row.LeaseUntil, now.AddMinutes(10)), stoppingToken);
        if (acquired != 1) return;

        string? failure = null;
        string? result = null;
        var aiAttempted = false;
        var aiSucceeded = false;
        decimal? aiCost = null;
        ContractFields? localAfterAiFailure = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        var bacenTask = bacen.GetLatestAsync(stoppingToken);
        try
        {
            if (!await db.Attendances.AnyAsync(row => row.Id == job.AttendanceId && !row.IsDeleted, deadline.Token))
                throw new ContractOcrException("attendance_unavailable");
            if (!string.Equals(job.BucketName, configuration["Storage:DocumentsBucket"]?.Trim(), StringComparison.Ordinal))
                throw new ContractOcrException("storage_bucket_unavailable");

            await using var download = await storage.DownloadAsync(job.ObjectKey, deadline.Token);
            var ocr = await LocalContractOcr.ReadAsync(
                download.Content, job.SizeBytes, job.Sha256Checksum, DateOnly.FromDateTime(now.Date), deadline.Token);
            var locallyAttributed = ContractExtractionAttribution.Apply(ocr.Fields, ocr.Pages);
            var grant = new PermissionGrant(JustinaAdministrationCatalog.ModuleKeys.Ai,
                JustinaAdministrationCatalog.ResourceKeys.Document, JustinaAdministrationCatalog.ActionKeys.ExtractDocument);
            var partnerMatches = await (from user in db.AdminUsers
                join contact in db.PartnerContacts on user.PartnerContactId equals (Guid?)contact.Id
                join attendance in db.Attendances on contact.PartnerId equals attendance.PartnerId
                where user.Id == job.UploadedByUserId && attendance.Id == job.AttendanceId && !attendance.IsDeleted
                select user.Id).AnyAsync(deadline.Token);
            var internalUploader = !partnerMatches && await db.AdminUsers.AsNoTracking()
                .AnyAsync(user => user.Id == job.UploadedByUserId &&
                    user.Audience == AdministrativeAudiences.Internal && user.State == "active", deadline.Token);
            if (job.Category == "statement" || internalUploader)
            {
                result = JsonSerializer.Serialize(locallyAttributed);
            }
            else
            {
                if (!partnerMatches || !await permissions.IsAllowedAsync(job.UploadedByUserId, grant, deadline.Token))
                    throw new ContractOcrException("ai_not_authorized");
                const string activity = "extracao-dados-bancarios";
                var settings = await db.Set<AiPrompt>().AsNoTracking().SingleOrDefaultAsync(x => x.Activity == activity, deadline.Token);
                var key = configuration["OpenRouter:ApiKey"];
                if (settings is null || string.IsNullOrWhiteSpace(key))
                    throw new ContractOcrException("ai_not_configured");
                // The document ID is the idempotency key: a lost response is never sent again automatically.
                if (await db.Set<AiUsage>().AnyAsync(x => x.Id == job.DocumentId, deadline.Token))
                    throw new ContractOcrException("ai_already_attempted");
                var usage = new AiUsage(job.DocumentId, activity, settings.Model, clock.GetUtcNow(), null, "pending");
                db.Add(usage);
                await db.SaveChangesAsync(deadline.Token);
                aiAttempted = true;
                AiContractResult? response = null;
                try
                {
                    if (!await db.Attendances.AnyAsync(row => row.Id == job.AttendanceId && !row.IsDeleted &&
                            db.PartnerContacts.Any(contact => contact.PartnerId == row.PartnerId &&
                                db.AdminUsers.Any(user => user.Id == job.UploadedByUserId &&
                                    user.PartnerContactId == contact.Id)), deadline.Token) ||
                        !await permissions.IsAllowedAsync(job.UploadedByUserId, grant, deadline.Token))
                        throw new ContractOcrException("ai_not_authorized");
                    localAfterAiFailure = locallyAttributed;
                    response = await ai.ExtractAsync(key, settings.Model, settings.Prompt, ocr.Pages, deadline.Token);
                }
                finally
                {
                    if (response?.Fields is null)
                    {
                        using var recordDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        db.Entry(usage).CurrentValues.SetValues(usage with { CostUsd = response?.CostUsd, Status = "failed" });
                        await db.SaveChangesAsync(recordDeadline.Token);
                    }
                }
                if (response.Fields is null)
                {
                    logger.LogWarning("Contract AI response failed for document {DocumentId}: category {FailureCode}, finish reason {FinishReason}.",
                        job.DocumentId, response.FailureCode, response.FinishReason);
                    throw new ContractOcrException(response.FailureCode ?? "ai_invalid_response");
                }
                var merge = AiEvidenceValidator.MergeWithDiagnostics(ocr.Fields, ocr.Pages, response.Fields, response.Pending);
                var proposedFieldCount = response.Fields.Where(field => ContractFieldExtractor.IsExtractionField(field.Key))
                    .Select(field => field.Key).Distinct(StringComparer.Ordinal).Count();
                result = JsonSerializer.Serialize(ContractExtractionAttribution.Apply(merge.Fields, ocr.Pages,
                    merge.AcceptedAiFields, proposedFieldCount, ocr.Fields.Extracted));
                aiSucceeded = true;
                aiCost = response.CostUsd;
            }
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
            exception is InvalidDataException or JsonException or NotSupportedException)
        {
            failure = "ai_invalid_response";
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested &&
            exception is IOException or HttpRequestException)
        {
            failure = aiAttempted ? "ai_unavailable" : "document_unavailable";
        }

        if (!aiSucceeded && result is null && localAfterAiFailure is { Extracted.Length: > 0 })
        {
            result = JsonSerializer.Serialize(localAfterAiFailure with { AiUnavailable = true });
            failure = null;
        }

        var bacenResult = await bacenTask;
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
        var bacenJson = JsonSerializer.Serialize(bacenResult);
        if (aiSucceeded && result is not null)
        {
            if (!await ContractExtractionPublication.PublishAiAsync(db, job.DocumentId, attempt, clock.GetUtcNow(),
                    result, bacenJson, aiCost, stoppingToken))
                logger.LogWarning("Contract extraction publication skipped for document {DocumentId}: lease no longer owned.", job.DocumentId);
            return;
        }
        await owned.ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Status, status)
            .SetProperty(row => row.LeaseUntil, (DateTimeOffset?)null)
            .SetProperty(row => row.ResultJson, result)
            .SetProperty(row => row.BacenReferenceJson, bacenJson)
            .SetProperty(row => row.FailureCode, failure), stoppingToken);
    }
}
