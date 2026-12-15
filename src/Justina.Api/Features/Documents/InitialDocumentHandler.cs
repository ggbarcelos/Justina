using System.Security.Cryptography;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Features.Leads;
using Justina.Api.Features.OpenRouter;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Justina.Api.Features.Documents;

public sealed record InitialDocumentResponse(
    Guid DocumentId,
    Guid AttendanceId,
    Guid? ItemId,
    DateTimeOffset UploadedAt,
    string ContentType,
    long SizeBytes,
    string State,
    bool IsBankContract = false,
    string Category = "other", bool ReviewCompleted = false,
    string? ContractNumber = null, bool WorkbookAvailable = false);

public sealed record ContractExtractionResponse(
    Guid DocumentId, string Status, string? FailureCode, ContractFields? Fields, ContractReviewView Review, bool CanEdit,
    BacenRateResult? BacenReference = null);

/// <summary>Handles private initial-PDF upload, metadata listing, and authorized streaming.</summary>
public sealed class InitialDocumentHandler(
    JustinaDbContext dbContext,
    JustinaAdministrationCatalog catalog,
    JustinaPartnerAccessAuthorizationPolicy partnerAccessPolicy,
    UserManager<AppIdentityUser> userManager,
    IPrivateStorageClient storageClient,
    DocumentObjectCleanupHandler cleanupHandler,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<InitialDocumentHandler> logger)
{
    private const long DefaultMaximumUploadBytes = 10 * 1024 * 1024;
    private const long DefaultMaximumBankContractBytes = 25 * 1024 * 1024;
    private const long MultipartEnvelopeBytes = 64 * 1024;
    private static readonly PermissionGrant DocumentUploadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Documents,
        JustinaAdministrationCatalog.ResourceKeys.Document,
        JustinaAdministrationCatalog.ActionKeys.UploadDocument);
    private static readonly PermissionGrant DocumentReadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Documents,
        JustinaAdministrationCatalog.ResourceKeys.Document,
        JustinaAdministrationCatalog.ActionKeys.ReadDocument);

    public async Task<IResult> UploadAsync(
        HttpContext context,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
        {
            return Results.Unauthorized();
        }

        if (actor.Audience == PublicAudience.Internal
            && !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (actor.Audience == PublicAudience.Partner
            && !await IsPartnerActionAllowedAsync(actor, DocumentUploadGrant, cancellationToken).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        var attendanceQuery = dbContext.Attendances.AsNoTracking().Where(item => item.Id == attendanceId
            && (actor.Audience != PublicAudience.Partner || !item.IsDeleted));
        if (actor.Audience == PublicAudience.Partner)
        {
            attendanceQuery = attendanceQuery.Where(item => item.PartnerId == actor.PartnerId);
        }

        var attendance = await attendanceQuery.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (attendance is null)
        {
            return Results.NotFound();
        }

        if (!TryGetStorageSettings(out var bucketName)
            || !TryGetMaximumUploadBytes("Storage:MaxDocumentUploadBytes", DefaultMaximumUploadBytes, out var documentMaximum)
            || !TryGetMaximumUploadBytes("Storage:MaxBankContractUploadBytes", DefaultMaximumBankContractBytes, out var contractMaximum))
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (!context.Request.HasFormContentType)
        {
            return InvalidField("file", "Upload a PDF using multipart/form-data.");
        }

        var maximumUploadBytes = Math.Max(documentMaximum, contractMaximum);
        if (context.Request.ContentLength is long requestLength
            && requestLength > maximumUploadBytes + MultipartEnvelopeBytes)
        {
            return InvalidField("file", "PDF exceeds the configured upload size limit.");
        }

        try
        {
            context.Features.Set<IFormFeature>(new FormFeature(
                context.Request,
                new FormOptions
                {
                    MultipartBodyLengthLimit = checked(maximumUploadBytes + MultipartEnvelopeBytes)
                }));
        }
        catch (OverflowException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return InvalidField("file", "Upload a valid multipart PDF file.");
        }
        catch (BadHttpRequestException)
        {
            return InvalidField("file", "Upload a valid multipart PDF file.");
        }

        var kind = form["kind"];
        var isBankContract = kind.Count == 1 && kind[0] == "bank_contract";
        if (kind.Count != 0 && !isBankContract)
            return InvalidField("kind", "The supported document kind is bank_contract.");
        if (isBankContract && attendance.IsDeleted)
            return Results.NotFound();

        Guid? checklistItemId = null;
        if (!string.IsNullOrWhiteSpace(form["itemId"]))
        {
            if (!Guid.TryParse(form["itemId"], out var id)) return InvalidField("itemId", "Invalid checklist item.");
            if (!await dbContext.Set<AttendanceChecklistItem>().AnyAsync(item => item.Id == id &&
                item.AttendanceChecklistId == attendanceId && (actor.Audience == PublicAudience.Internal ||
                item.AttendanceChecklist.SentAt != null), cancellationToken)) return Results.NotFound();
            checklistItemId = id;
        }

        var file = form.Files.GetFile("file");
        if (file is null || file.Length <= 0 || file.Length > (isBankContract ? contractMaximum : documentMaximum))
        {
            return InvalidField("file", "A non-empty PDF within the configured size limit is required.");
        }

        if (!string.Equals(file.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidField("file", "Only application/pdf uploads are accepted.");
        }

        if (!TryReadIdempotencyKey(context.Request, out var idempotencyKey))
        {
            return InvalidField("Idempotency-Key", "A single non-empty Idempotency-Key header is required.");
        }

        var idempotencyKeyHash = DocumentEntity.HashIdempotencyKey(idempotencyKey);
        await using var signatureStream = file.OpenReadStream();
        var signature = new byte[5];
        var signatureLength = await signatureStream.ReadAsync(signature.AsMemory(), cancellationToken).ConfigureAwait(false);
        if (signatureLength != signature.Length
            || !signature.AsSpan().SequenceEqual("%PDF-"u8))
        {
            return InvalidField("file", "The uploaded file does not have a PDF signature.");
        }

        await using var checksumStream = file.OpenReadStream();
        var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(checksumStream, cancellationToken).ConfigureAwait(false));
        var requestFingerprint = DocumentEntity.ComputeRequestFingerprint(
            attendanceId,
            "application/pdf",
            file.Length,
            checksum);
        if (checklistItemId.HasValue)
            requestFingerprint = DocumentEntity.HashIdempotencyKey($"{requestFingerprint}:{checklistItemId:N}");
        if (isBankContract)
            requestFingerprint = DocumentEntity.HashIdempotencyKey($"{requestFingerprint}:bank_contract");


        var existing = await dbContext.Documents.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UploadedByUserId == actor.AdminUserId
                && item.IdempotencyKeyHash == idempotencyKeyHash, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.AttendanceId != attendanceId)
            {
                return Results.Conflict(new { code = "idempotency_key_reused" });
            }

            return existing.RequestFingerprint == requestFingerprint
                ? Created(existing, isBankContract)
                : Results.Conflict(new { code = "idempotency_key_reused" });
        }

        var documentId = Guid.NewGuid();
        var objectKey = $"initial/{attendanceId:N}/{documentId:N}.pdf";
        var cleanupIntent = new DocumentObjectCleanupEntity(
            documentId,
            bucketName,
            objectKey,
            timeProvider.GetUtcNow());
        dbContext.DocumentObjectCleanupIntents.Add(cleanupIntent);
        try
        {
            // Commit a non-sensitive cleanup intent before any Storage side effect. A later
            // database outage cannot erase the worker's ability to find the possible object.
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsPersistenceFailure(exception, cancellationToken))
        {
            dbContext.ChangeTracker.Clear();
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            await using var uploadStream = file.OpenReadStream();
            await storageClient.UploadAsync(objectKey, uploadStream, "application/pdf", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsStorageFailure(exception, cancellationToken))
        {
            try
            {
                cleanupIntent.ScheduleImmediately(timeProvider.GetUtcNow(), "upload_failed");
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception persistenceException) when (IsPersistenceFailure(persistenceException, cancellationToken))
            {
                // The reserved intent is still durable and becomes eligible after its lease.
                logger.LogWarning(
                    "Private document cleanup could not be accelerated with category {FailureCategory}.",
                    "document_cleanup.schedule_unavailable");
            }

            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var uploadedAt = timeProvider.GetUtcNow();
        var document = new DocumentEntity(
            documentId,
            attendanceId,
            itemId: checklistItemId,
            actor.AdminUserId,
            uploadedAt,
            bucketName,
            objectKey,
            "application/pdf",
            file.Length,
            checksum,
            idempotencyKeyHash,
            requestFingerprint,
            isBankContract ? "bank_contract" : "other");
        dbContext.Documents.Add(document);
        if (isBankContract)
            dbContext.ContractExtractions.Add(new ContractExtractionEntity(documentId));
        cleanupIntent.MarkCompleted();

        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            // Serialize the metadata commit with deletion. A rejected upload retains its cleanup reservation.
            await dbContext.Database.ExecuteSqlAsync($"SELECT id FROM justina.attendances WHERE id = {attendanceId} FOR UPDATE", cancellationToken);
            if (!await dbContext.Attendances.AnyAsync(a => a.Id == attendanceId && !a.IsDeleted, cancellationToken))
                return Results.NotFound();
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (isBankContract && context.RequestServices.GetService<LeadCrmRealtimePublisher>() is { } realtime)
            {
                await realtime.PublishChangedAsync(cancellationToken);
                await realtime.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken);
            }
            return Created(document, isBankContract);
        }
        catch (Exception exception) when (IsPersistenceFailure(exception, cancellationToken))
        {
            return await ReconcileFailedMetadataWriteAsync(document, isBankContract, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private sealed record WorkbookRow(Guid DocumentId, string Category, string Status, string? ResultJson,
        ContractReviewRevision? Review)
    {
        public string? Number()
        {
            var correction = ContractReviewView.From(Review).Fields.FirstOrDefault(f => f.Key == "contract_number");
            if (correction is not null) return correction.Value;
            return ResultJson is null ? null : JsonSerializer.Deserialize<ContractFields>(ResultJson)?
                .Extracted.FirstOrDefault(f => f.Key == "contract_number")?.Value;
        }
    }

    private Task<List<WorkbookRow>> LoadWorkbookRowsAsync(Guid attendanceId, CancellationToken cancellationToken) =>
        dbContext.ContractExtractions.AsNoTracking()
            .Where(e => e.Document.AttendanceId == attendanceId && dbContext.Attendances.Any(a => a.Id == attendanceId && !a.IsDeleted))
            .OrderBy(e => e.Document.UploadedAt).ThenBy(e => e.DocumentId)
            .Select(e => new WorkbookRow(e.DocumentId, e.Document.Category, e.Status, e.ResultJson,
                dbContext.ContractReviewRevisions.Where(r => r.DocumentId == e.DocumentId)
                    .OrderByDescending(r => r.Completed).ThenBy(r => r.Completed ? r.Revision : -r.Revision).FirstOrDefault()))
            .ToListAsync(cancellationToken);

    private static string WorkbookPrefix(Guid attendanceId, List<WorkbookRow> rows)
    {
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            rows.Select(r => new { r.DocumentId, r.Status, Revision = r.Review?.Revision })));
        return $"consolidacoes/{attendanceId:N}/{Convert.ToHexString(fingerprint)}/";
    }

    private Task<DocumentObjectCleanupEntity?> FindWorkbookAsync(string bucket, string prefix, CancellationToken cancellationToken)
    {
        return dbContext.DocumentObjectCleanupIntents
            .Where(i => i.BucketName == bucket && i.ObjectKey.StartsWith(prefix) &&
                i.State == DocumentObjectCleanupEntity.CompletedState && i.AttemptCount == 0)
            .OrderByDescending(i => i.CreatedAt).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IResult> ExportContractsAsync(HttpContext context, Guid attendanceId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor)) return Results.Unauthorized();
        if (actor.Audience != PublicAudience.Internal ||
            !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser))
            return Results.Forbid();

        var rows = await LoadWorkbookRowsAsync(attendanceId, cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        if (!rows.Any(r => r.Category != "statement")) return Results.NotFound();
        if (rows.Any(r => r.Category != "statement" ? r.Review?.Completed != true :
            r.Status is not (ContractExtractionEntity.Ready or ContractExtractionEntity.Failed)))
            return Results.Conflict(new { code = "review_pending" });

        if (!TryGetStorageSettings(out var bucket)) return Results.StatusCode(503);
        const string mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        var prefix = WorkbookPrefix(attendanceId, rows);
        var intent = await FindWorkbookAsync(bucket, prefix, cancellationToken);
        try
        {
            if (HttpMethods.IsGet(context.Request.Method))
            {
                if (intent?.State != DocumentObjectCleanupEntity.CompletedState) return Results.NotFound();
                var download = await storageClient.DownloadAsync(intent.ObjectKey, cancellationToken);
                context.Response.RegisterForDisposeAsync(download);
                return Results.File(download.Content, mime, $"contratos-{attendanceId:N}.xlsx");
            }
            if (intent is not null) return Results.Ok(new { saved = true });
            var key = $"{prefix}{Guid.NewGuid():N}.xlsx";
            intent = new DocumentObjectCleanupEntity(Guid.NewGuid(), bucket, key, timeProvider.GetUtcNow());
            dbContext.DocumentObjectCleanupIntents.Add(intent);
            await dbContext.SaveChangesAsync(cancellationToken);

            var sources = rows.Select(r => new CommercialWorkbook.Source(r.Category, r.Status, r.ResultJson,
                ContractReviewView.From(r.Review).Fields)).ToArray();
            using var content = new MemoryStream(CommercialWorkbook.Create(sources));
            await storageClient.UploadAsync(key, content, mime, cancellationToken);
            if (!await dbContext.Attendances.AnyAsync(a => a.Id == attendanceId && !a.IsDeleted, cancellationToken))
                return Results.NotFound();
            intent.MarkCompleted();
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { saved = true });
        }
        catch (Exception ex) when (IsStorageFailure(ex, cancellationToken) || IsPersistenceFailure(ex, cancellationToken))
        {
            return Results.StatusCode(503);
        }
    }

    public async Task<IResult> GetContractExtractionAsync(
        HttpContext context, Guid attendanceId, Guid documentId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
            return Results.Unauthorized();

        if (actor.Audience != PublicAudience.Internal ||
            !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser))
            return Results.Forbid();

        var extractions = dbContext.ContractExtractions.AsNoTracking()
            .Where(row => row.Document.Category != "statement" && row.Document.AttendanceId == attendanceId &&
                dbContext.Attendances.Any(attendance => attendance.Id == attendanceId && !attendance.IsDeleted));
        var extraction = await extractions.Where(row => row.DocumentId == documentId)
            .Select(row => new { row.Status, row.FailureCode, row.ResultJson, row.BacenReferenceJson }).SingleOrDefaultAsync(cancellationToken);
        if (extraction is null) return Results.NotFound();

        var review = await dbContext.ContractReviewRevisions.AsNoTracking().Where(row => row.DocumentId == documentId)
            .OrderByDescending(row => row.Revision).FirstOrDefaultAsync(cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new ContractExtractionResponse(documentId, extraction.Status, extraction.FailureCode,
            extraction.ResultJson is null ? null : JsonSerializer.Deserialize<ContractFields>(extraction.ResultJson),
            ContractReviewView.From(review).WithAnalysis(extraction.ResultJson), review?.Completed != true &&
            extraction.Status is ContractExtractionEntity.Ready or ContractExtractionEntity.Failed,
            extraction.BacenReferenceJson is null ? null : JsonSerializer.Deserialize<BacenRateResult>(extraction.BacenReferenceJson)));
    }

    public async Task<IResult> RetryContractExtractionAsync(
        HttpContext context, Guid attendanceId, Guid documentId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor)) return Results.Unauthorized();
        if (actor.Audience != PublicAudience.Internal ||
            !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser))
            return Results.Forbid();

        var rows = dbContext.ContractExtractions.Where(row => row.DocumentId == documentId &&
            row.Document.Category != "statement" && row.Document.AttendanceId == attendanceId &&
            dbContext.Attendances.Any(attendance => attendance.Id == attendanceId && !attendance.IsDeleted));
        if (!await rows.AnyAsync(cancellationToken)) return Results.NotFound();

        // Only failures before a paid request may be retried; never replace an existing review.
        var updated = await rows.Where(row => row.Status == ContractExtractionEntity.Failed &&
                (row.FailureCode == "ai_not_authorized" || row.FailureCode == "ai_not_configured") &&
                !dbContext.Set<AiUsage>().Any(usage => usage.Id == documentId) &&
                !dbContext.ContractReviewRevisions.Any(review => review.DocumentId == documentId))
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, ContractExtractionEntity.Pending)
                .SetProperty(row => row.Attempt, 0)
                .SetProperty(row => row.BacenReferenceJson, (string?)null)
                .SetProperty(row => row.FailureCode, (string?)null), cancellationToken);
        return updated == 1 ? Results.NoContent() : Results.Conflict();
    }

    public async Task<IResult> ListAsync(HttpContext context, Guid attendanceId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
        {
            return Results.Unauthorized();
        }

        if (actor.Audience == PublicAudience.Internal
            && !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (actor.Audience == PublicAudience.Partner
            && !await IsPartnerActionAllowedAsync(actor, DocumentReadGrant, cancellationToken).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (!await dbContext.Attendances.AsNoTracking()
                .AnyAsync(item => item.Id == attendanceId
                    && (actor.Audience != PublicAudience.Partner || (item.PartnerId == actor.PartnerId && !item.IsDeleted)), cancellationToken)
                .ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        var showChecklist = actor.Audience == PublicAudience.Internal ||
            await dbContext.AttendanceChecklists.AnyAsync(
                item => item.AttendanceId == attendanceId && item.SentAt != null, cancellationToken);
        var documents = await dbContext.Documents.AsNoTracking()
            .Where(item => item.AttendanceId == attendanceId)
            .OrderBy(item => item.UploadedAt)
            .ThenBy(item => item.Id)
            .Select(item => new InitialDocumentResponse(item.Id, item.AttendanceId, item.ItemId,
                item.UploadedAt, item.ContentType, item.SizeBytes, item.State,
                item.Category != "statement" && dbContext.ContractExtractions.Any(extraction => extraction.DocumentId == item.Id), item.Category))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        if (actor.Audience == PublicAudience.Internal && context.Request.Query["review"] == "true")
        {
            context.Response.Headers.CacheControl = "no-store";
            var rows = await LoadWorkbookRowsAsync(attendanceId, cancellationToken);
            var contracts = rows.Where(r => r.Category != "statement").ToDictionary(r => r.DocumentId);
            var available = contracts.Count > 0 && contracts.Values.All(r => r.Review?.Completed == true) &&
                TryGetStorageSettings(out var bucket) &&
                await FindWorkbookAsync(bucket, WorkbookPrefix(attendanceId, rows), cancellationToken) is not null;
            documents = documents.Select(d => contracts.TryGetValue(d.DocumentId, out var row)
                ? d with { ReviewCompleted = row.Review?.Completed == true, ContractNumber = row.Number(), WorkbookAvailable = available }
                : d).ToArray();
        }
        if (!showChecklist)
        {
            documents = documents.Select(document => document with { ItemId = null, State = DocumentEntity.ReceivedState }).ToArray();
        }

        return Results.Ok(documents);
    }

    public async Task<IResult> DownloadAsync(
        HttpContext context,
        Guid attendanceId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
        {
            return Results.Unauthorized();
        }

        if (actor.Audience == PublicAudience.Internal
            && !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (actor.Audience == PublicAudience.Partner
            && !await IsPartnerActionAllowedAsync(actor, DocumentReadGrant, cancellationToken).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (actor.Audience == PublicAudience.Partner
            && !await dbContext.Attendances.AsNoTracking()
                .AnyAsync(item => item.Id == attendanceId && item.PartnerId == actor.PartnerId && !item.IsDeleted, cancellationToken)
                .ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        var document = await dbContext.Documents.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == documentId && item.AttendanceId == attendanceId, cancellationToken)
            .ConfigureAwait(false);
        if (document is null)
        {
            return Results.NotFound();
        }

        if (!TryGetStorageSettings(out var bucketName)
            || !string.Equals(document.BucketName, bucketName, StringComparison.Ordinal))
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        PrivateStorageDownload download;
        try
        {
            download = await storageClient.DownloadAsync(document.ObjectKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsStorageFailure(exception, cancellationToken))
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (download.ContentType is not null
            && !string.Equals(download.ContentType.Split(';')[0].Trim(), "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            await download.DisposeAsync().ConfigureAwait(false);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        return new PrivatePdfStreamResult(download);
    }

    private async Task<IResult> ReconcileFailedMetadataWriteAsync(
        DocumentEntity attemptedDocument,
        bool isBankContract,
        CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        try
        {
            var persistedById = await dbContext.Documents.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == attemptedDocument.Id, cancellationToken)
                .ConfigureAwait(false);
            if (persistedById is not null)
            {
                return Created(persistedById, isBankContract);
            }

            var persistedByKey = await dbContext.Documents.AsNoTracking()
                .SingleOrDefaultAsync(item => item.UploadedByUserId == attemptedDocument.UploadedByUserId
                    && item.IdempotencyKeyHash == attemptedDocument.IdempotencyKeyHash, cancellationToken)
                .ConfigureAwait(false);
            await QueueOrphanCleanupAsync(attemptedDocument.Id, cancellationToken).ConfigureAwait(false);
            if (persistedByKey is not null)
            {
                return persistedByKey.RequestFingerprint == attemptedDocument.RequestFingerprint
                    ? Created(persistedByKey, isBankContract)
                    : Results.Conflict(new { code = "idempotency_key_reused" });
            }
        }
        catch (Exception exception) when (IsPersistenceFailure(exception, cancellationToken))
        {
            // The database outcome is uncertain. The pre-upload reservation remains durable,
            // and the worker checks committed metadata before every delete attempt.
            logger.LogWarning(
                "Document metadata reconciliation remains scheduled with category {FailureCategory}.",
                "document_cleanup.metadata_reconciliation_pending");
        }

        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    private async Task QueueOrphanCleanupAsync(Guid cleanupId, CancellationToken cancellationToken)
    {
        try
        {
            var intent = await dbContext.DocumentObjectCleanupIntents
                .SingleAsync(item => item.Id == cleanupId, cancellationToken)
                .ConfigureAwait(false);
            intent.ScheduleImmediately(timeProvider.GetUtcNow(), "metadata_write_failed");
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await cleanupHandler.ProcessOneAsync(cleanupId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsPersistenceFailure(exception, cancellationToken))
        {
            // The pre-upload intent remains durable even if immediate reconciliation is unavailable.
            logger.LogWarning(
                "Private document cleanup remains durably scheduled with category {FailureCategory}.",
                "document_cleanup.reconciliation_deferred");
        }
    }

    private bool TryGetStorageSettings(out string bucketName)
    {
        bucketName = configuration["Storage:DocumentsBucket"]?.Trim() ?? string.Empty;
        return bucketName.Length is > 0 and <= 128
            && bucketName.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    }

    private bool TryGetMaximumUploadBytes(string key, long defaultMaximum, out long maximumUploadBytes)
    {
        maximumUploadBytes = configuration.GetValue<long?>(key) ?? defaultMaximum;
        return maximumUploadBytes > 0 && maximumUploadBytes <= int.MaxValue - MultipartEnvelopeBytes;
    }

    private static bool TryReadIdempotencyKey(HttpRequest request, out string key)
    {
        var values = request.Headers["Idempotency-Key"];
        key = values.Count == 1 ? values[0]?.Trim() ?? string.Empty : string.Empty;
        return key.Length is > 0 and <= 512 && !key.Any(char.IsControl);
    }

    private static bool TryGetActor(HttpContext context, out DocumentActor actor)
    {
        actor = default!;
        var audience = context.Features.Get<PublicRequestContext>()?.Audience;
        if (audience is not (PublicAudience.Internal or PublicAudience.Partner)
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated
            || validated.User.AdminUserId == Guid.Empty)
        {
            return false;
        }

        if (audience == PublicAudience.Internal
            && (validated.Session.Audience != IdentityAudiences.Internal || validated.Session.PartnerId is not null))
        {
            return false;
        }

        if (audience == PublicAudience.Partner
            && (validated.Session.Audience != IdentityAudiences.Partner
                || validated.Session.PartnerId is not Guid partnerId
                || validated.PartnerIdentity?.PartnerId != partnerId))
        {
            return false;
        }

        actor = new DocumentActor(
            validated.User.AdminUserId,
            audience.Value,
            audience == PublicAudience.Partner ? validated.PartnerIdentity!.PartnerId : null,
            validated.User);
        return true;
    }

    private async Task<bool> IsPartnerActionAllowedAsync(
        DocumentActor actor,
        PermissionGrant grant,
        CancellationToken cancellationToken)
    {
        if (actor.Audience != PublicAudience.Partner)
        {
            return true;
        }

        return actor.PartnerId is not null
            && catalog.CanGrantToPartner(grant)
            && await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, grant, cancellationToken)
                .ConfigureAwait(false);
    }

    private static bool IsStorageFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException;

    private static bool IsPersistenceFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is DbUpdateException or DbUpdateConcurrencyException or NpgsqlException or InvalidOperationException;

    private static IResult Created(DocumentEntity document, bool isBankContract) =>
        Results.Json(new InitialDocumentResponse(document.Id, document.AttendanceId, document.ItemId,
            document.UploadedAt, document.ContentType, document.SizeBytes, document.State, isBankContract, document.Category),
            statusCode: StatusCodes.Status201Created, contentType: "application/json");

    private static IResult InvalidField(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private sealed record DocumentActor(
        Guid AdminUserId,
        PublicAudience Audience,
        Guid? PartnerId,
        AppIdentityUser IdentityUser);

    private sealed class PrivatePdfStreamResult(PrivateStorageDownload download) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/pdf";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentDisposition = "inline";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            if (download.ContentLength is long contentLength)
            {
                context.Response.ContentLength = contentLength;
            }

            try
            {
                await download.Content.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
            }
            finally
            {
                await download.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
