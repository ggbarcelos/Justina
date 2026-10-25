using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Minutes;
using Justina.Api.Infrastructure.Ai;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.Features.PreContracts;

public static class PreContractPendingReasonCodes
{
    public const string OperationUnavailable = "precontract.operation_unavailable";
    public const string MinuteVersionUnavailable = "precontract.minute_version_unavailable";
    public const string FieldsUnconfirmed = "precontract.fields_unconfirmed";
    public const string FieldsMissing = "precontract.fields_missing";
    public const string FieldsAmbiguous = "precontract.fields_ambiguous";
    public const string ServiceTypeUnavailable = "precontract.service_type_unavailable";
    public const string ServiceTypeAmbiguous = "precontract.service_type_ambiguous";
    public const string CompatibilityUnavailable = "precontract.compatibility_unavailable";
    public const string CompatibilityUnapproved = "precontract.compatibility_unapproved";
    public const string TemplateUnavailable = "precontract.template_unavailable";
    public const string TemplateAmbiguous = "precontract.template_ambiguous";
    public const string TemplateSelectionUnavailable = "precontract.template_selection_unavailable";
    public const string PermissionDenied = "precontract.permission_denied";
    public const string ActorUnavailable = "precontract.actor_unavailable";
    public const string TransportFailed = "precontract.transport_failed";
    public const string TransportResponseInvalid = "precontract.transport_response_invalid";
    public const string TransportOutcomeUnknown = "precontract.transport_outcome_unknown";
}

public sealed record ResumePreContractRequest(
    int Version,
    long ExpectedOperationRevision,
    Guid? SelectedTemplateId = null,
    int? SelectedTemplateVersion = null,
    string? SelectionReason = null);

public static class PreContractsFeature
{
    public static IServiceCollection AddPreContractsFeature(this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddScoped<IPreContractCompatibilityPolicy, FailClosedPreContractCompatibilityPolicy>();
        services.TryAddSingleton<IPreContractAiTransport, UnavailablePreContractAiTransport>();
        services.AddScoped<GeneratePreContractHandler>();
        services.AddScoped<PreContractReviewQueryHandler>();
        return services;
    }
}

