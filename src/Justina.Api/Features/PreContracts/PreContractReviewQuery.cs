using Justina.Api.Features.Access;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.PreContracts;

/// <summary>Read one confirmed-minute generation operation for the internal review screen.</summary>
public sealed class PreContractReviewQueryHandler(
    JustinaDbContext dbContext,
    ResourceAuthorization resourceAuthorization,
    IPreContractCompatibilityPolicy compatibilityPolicy)
{
    public async Task<IResult> GetReviewAsync(
        HttpContext context,
        Guid attendanceId,
        int version,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (attendanceId == Guid.Empty || version <= 0)
        {
            return Results.BadRequest();
        }

        // These records contain internal legal-workflow state. Partner audience requests are
        // rejected before any attendance or operation lookup.
        if (context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession)
        {
            return Results.NotFound();
        }

        var meetingId = await dbContext.Meetings.AsNoTracking()
            .Where(item => item.AttendanceId == attendanceId)
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (meetingId is null)
        {
            return Results.NotFound();
        }

        var authorization = await resourceAuthorization.AuthorizeAsync(
            context,
            new ResourceAuthorizationTarget(
                attendanceId,
                JustinaAdministrationCatalog.ActionKeys.ConsultMeeting,
                JustinaAdministrationCatalog.ResourceKeys.Meeting,
                meetingId.Value),
            cancellationToken).ConfigureAwait(false);
        var authorizationResult = ResourceAuthorization.ToHttpResult(authorization);
        if (authorizationResult is not null)
        {
            return authorizationResult;
        }

        var preContract = await dbContext.PreContracts.AsNoTracking()
            .Include(item => item.Versions)
            .ThenInclude(item => item.Gaps)
            .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId
                && item.MinuteVersionNumber == version,
                cancellationToken)
            .ConfigureAwait(false);
        if (preContract is null)
        {
            return Results.Ok(new PreContractReviewResponse(
                attendanceId,
                version,
                State: "not_requested",
                OperationId: null,
                OperationState: null,
                OperationRevision: null,
                PendingReasonCode: null,
                GeneratedVersion: null,
                GeneratedAt: null,
                Gaps: [],
                Choices: []));
        }

        var operation = await dbContext.ExternalOperations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == preContract.ExternalOperationId
                && item.AttendanceId == attendanceId
                && item.OperationType == PreContractOperation.Type
                && item.ResourceType == PreContractOperation.ResourceType
                && item.ResourceId == preContract.MinuteVersionId
                && item.ResourceVersion == version,
                cancellationToken)
            .ConfigureAwait(false);
        if (operation is null)
        {
            return Results.Conflict(new { code = PreContractPendingReasonCodes.OperationUnavailable });
        }

        var generated = preContract.State == PreContractStates.Generated
            ? preContract.Versions.OrderByDescending(item => item.Number).FirstOrDefault()
            : null;
        var choices = generated is null
            && preContract.State == PreContractStates.Pending
            && operation.State == ExternalOperationState.Pending
            && string.Equals(
                preContract.PendingReasonCode,
                PreContractPendingReasonCodes.TemplateAmbiguous,
                StringComparison.Ordinal)
                ? await GetActiveApprovedChoicesAsync(preContract, cancellationToken).ConfigureAwait(false)
                : Array.Empty<PreContractTemplateChoiceResponse>();

        return Results.Ok(new PreContractReviewResponse(
            attendanceId,
            version,
            preContract.State,
            operation.Id,
            operation.State.ToString().ToLowerInvariant(),
            operation.Version,
            preContract.PendingReasonCode ?? operation.LastFailureCode,
            generated?.Number,
            generated?.GeneratedAt,
            generated?.Gaps
                .OrderBy(gap => gap.FieldKey, StringComparer.OrdinalIgnoreCase)
                .Select(gap => new PreContractGapResponse(gap.FieldKey, gap.ReasonCode))
                .ToArray() ?? [],
            choices));
    }

    private async Task<IReadOnlyList<PreContractTemplateChoiceResponse>> GetActiveApprovedChoicesAsync(
        PreContract preContract,
        CancellationToken cancellationToken)
    {
        var minuteVersion = await dbContext.MinuteVersions.AsNoTracking()
            .Include(item => item.Fields)
            .SingleOrDefaultAsync(item => item.Id == preContract.MinuteVersionId
                && item.AttendanceId == preContract.AttendanceId
                && item.Number == preContract.MinuteVersionNumber
                && item.State == MinuteVersionStates.Confirmed,
                cancellationToken)
            .ConfigureAwait(false);
        if (minuteVersion is null || !TryReadServiceAndType(minuteVersion, out var serviceKey, out var typeKey))
        {
            return Array.Empty<PreContractTemplateChoiceResponse>();
        }

        bool compatibilityApproved;
        try
        {
            compatibilityApproved = await compatibilityPolicy.IsApprovedAsync(serviceKey, typeKey, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Array.Empty<PreContractTemplateChoiceResponse>();
        }

        if (!compatibilityApproved)
        {
            return Array.Empty<PreContractTemplateChoiceResponse>();
        }

        return await (
            from version in dbContext.TemplateVersions.AsNoTracking()
            join definition in dbContext.TemplateDefinitions.AsNoTracking()
                on version.TemplateId equals definition.Id
            where definition.Kind == TemplateKinds.Contract
                && definition.IsActive
                && version.State == TemplateVersionStates.Approved
                && version.Service == serviceKey
                && version.Type == typeKey
            orderby definition.Name, version.Version
            select new PreContractTemplateChoiceResponse(
                version.TemplateId,
                version.Version,
                definition.Name,
                version.Service,
                version.Type))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static bool TryReadServiceAndType(MinuteVersion minuteVersion, out string serviceKey, out string typeKey)
    {
        serviceKey = string.Empty;
        typeKey = string.Empty;
        var fields = minuteVersion.Fields.ToArray();
        if (fields.Length == 0
            || fields.Any(field => field.State != MinuteFieldStates.Confirmed || string.IsNullOrWhiteSpace(field.Value))
            || fields.GroupBy(field => field.Name.Trim(), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
        {
            return false;
        }

        var serviceFields = fields.Where(field => string.Equals(field.Name.Trim(), "service", StringComparison.OrdinalIgnoreCase)).ToArray();
        var typeFields = fields.Where(field => string.Equals(field.Name.Trim(), "type", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (serviceFields.Length != 1 || typeFields.Length != 1)
        {
            return false;
        }

        serviceKey = serviceFields[0].Value!.Trim();
        typeKey = typeFields[0].Value!.Trim();
        return !string.IsNullOrWhiteSpace(serviceKey) && !string.IsNullOrWhiteSpace(typeKey);
    }
}

public sealed record PreContractReviewResponse(
    Guid AttendanceId,
    int Version,
    string State,
    Guid? OperationId,
    string? OperationState,
    long? OperationRevision,
    string? PendingReasonCode,
    int? GeneratedVersion,
    DateTimeOffset? GeneratedAt,
    IReadOnlyList<PreContractGapResponse> Gaps,
    IReadOnlyList<PreContractTemplateChoiceResponse> Choices);

public sealed record PreContractGapResponse(string FieldKey, string ReasonCode);

public sealed record PreContractTemplateChoiceResponse(
    Guid TemplateId,
    int TemplateVersion,
    string TemplateName,
    string ServiceKey,
    string TypeKey);