/// <summary>Claims confirmed-minute intents and creates at most one generated version per persisted operation.</summary>
public sealed class GeneratePreContractHandler(
    JustinaDbContext dbContext,
    ResourceAuthorization resourceAuthorization,
    IResourceAccessPolicy resourceAccessPolicy,
    IInternalActorStatusReader actorStatusReader,
    IPreContractCompatibilityPolicy compatibilityPolicy,
    IPreContractAiTransport aiTransport,
    TimeProvider timeProvider,
    ILogger<GeneratePreContractHandler> logger)
{
    private const int BatchSize = 16;
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var processed = 0;
        for (var index = 0; index < BatchSize; index++)
        {
            var claim = await ClaimNextAsync(cancellationToken).ConfigureAwait(false);
            if (claim is null)
            {
                break;
            }

            processed++;
            await ProcessClaimedAsync(claim, cancellationToken).ConfigureAwait(false);
        }

        return processed;
    }

    public async Task<IResult> ResumeAsync(
        HttpContext context,
        Guid attendanceId,
        ResumePreContractRequest request,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty
            || request.Version <= 0
            || request.ExpectedOperationRevision <= 0
            || !TryReadIdempotencyKey(context.Request, out var idempotencyKey))
        {
            return Results.BadRequest();
        }

        var preContractIdentity = await dbContext.PreContracts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId
                && item.MinuteVersionNumber == request.Version,
                cancellationToken).ConfigureAwait(false);
        if (preContractIdentity is null)
        {
            return Results.Conflict(new { code = "precontract.not_requested" });
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var operation = await dbContext.ExternalOperations
            .FromSql($"SELECT * FROM justina.external_operations WHERE id = {preContractIdentity.ExternalOperationId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var preContract = await dbContext.PreContracts
            .Include(item => item.Versions)
            .SingleOrDefaultAsync(item => item.Id == preContractIdentity.Id
                && item.AttendanceId == attendanceId
                && item.MinuteVersionId == preContractIdentity.MinuteVersionId
                && item.MinuteVersionNumber == request.Version,
                cancellationToken).ConfigureAwait(false);
        if (preContract is null || operation is null
            || operation.Id != preContract.ExternalOperationId
            || operation.AttendanceId != attendanceId
            || operation.OperationType != PreContractOperation.Type
            || operation.Action != JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
            || operation.ResourceType != PreContractOperation.ResourceType
            || operation.ResourceId != preContract.MinuteVersionId
            || operation.ResourceVersion != preContract.MinuteVersionNumber)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Conflict(new { code = PreContractPendingReasonCodes.OperationUnavailable });
        }

        var authorization = await resourceAuthorization.AuthorizeAsync(
            context,
            new ResourceAuthorizationTarget(
                attendanceId,
                JustinaAdministrationCatalog.ActionKeys.GeneratePreContract,
                JustinaAdministrationCatalog.ResourceKeys.AiWorkflow,
                preContract.MinuteVersionId),
            cancellationToken).ConfigureAwait(false);
        var authorizationResult = ResourceAuthorization.ToHttpResult(authorization);
        if (authorizationResult is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return authorizationResult;
        }

        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session
            || context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal
            || session.User.AdminUserId == Guid.Empty)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Unauthorized();
        }

        var idempotencyHash = HashText(idempotencyKey);
        var fingerprint = ComputeResumeFingerprint(attendanceId, request);
        var priorReceipt = await dbContext.PreContractResumeReceipts.AsNoTracking()
            .SingleOrDefaultAsync(receipt => receipt.ActorUserId == session.User.Id
                && receipt.IdempotencyKeyHash == idempotencyHash,
                cancellationToken).ConfigureAwait(false);
        if (priorReceipt is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            if (priorReceipt.ExternalOperationId != operation.Id
                || !string.Equals(priorReceipt.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                return Results.Conflict(new { code = "idempotency_key_reused" });
            }

            return CurrentResumeResponse(preContract, operation);
        }

        if (!HasValidSelectionShape(request))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.BadRequest();
        }

        if (preContract.State == PreContractStates.Generated || preContract.Versions.Count != 0)
        {
            return await CommitResumeReceiptAsync(
                transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
                .ConfigureAwait(false);
        }

        if (operation.State is ExternalOperationState.Succeeded or ExternalOperationState.Failed)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Conflict(new { code = PreContractPendingReasonCodes.OperationUnavailable });
        }

        if (operation.Version != request.ExpectedOperationRevision)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Conflict(new
            {
                code = "precontract.operation_revision_conflict",
                operationRevision = operation.Version
            });
        }

        if (operation.State is ExternalOperationState.Processing or ExternalOperationState.Unknown)
        {
            if (request.SelectedTemplateId is not null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.Conflict(new
                {
                    code = "precontract.selection_not_recorded",
                    operationRevision = operation.Version
                });
            }

            return await CommitResumeReceiptAsync(
                transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
                .ConfigureAwait(false);
        }

        if (operation.State != ExternalOperationState.Pending)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Conflict(new { code = PreContractPendingReasonCodes.OperationUnavailable });
        }

        var minuteVersion = await LoadConfirmedMinuteVersionAsync(preContract, cancellationToken).ConfigureAwait(false);
        if (minuteVersion is null)
        {
            preContract.SetPendingReason(PreContractPendingReasonCodes.MinuteVersionUnavailable, timeProvider.GetUtcNow());
            return await CommitResumeReceiptAsync(
                transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
                .ConfigureAwait(false);
        }

        var input = AssessInputs(minuteVersion);
        if (!input.IsValid)
        {
            preContract.SetPendingReason(input.ReasonCode!, timeProvider.GetUtcNow());
            return await CommitResumeReceiptAsync(
                transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
                .ConfigureAwait(false);
        }

        var compatibility = await CheckCompatibilityAsync(input.ServiceKey!, input.TypeKey!, cancellationToken).ConfigureAwait(false);
        if (!compatibility.IsApproved)
        {
            preContract.SetPendingReason(compatibility.ReasonCode!, timeProvider.GetUtcNow());
            return await CommitResumeReceiptAsync(
                transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
                .ConfigureAwait(false);
        }

        if (request.SelectedTemplateId is not Guid selectedTemplateId)
        {
            operation.RequestRetry(timeProvider.GetUtcNow());
            return await CommitResumeReceiptAsync(
                transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
                .ConfigureAwait(false);
        }

        var selectedTemplate = await LoadEligibleTemplateAsync(
            selectedTemplateId,
            request.SelectedTemplateVersion!.Value,
            input.ServiceKey!,
            input.TypeKey!,
            cancellationToken).ConfigureAwait(false);
        if (selectedTemplate is null)
        {
            preContract.SetPendingReason(PreContractPendingReasonCodes.TemplateSelectionUnavailable, timeProvider.GetUtcNow());
            return await CommitResumeReceiptAsync(
                transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
                .ConfigureAwait(false);
        }

        var reason = request.SelectionReason!.Trim();
        if (preContract.SelectedTemplateId is not null
            && (preContract.SelectedTemplateId != selectedTemplate.Version.TemplateId
                || preContract.SelectedTemplateVersionNumber != selectedTemplate.Version.Version
                || !string.Equals(preContract.SelectionReason, reason, StringComparison.Ordinal)))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Conflict(new { code = "precontract.selection_conflict", operationRevision = operation.Version });
        }

        if (preContract.SelectedTemplateId != selectedTemplate.Version.TemplateId
            || preContract.SelectedTemplateVersionNumber != selectedTemplate.Version.Version
            || !string.Equals(preContract.SelectionReason, reason, StringComparison.Ordinal))
        {
            preContract.RecordTemplateSelection(
                selectedTemplate.Version,
                reason,
                session.User.AdminUserId,
                timeProvider.GetUtcNow());
        }

        operation.RequestRetry(timeProvider.GetUtcNow());
        return await CommitResumeReceiptAsync(
            transaction, session, preContract, operation, idempotencyHash, fingerprint, request.Version, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<Claim?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var operation = await dbContext.ExternalOperations
            .FromSql($"""
                SELECT * FROM justina.external_operations
                WHERE operation_type = {PreContractOperation.Type}
                    AND action = {JustinaAdministrationCatalog.ActionKeys.GeneratePreContract}
                    AND resource_type = {PreContractOperation.ResourceType}
                    AND (
                        (state = 'Pending' AND next_attempt_at <= {now})
                        OR (state = 'Processing' AND lease_expires_at <= {now})
                    )
                ORDER BY COALESCE(next_attempt_at, lease_expires_at), id
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (operation is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var recoveredExpiredLease = operation.State == ExternalOperationState.Processing;
        var lease = operation.BeginAttempt(Guid.NewGuid(), now, LeaseDuration);
        var preContract = await dbContext.PreContracts
            .SingleOrDefaultAsync(item => item.ExternalOperationId == operation.Id, cancellationToken)
            .ConfigureAwait(false);
        if (preContract is not null && preContract.State != PreContractStates.Generated)
        {
            preContract.MarkProcessing(now);
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new Claim(operation, lease, recoveredExpiredLease);
    }

    private async Task ProcessClaimedAsync(Claim claim, CancellationToken cancellationToken)
    {
        var operation = claim.Operation;
        var preContract = await dbContext.PreContracts
            .Include(item => item.Versions)
            .SingleOrDefaultAsync(item => item.ExternalOperationId == operation.Id, cancellationToken)
            .ConfigureAwait(false);
        if (preContract is null
            || preContract.AttendanceId != operation.AttendanceId
            || preContract.MinuteVersionId != operation.ResourceId
            || preContract.MinuteVersionNumber != operation.ResourceVersion
            || preContract.OperationType != operation.OperationType
            || preContract.OperationResourceType != operation.ResourceType)
        {
            await ScheduleRetryAsync(claim, PreContractPendingReasonCodes.OperationUnavailable, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (preContract.State == PreContractStates.Generated || preContract.Versions.Count != 0)
        {
            operation.Complete(claim.Lease, timeProvider.GetUtcNow());
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (claim.RecoveredExpiredLease)
        {
            // The previous lease may have reached the AI provider before the worker stopped.
            // Mark the outcome for manual reconciliation without issuing another generation call.
            await ScheduleRetryAsync(
                claim,
                PreContractPendingReasonCodes.TransportOutcomeUnknown,
                cancellationToken,
                outcomeUnknown: true).ConfigureAwait(false);
            return;
        }

        var minuteVersion = await LoadConfirmedMinuteVersionAsync(preContract, cancellationToken).ConfigureAwait(false);
        if (minuteVersion is null)
        {
            await ScheduleRetryAsync(claim, PreContractPendingReasonCodes.MinuteVersionUnavailable, cancellationToken).ConfigureAwait(false);
            return;
        }

        var input = AssessInputs(minuteVersion);
        if (!input.IsValid)
        {
            await ScheduleRetryAsync(claim, input.ReasonCode!, cancellationToken).ConfigureAwait(false);
            return;
        }

        var compatibility = await CheckCompatibilityAsync(input.ServiceKey!, input.TypeKey!, cancellationToken).ConfigureAwait(false);
        if (!compatibility.IsApproved)
        {
            await ScheduleRetryAsync(claim, compatibility.ReasonCode!, cancellationToken).ConfigureAwait(false);
            return;
        }

        var template = await ResolveTemplateAsync(preContract, input, cancellationToken).ConfigureAwait(false);
        if (template.Template is null)
        {
            await ScheduleRetryAsync(claim, template.ReasonCode!, cancellationToken).ConfigureAwait(false);
            return;
        }

        var adminUserId = await dbContext.Users.AsNoTracking()
            .Where(user => user.Id == operation.RequestedByUserId)
            .Select(user => (Guid?)user.AdminUserId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (adminUserId is null || adminUserId == Guid.Empty)
        {
            await ScheduleRetryAsync(claim, PreContractPendingReasonCodes.ActorUnavailable, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!PreContractRules.CanGenerateAutomatically(
                compatibilityMatrixApproved: compatibility.IsApproved,
                templateActive: template.Template.IsActive,
                versionApproved: template.Template.Version.State == TemplateVersionStates.Approved,
                allUsedFieldsConfirmed: input.Fields.All(field => field.State == MinuteFieldStates.Confirmed),
                hasGeneratePreContractPermission: true,
                uniqueTemplateSelected: template.IsUnique))
        {
            await ScheduleRetryAsync(claim, PreContractPendingReasonCodes.TemplateUnavailable, cancellationToken).ConfigureAwait(false);
            return;
        }

        // The business key on ExternalOperation is minute-version. Evaluate the dedicated AI permission
        // against the workflow resource used by the authorization catalog and recheck the stored actor/lease.
        if (!await ReauthorizePreContractOperationAsync(operation, claim.Lease, cancellationToken).ConfigureAwait(false))
        {
            await ScheduleRetryAsync(claim, PreContractPendingReasonCodes.PermissionDenied, cancellationToken).ConfigureAwait(false);
            return;
        }

        PreContractAiResponse? response;
        try
        {
            response = await aiTransport.GenerateAsync(
                new PreContractAiRequest(
                    operation.Id,
                    operation.AttendanceId,
                    minuteVersion.Id,
                    minuteVersion.Number,
                    input.ServiceKey!,
                    input.TypeKey!,
                    template.Template.Version.ArtifactReference ?? template.Template.Version.Content!,
                    input.Fields.Select(field => new PreContractAiField(field.Name, field.Value!)).ToArray()),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            await ScheduleRetryAsync(
                claim,
                PreContractPendingReasonCodes.TransportOutcomeUnknown,
                cancellationToken,
                outcomeUnknown: true).ConfigureAwait(false);
            logger.LogWarning(
                "Pre-contract generation remains pending with category {FailureCategory}.",
                PreContractPendingReasonCodes.TransportOutcomeUnknown);
            return;
        }

        if (response is null || string.IsNullOrWhiteSpace(response.GeneratedContentReference))
        {
            await ScheduleRetryAsync(
                claim,
                PreContractPendingReasonCodes.TransportOutcomeUnknown,
                cancellationToken,
                outcomeUnknown: true).ConfigureAwait(false);
            return;
        }

        await SaveGeneratedVersionAsync(
            claim,
            preContract.Id,
            minuteVersion,
            template.Template.Version,
            response.GeneratedContentReference,
            adminUserId.Value,
            input.Fields,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ReauthorizePreContractOperationAsync(
        ExternalOperation operation,
        ExternalOperationLease lease,
        CancellationToken cancellationToken)
    {
        try
        {
            var now = timeProvider.GetUtcNow();
            if (!await IsPersistedLeaseActiveAsync(operation, lease, now, cancellationToken).ConfigureAwait(false)
                || !await actorStatusReader.IsActiveInternalActorAsync(operation.RequestedByUserId, now, cancellationToken)
                    .ConfigureAwait(false))
            {
                return false;
            }

            var decision = await resourceAccessPolicy.EvaluateAsync(
                new ResourceAccessRequest(
                    operation.RequestedByUserId,
                    PublicAudience.Internal,
                    new ResourceAuthorizationTarget(
                        operation.AttendanceId,
                        JustinaAdministrationCatalog.ActionKeys.GeneratePreContract,
                        JustinaAdministrationCatalog.ResourceKeys.AiWorkflow,
                        operation.ResourceId)),
                cancellationToken).ConfigureAwait(false);
            if (decision != ResourceAccessDecision.Allowed)
            {
                return false;
            }

            // Permission evaluation can take time. Re-read the durable fencing values and actor
            // status at the transport boundary so an expired/replaced lease or revoked actor sends nothing.
            var transportBoundaryTime = timeProvider.GetUtcNow();
            return await IsPersistedLeaseActiveAsync(operation, lease, transportBoundaryTime, cancellationToken)
                    .ConfigureAwait(false)
                && await actorStatusReader.IsActiveInternalActorAsync(
                        operation.RequestedByUserId,
                        transportBoundaryTime,
                        cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<bool> IsPersistedLeaseActiveAsync(
        ExternalOperation operation,
        ExternalOperationLease lease,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var persisted = await dbContext.ExternalOperations.AsNoTracking()
            .Where(item => item.Id == operation.Id)
            .Select(item => new PersistedOperationLease(
                item.State,
                item.LeaseId,
                item.LeaseGeneration,
                item.LeaseExpiresAt,
                item.RequestedByUserId,
                item.Action,
                item.ResourceType,
                item.ResourceId,
                item.AttendanceId))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return persisted is not null
            && persisted.State == ExternalOperationState.Processing
            && persisted.LeaseId == lease.Id
            && persisted.LeaseGeneration == lease.Generation
            && persisted.LeaseExpiresAt > now
            && persisted.RequestedByUserId == operation.RequestedByUserId
            && persisted.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
            && persisted.ResourceType == PreContractOperation.ResourceType
            && persisted.ResourceId == operation.ResourceId
            && persisted.ResourceId != Guid.Empty
            && persisted.AttendanceId == operation.AttendanceId;
    }

    private async Task SaveGeneratedVersionAsync(
        Claim claim,
        Guid preContractId,
        MinuteVersion minuteVersion,
        TemplateVersionEntity templateVersion,
        string generatedContentReference,
        Guid generatedByUserId,
        IReadOnlyCollection<MinuteField> fields,
        CancellationToken cancellationToken)
    {
        var generatedAt = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var lockedOperation = await dbContext.ExternalOperations
            .FromSql($"SELECT * FROM justina.external_operations WHERE id = {claim.Operation.Id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (lockedOperation is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var preContract = await dbContext.PreContracts
            .Include(item => item.Versions)
            .SingleOrDefaultAsync(item => item.Id == preContractId, cancellationToken)
            .ConfigureAwait(false);
        if (preContract is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (preContract.State == PreContractStates.Generated || preContract.Versions.Count != 0)
        {
            lockedOperation.Complete(claim.Lease, generatedAt);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        preContract.AddGeneratedVersion(
            templateVersion,
            generatedContentReference,
            generatedByUserId,
            generatedAt,
            fields);
        lockedOperation.Complete(claim.Lease, generatedAt);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ScheduleRetryAsync(
        Claim claim,
        string reasonCode,
        CancellationToken cancellationToken,
        bool outcomeUnknown = false)
    {
        var now = timeProvider.GetUtcNow();
        claim.Operation.ScheduleRetry(claim.Lease, now, now.Add(RetryDelay), reasonCode, outcomeUnknown);
        var preContract = await dbContext.PreContracts
            .SingleOrDefaultAsync(item => item.ExternalOperationId == claim.Operation.Id, cancellationToken)
            .ConfigureAwait(false);
        preContract?.ReturnToPending(now, reasonCode);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<MinuteVersion?> LoadConfirmedMinuteVersionAsync(
        PreContract preContract,
        CancellationToken cancellationToken) =>
        await dbContext.MinuteVersions.AsNoTracking()
            .Include(item => item.Fields)
            .SingleOrDefaultAsync(item => item.Id == preContract.MinuteVersionId
                && item.AttendanceId == preContract.AttendanceId
                && item.Number == preContract.MinuteVersionNumber
                && item.State == MinuteVersionStates.Confirmed,
                cancellationToken).ConfigureAwait(false);

    private static InputAssessment AssessInputs(MinuteVersion minuteVersion)
    {
        var fields = minuteVersion.Fields.ToArray();
        if (fields.Length == 0
            || fields.Any(field => string.IsNullOrWhiteSpace(field.Name) || string.IsNullOrWhiteSpace(field.Value)))
        {
            return InputAssessment.Invalid(PreContractPendingReasonCodes.FieldsMissing);
        }

        if (fields.Any(field => field.State != MinuteFieldStates.Confirmed))
        {
            return InputAssessment.Invalid(PreContractPendingReasonCodes.FieldsUnconfirmed);
        }

        var serviceFields = fields.Where(field => string.Equals(field.Name.Trim(), "service", StringComparison.OrdinalIgnoreCase)).ToArray();
        var typeFields = fields.Where(field => string.Equals(field.Name.Trim(), "type", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (serviceFields.Length > 1 || typeFields.Length > 1)
        {
            return InputAssessment.Invalid(PreContractPendingReasonCodes.ServiceTypeAmbiguous);
        }

        if (fields.GroupBy(field => field.Name.Trim(), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
        {
            return InputAssessment.Invalid(PreContractPendingReasonCodes.FieldsAmbiguous);
        }

        if (serviceFields.Length != 1 || typeFields.Length != 1)
        {
            return InputAssessment.Invalid(PreContractPendingReasonCodes.ServiceTypeUnavailable);
        }

        var service = serviceFields[0].Value!.Trim();
        var type = typeFields[0].Value!.Trim();
        if (string.IsNullOrWhiteSpace(service) || string.IsNullOrWhiteSpace(type))
        {
            return InputAssessment.Invalid(PreContractPendingReasonCodes.ServiceTypeUnavailable);
        }

        return InputAssessment.Valid(service, type, fields);
    }

    private async Task<CompatibilityAssessment> CheckCompatibilityAsync(
        string serviceKey,
        string typeKey,
        CancellationToken cancellationToken)
    {
        try
        {
            var approved = await compatibilityPolicy.IsApprovedAsync(serviceKey, typeKey, cancellationToken)
                .ConfigureAwait(false);
            return approved
                ? CompatibilityAssessment.Approved()
                : CompatibilityAssessment.Denied(PreContractPendingReasonCodes.CompatibilityUnapproved);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return CompatibilityAssessment.Denied(PreContractPendingReasonCodes.CompatibilityUnavailable);
        }
    }

    private async Task<TemplateAssessment> ResolveTemplateAsync(
        PreContract preContract,
        InputAssessment input,
        CancellationToken cancellationToken)
    {
        if (preContract.SelectedTemplateId is Guid selectedId
            && preContract.SelectedTemplateVersionNumber is int selectedVersion)
        {
            var selected = await LoadEligibleTemplateAsync(
                selectedId,
                selectedVersion,
                input.ServiceKey!,
                input.TypeKey!,
                cancellationToken).ConfigureAwait(false);
            return selected is null
                ? TemplateAssessment.Invalid(PreContractPendingReasonCodes.TemplateSelectionUnavailable)
                : TemplateAssessment.Valid(selected, isUnique: true);
        }

        if (preContract.SelectedTemplateId is not null || preContract.SelectedTemplateVersionNumber is not null)
        {
            return TemplateAssessment.Invalid(PreContractPendingReasonCodes.TemplateSelectionUnavailable);
        }

        var candidates = await FindEligibleTemplatesAsync(input.ServiceKey!, input.TypeKey!, cancellationToken)
            .ConfigureAwait(false);
        return candidates.Count switch
        {
            0 => TemplateAssessment.Invalid(PreContractPendingReasonCodes.TemplateUnavailable),
            1 => TemplateAssessment.Valid(candidates[0], isUnique: true),
            _ => TemplateAssessment.Invalid(PreContractPendingReasonCodes.TemplateAmbiguous)
        };
    }

    private async Task<IReadOnlyList<TemplateCandidate>> FindEligibleTemplatesAsync(
        string serviceKey,
        string typeKey,
        CancellationToken cancellationToken) =>
        await (
            from version in dbContext.TemplateVersions.AsNoTracking()
            join definition in dbContext.TemplateDefinitions.AsNoTracking()
                on version.TemplateId equals definition.Id
            where definition.Kind == TemplateKinds.Contract
                && definition.IsActive
                && version.State == TemplateVersionStates.Approved
                && version.Service == serviceKey
                && version.Type == typeKey
            select new TemplateCandidate(version, definition.IsActive))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    private async Task<TemplateCandidate?> LoadEligibleTemplateAsync(
        Guid templateId,
        int templateVersion,
        string serviceKey,
        string typeKey,
        CancellationToken cancellationToken) =>
        await (
            from version in dbContext.TemplateVersions.AsNoTracking()
            join definition in dbContext.TemplateDefinitions.AsNoTracking()
                on version.TemplateId equals definition.Id
            where version.TemplateId == templateId
                && version.Version == templateVersion
                && definition.Kind == TemplateKinds.Contract
                && definition.IsActive
                && version.State == TemplateVersionStates.Approved
                && version.Service == serviceKey
                && version.Type == typeKey
            select new TemplateCandidate(version, definition.IsActive))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    private async Task<IResult> CommitResumeReceiptAsync(
        IDbContextTransaction transaction,
        ValidatedSession session,
        PreContract preContract,
        ExternalOperation operation,
        string idempotencyHash,
        string fingerprint,
        int minuteVersion,
        CancellationToken cancellationToken)
    {
        dbContext.PreContractResumeReceipts.Add(new PreContractResumeReceipt(
            Guid.NewGuid(),
            session.User.Id,
            operation.Id,
            idempotencyHash,
            fingerprint,
            timeProvider.GetUtcNow()));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return CurrentResumeResponse(preContract, operation);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            dbContext.ChangeTracker.Clear();
            return await ResolveResumeReceiptRaceAsync(
                session.User.Id,
                operation.AttendanceId,
                operation.Id,
                minuteVersion,
                idempotencyHash,
                fingerprint,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IResult> ResolveResumeReceiptRaceAsync(
        Guid actorUserId,
        Guid attendanceId,
        Guid operationId,
        int minuteVersion,
        string idempotencyHash,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var receipt = await dbContext.PreContractResumeReceipts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ActorUserId == actorUserId
                && item.IdempotencyKeyHash == idempotencyHash,
                cancellationToken).ConfigureAwait(false);
        if (receipt is null)
        {
            return Results.Conflict(new { code = "precontract.operation_revision_conflict" });
        }

        if (receipt.ExternalOperationId != operationId
            || !string.Equals(receipt.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return Results.Conflict(new { code = "idempotency_key_reused" });
        }

        var preContract = await dbContext.PreContracts.AsNoTracking()
            .Include(item => item.Versions)
            .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId
                && item.MinuteVersionNumber == minuteVersion
                && item.ExternalOperationId == operationId,
                cancellationToken).ConfigureAwait(false);
        var operation = await dbContext.ExternalOperations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == operationId
                && item.AttendanceId == attendanceId,
                cancellationToken).ConfigureAwait(false);
        return preContract is null || operation is null
            ? Results.Conflict(new { code = PreContractPendingReasonCodes.OperationUnavailable })
            : CurrentResumeResponse(preContract, operation);
    }

    private static IResult CurrentResumeResponse(PreContract preContract, ExternalOperation operation)
    {
        if (preContract.Versions.Count != 0 && preContract.State == PreContractStates.Generated)
        {
            return Results.Ok(new
            {
                operationId = operation.Id,
                operationRevision = operation.Version,
                state = PreContractStates.Generated,
                generatedVersion = preContract.Versions.Max(item => item.Number)
            });
        }

        if (preContract.State == PreContractStates.Generated || preContract.Versions.Count != 0)
        {
            return Results.Conflict(new { code = PreContractPendingReasonCodes.OperationUnavailable });
        }

        if (operation.State is ExternalOperationState.Pending or ExternalOperationState.Processing or ExternalOperationState.Unknown)
        {
            return Accepted(operation, preContract.PendingReasonCode ?? operation.LastFailureCode);
        }

        return Results.Conflict(new { code = PreContractPendingReasonCodes.OperationUnavailable, operationRevision = operation.Version });
    }

    private static bool HasValidSelectionShape(ResumePreContractRequest request)
    {
        if (request.SelectedTemplateId is null)
        {
            return request.SelectedTemplateVersion is null && request.SelectionReason is null;
        }

        var reason = request.SelectionReason?.Trim();
        return request.SelectedTemplateId != Guid.Empty
            && request.SelectedTemplateVersion is > 0
            && !string.IsNullOrWhiteSpace(reason)
            && reason.Length <= 256;
    }

    private static bool TryReadIdempotencyKey(HttpRequest request, out string key)
    {
        var values = request.Headers["Idempotency-Key"];
        key = values.Count == 1 ? values[0]?.Trim() ?? string.Empty : string.Empty;
        return key.Length is > 0 and <= 512 && !key.Contains(',') && !key.Any(char.IsControl);
    }

    private static string ComputeResumeFingerprint(Guid attendanceId, ResumePreContractRequest request)
    {
        var selectionId = request.SelectedTemplateId?.ToString("D") ?? string.Empty;
        var selectionVersion = request.SelectedTemplateVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        var reason = request.SelectionReason?.Trim() ?? string.Empty;
        var payload = string.Join('\n',
            "precontract-resume-v1",
            attendanceId.ToString("D"),
            request.Version.ToString(CultureInfo.InvariantCulture),
            request.ExpectedOperationRevision.ToString(CultureInfo.InvariantCulture),
            selectionId,
            selectionVersion,
            reason);
        return HashText(payload);
    }

    private static string HashText(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static IResult Accepted(ExternalOperation operation, string? reasonCode) =>
        Results.Accepted(value: new
        {
            operationId = operation.Id,
            operationRevision = operation.Version,
            state = operation.State == ExternalOperationState.Processing
                ? PreContractStates.Processing
                : PreContractStates.Pending,
            reason = reasonCode
        });

    private sealed record Claim(ExternalOperation Operation, ExternalOperationLease Lease, bool RecoveredExpiredLease);
    private sealed record PersistedOperationLease(
        ExternalOperationState State,
        Guid? LeaseId,
        long LeaseGeneration,
        DateTimeOffset? LeaseExpiresAt,
        Guid RequestedByUserId,
        string Action,
        string ResourceType,
        Guid ResourceId,
        Guid AttendanceId);
    private sealed record TemplateCandidate(TemplateVersionEntity Version, bool IsActive);
    private sealed record TemplateAssessment(TemplateCandidate? Template, bool IsUnique, string? ReasonCode)
    {
        public static TemplateAssessment Valid(TemplateCandidate template, bool isUnique) => new(template, isUnique, null);
        public static TemplateAssessment Invalid(string reasonCode) => new(null, false, reasonCode);
    }

    private sealed record CompatibilityAssessment(bool IsApproved, string? ReasonCode)
    {
        public static CompatibilityAssessment Approved() => new(true, null);
        public static CompatibilityAssessment Denied(string reasonCode) => new(false, reasonCode);
    }

    private sealed record InputAssessment(
        bool IsValid,
        string? ServiceKey,
        string? TypeKey,
        IReadOnlyCollection<MinuteField> Fields,
        string? ReasonCode)
    {
        public static InputAssessment Valid(string serviceKey, string typeKey, IReadOnlyCollection<MinuteField> fields) =>
            new(true, serviceKey, typeKey, fields, null);
        public static InputAssessment Invalid(string reasonCode) => new(false, null, null, [], reasonCode);
    }
}
