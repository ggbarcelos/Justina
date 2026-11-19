using System.Security.Cryptography;
using System.Text;
using Justina.Api.Features.Access;
using Justina.Api.Features.PreContracts;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Justina.Api.Features.Minutes;

public static class MinutesEndpoints
{
    public static IServiceCollection AddMinutesEndpointHandlers(this IServiceCollection services)
    {
        services.TryAddScoped<IMeetingContentSourceResolver, FailClosedMeetingContentSourceResolver>();
        services.AddScoped<MinutesCommandHandler>();
        services.AddScoped<MinutesReviewQueryHandler>();
        return services;
    }

    public static IEndpointRouteBuilder MapMinutesEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiDefaults.ApiV1Prefix).WithTags("Meeting minutes");

        group.MapGet("/attendances/{attendanceId:guid}/minutes", async (
                Guid attendanceId,
                HttpContext context,
                [FromServices] MinutesReviewQueryHandler handler,
                CancellationToken cancellationToken) =>
                await handler.GetReviewAsync(context, attendanceId, cancellationToken).ConfigureAwait(false))
            .RequireAuthorization();

        group.MapPost("/attendances/{attendanceId:guid}/meeting/content-authorization", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] RecordContentAuthorizationRequest request,
                [FromServices] MinutesCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.RecordContentAuthorizationAsync(context, attendanceId, request, cancellationToken)
                    .ConfigureAwait(false))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/attendances/{attendanceId:guid}/meeting/content-authorization/revoke", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] RevokeContentAuthorizationRequest request,
                [FromServices] MinutesCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.RevokeContentAuthorizationAsync(context, attendanceId, request, cancellationToken)
                    .ConfigureAwait(false))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/attendances/{attendanceId:guid}/meeting/content", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] AssociateMeetingContentRequest request,
                [FromServices] MinutesCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.AssociateContentAsync(context, attendanceId, request, cancellationToken)
                    .ConfigureAwait(false))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/attendances/{attendanceId:guid}/minutes/generate", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] GenerateMinutesRequest request,
                [FromServices] GenerateMinutesHandler handler,
                CancellationToken cancellationToken) =>
                await handler.EnqueueAsync(context, attendanceId, request.MeetingId, request.Version, cancellationToken)
                    .ConfigureAwait(false))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPut("/attendances/{attendanceId:guid}/minutes", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] SaveManualMinutesRequest request,
                [FromServices] MinutesCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.SaveManualMinutesAsync(context, attendanceId, request, cancellationToken)
                    .ConfigureAwait(false))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPost("/attendances/{attendanceId:guid}/minutes/confirm", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] ConfirmMinutesRequest request,
                [FromServices] MinutesCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ConfirmAsync(context, attendanceId, request, cancellationToken)
                    .ConfigureAwait(false))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        return endpoints;
    }
}

public sealed record RecordContentAuthorizationRequest(
    Guid MeetingId,
    Guid SourceId,
    string Purpose,
    string? EvidenceReference);

public sealed record RevokeContentAuthorizationRequest(
    Guid AuthorizationId,
    long Version,
    string Reason,
    string? EvidenceReference = null);

public sealed record AssociateMeetingContentRequest(
    Guid MeetingId,
    Guid SourceId,
    string Type,
    string Origin,
    string ContentId,
    string Reference,
    DateTimeOffset? CapturedAt = null);

public sealed record GenerateMinutesRequest(Guid MeetingId, long Version);

public sealed record SaveManualMinutesRequest(
    Guid MeetingId,
    long ExpectedVersion,
    IReadOnlyList<ManualMinuteFieldRequest?>? Fields);

public sealed record ManualMinuteFieldRequest(string? Name, string? Value);

public sealed record ConfirmMinutesRequest(int Version, bool? AdvanceToProposal);

/// <summary>Commands for the Minutes slice. Content-use policy is intentionally fail-closed.</summary>
public sealed class MinutesCommandHandler(
    JustinaDbContext dbContext,
    ResourceAuthorization resourceAuthorization,
    UserManager<AppIdentityUser> userManager,
    IMinutesGenerationPurposePolicy purposePolicy,
    IMinutesGenerationRolePolicy rolePolicy,
    IMeetingContentSourceResolver contentSourceResolver,
    TimeProvider timeProvider)
{
    private const string PreContractFingerprintPrefix = "minutes-confirm-precontract";

    public async Task<IResult> RecordContentAuthorizationAsync(
        HttpContext context,
        Guid attendanceId,
        RecordContentAuthorizationRequest request,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || request.MeetingId == Guid.Empty || request.SourceId == Guid.Empty
            || !IsTechnicalCode(request.Purpose)
            || string.IsNullOrWhiteSpace(request.EvidenceReference)
            || request.EvidenceReference.Trim().Length > 2048)
        {
            return Results.BadRequest(new { code = "invalid_content_authorization" });
        }

        var access = await AuthorizeMeetingAsync(context, attendanceId, request.MeetingId, cancellationToken)
            .ConfigureAwait(false);
        if (access.Failure is not null)
        {
            return access.Failure;
        }

        var actor = access.Actor!;
        var role = await ResolveApprovedRoleAsync(actor, cancellationToken).ConfigureAwait(false);
        var purposeApproved = await purposePolicy.IsApprovedAsync(request.Purpose, cancellationToken)
            .ConfigureAwait(false);
        if (role is null || !purposeApproved)
        {
            return Results.Conflict(new { code = "content_use_policy_unapproved" });
        }

        var sourceExists = await dbContext.MeetingContents.AsNoTracking().AnyAsync(
            item => item.Id == request.SourceId && item.MeetingId == request.MeetingId,
            cancellationToken).ConfigureAwait(false);
        if (!sourceExists)
        {
            return Results.NotFound();
        }

        var activeAuthorizationExists = await dbContext.ContentUseAuthorizations.AsNoTracking().AnyAsync(
            item => item.MeetingId == request.MeetingId
                && item.SourceId == request.SourceId
                && item.Purpose == request.Purpose
                && item.RevokedAt == null,
            cancellationToken).ConfigureAwait(false);
        if (activeAuthorizationExists)
        {
            return Results.Conflict(new { code = "content_authorization_exists" });
        }

        var now = timeProvider.GetUtcNow();
        var authorization = ContentUseAuthorization.Record(
            request.MeetingId,
            request.SourceId,
            request.Purpose,
            actor.User.AdminUserId,
            role.Name,
            actorRoleVerified: true,
            request.EvidenceReference.Trim(),
            now);
        dbContext.ContentUseAuthorizations.Add(authorization);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            dbContext.ChangeTracker.Clear();
            return Results.Conflict(new { code = "content_authorization_conflict" });
        }

        return Results.Created($"/api/v1/attendances/{attendanceId:D}/meeting/content-authorization/{authorization.Id:D}",
            new
            {
                authorizationId = authorization.Id,
                meetingId = authorization.MeetingId,
                sourceId = authorization.SourceId,
                purpose = authorization.Purpose,
                actorRole = authorization.ActorRole,
                actorRoleVerified = authorization.ActorRoleVerified,
                version = authorization.Version,
                authorizedAt = authorization.AuthorizedAt
            });
    }

    public async Task<IResult> RevokeContentAuthorizationAsync(
        HttpContext context,
        Guid attendanceId,
        RevokeContentAuthorizationRequest request,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || request.AuthorizationId == Guid.Empty || request.Version <= 0
            || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 256
            || request.EvidenceReference is not null
                && (string.IsNullOrWhiteSpace(request.EvidenceReference) || request.EvidenceReference.Trim().Length > 2048))
        {
            return Results.BadRequest(new { code = "invalid_content_authorization_revocation" });
        }

        var authorization = await dbContext.ContentUseAuthorizations
            .Include(item => item.Revisions)
            .SingleOrDefaultAsync(item => item.Id == request.AuthorizationId, cancellationToken)
            .ConfigureAwait(false);
        if (authorization is null)
        {
            return Results.NotFound();
        }

        var meeting = await dbContext.Meetings.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == authorization.MeetingId && item.AttendanceId == attendanceId,
            cancellationToken).ConfigureAwait(false);
        if (meeting is null)
        {
            return Results.NotFound();
        }

        var access = await AuthorizeMeetingAsync(context, attendanceId, meeting.Id, cancellationToken)
            .ConfigureAwait(false);
        if (access.Failure is not null)
        {
            return access.Failure;
        }

        if (authorization.Version != request.Version || authorization.RevokedAt is not null)
        {
            return Results.Conflict(new { code = "content_authorization_version_conflict", currentVersion = authorization.Version });
        }

        var actor = access.Actor!;
        var role = await ResolveApprovedRoleAsync(actor, cancellationToken).ConfigureAwait(false);
        if (role is null)
        {
            return Results.Forbid();
        }

        var now = timeProvider.GetUtcNow();
        try
        {
            authorization.Revoke(
                actor.User.AdminUserId,
                role.Name,
                actorRoleVerified: true,
                request.Reason.Trim(),
                request.EvidenceReference?.Trim(),
                now);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new { code = "content_authorization_version_conflict" });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { code = "content_authorization_version_conflict" });
        }

        return Results.Ok(new
        {
            authorizationId = authorization.Id,
            revokedAt = authorization.RevokedAt,
            revokedByRole = authorization.RevokedByRole,
            revokedByRoleVerified = authorization.RevokedByRoleVerified,
            version = authorization.Version
        });
    }

    public async Task<IResult> AssociateContentAsync(
        HttpContext context,
        Guid attendanceId,
        AssociateMeetingContentRequest request,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || request.MeetingId == Guid.Empty || request.SourceId == Guid.Empty
            || !string.Equals(request.Origin, "transcript", StringComparison.Ordinal)
            || !string.Equals(request.Type, "transcript", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(request.ContentId) || request.ContentId.Trim().Length > 512
            || string.IsNullOrWhiteSpace(request.Reference) || request.Reference.Trim().Length > 1024
            || Uri.TryCreate(request.Reference.Trim(), UriKind.Absolute, out _))
        {
            return Results.BadRequest(new { code = "invalid_meeting_content" });
        }

        var access = await AuthorizeMeetingAsync(context, attendanceId, request.MeetingId, cancellationToken)
            .ConfigureAwait(false);
        if (access.Failure is not null)
        {
            return access.Failure;
        }

        var meetingExists = await dbContext.Meetings.AsNoTracking().AnyAsync(
            item => item.Id == request.MeetingId && item.AttendanceId == attendanceId,
            cancellationToken).ConfigureAwait(false);
        if (!meetingExists)
        {
            return Results.NotFound();
        }

        var verifiedSource = await contentSourceResolver.ResolveAsync(
            request.MeetingId,
            request.ContentId.Trim(),
            request.Reference.Trim(),
            cancellationToken).ConfigureAwait(false);
        if (verifiedSource is null
            || verifiedSource.MeetingId != request.MeetingId
            || !string.Equals(verifiedSource.ContentId, request.ContentId.Trim(), StringComparison.Ordinal)
            || !string.Equals(verifiedSource.PrivateReference, request.Reference.Trim(), StringComparison.Ordinal)
            || !string.Equals(verifiedSource.SourceOrigin, "transcript", StringComparison.Ordinal)
            || !string.Equals(verifiedSource.ContentType, "transcript", StringComparison.Ordinal))
        {
            return Results.Conflict(new { code = "meeting_content_source_unverified" });
        }

        var duplicate = await dbContext.MeetingContents.AsNoTracking().SingleOrDefaultAsync(
            item => item.MeetingId == request.MeetingId && item.GraphArtifactId == request.ContentId.Trim(),
            cancellationToken).ConfigureAwait(false);
        if (duplicate is not null)
        {
            return Results.Accepted(value: new
            {
                sourceId = duplicate.Id,
                meetingId = duplicate.MeetingId,
                state = "pending",
                contentType = duplicate.ContentType,
                sourceOrigin = duplicate.SourceOrigin
            });
        }

        var now = timeProvider.GetUtcNow();
        var content = new MeetingContent(
            request.SourceId,
            request.MeetingId,
            verifiedSource.SourceOrigin,
            verifiedSource.ContentType,
            verifiedSource.PrivateReference,
            access.Actor!.User.AdminUserId,
            now,
            verifiedSource.CapturedAt,
            verifiedSource.ContentId);
        dbContext.MeetingContents.Add(content);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            dbContext.ChangeTracker.Clear();
            var winner = await dbContext.MeetingContents.AsNoTracking().SingleOrDefaultAsync(
                item => item.MeetingId == request.MeetingId && item.GraphArtifactId == request.ContentId.Trim(),
                cancellationToken).ConfigureAwait(false);
            if (winner is not null)
            {
                return Results.Accepted(value: new
                {
                    sourceId = winner.Id,
                    meetingId = winner.MeetingId,
                    state = "pending",
                    contentType = winner.ContentType,
                    sourceOrigin = winner.SourceOrigin
                });
            }

            return Results.Conflict(new { code = "meeting_content_conflict" });
        }

        return Results.Accepted(value: new
        {
            sourceId = content.Id,
            meetingId = content.MeetingId,
            state = "pending",
            contentType = content.ContentType,
            sourceOrigin = content.SourceOrigin
        });
    }

    public async Task<IResult> SaveManualMinutesAsync(
        HttpContext context,
        Guid attendanceId,
        SaveManualMinutesRequest request,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || request.MeetingId == Guid.Empty || request.ExpectedVersion < 0
            || request.Fields is null or { Count: 0 or > 64 }
            || request.Fields.Any(field => field is null
                || string.IsNullOrWhiteSpace(field.Name)
                || field.Name.Trim().Length > 128
                || field.Value?.Length > 4000)
            || request.Fields.Select(field => field!.Name!.Trim()).Distinct(StringComparer.Ordinal).Count() != request.Fields.Count)
        {
            return Results.BadRequest(new { code = "invalid_minutes" });
        }

        var access = await AuthorizeMeetingAsync(context, attendanceId, request.MeetingId, cancellationToken)
            .ConfigureAwait(false);
        if (access.Failure is not null)
        {
            return access.Failure;
        }

        var meetingExists = await dbContext.Meetings.AsNoTracking().AnyAsync(
            item => item.Id == request.MeetingId && item.AttendanceId == attendanceId,
            cancellationToken).ConfigureAwait(false);
        if (!meetingExists)
        {
            return Results.NotFound();
        }

        var minute = await dbContext.Minutes
            .Include(item => item.Versions)
            .ThenInclude(item => item.Fields)
            .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId && item.MeetingId == request.MeetingId,
                cancellationToken)
            .ConfigureAwait(false);

        if (request.ExpectedVersion == 0 ? minute is not null : minute is null || minute.CurrentVersion != request.ExpectedVersion)
        {
            return Results.Conflict(new { code = "minutes_version_conflict", currentVersion = minute?.CurrentVersion ?? 0 });
        }

        var actor = access.Actor!;
        var now = timeProvider.GetUtcNow();
        minute ??= Minute.Create(attendanceId, request.MeetingId, now);
        var previous = minute.Versions.SingleOrDefault(version => version.Number == minute.CurrentVersion);
        var previousByName = previous?.Fields.ToDictionary(field => field.Name, StringComparer.Ordinal)
            ?? new Dictionary<string, MinuteField>(StringComparer.Ordinal);
        var fields = request.Fields.Select(field =>
        {
            var name = field!.Name!.Trim();
            var state = previousByName.TryGetValue(name, out var existing)
                && !string.Equals(existing.Value, field.Value, StringComparison.Ordinal)
                    ? MinuteFieldStates.Corrected
                    : MinuteFieldStates.Pending;
            return MinuteField.Create(name, field.Value, state, "manual", null, actor.User.AdminUserId, now);
        }).ToArray();

        var version = minute.AddVersion(fields, actor.User.AdminUserId, now);
        if (dbContext.Entry(minute).State == EntityState.Detached)
        {
            dbContext.Minutes.Add(minute);
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { code = "minutes_version_conflict" });
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new { code = "minutes_version_conflict" });
        }

        return Results.Ok(ToVersionResponse(version));
    }

    public async Task<IResult> ConfirmAsync(
        HttpContext context,
        Guid attendanceId,
        ConfirmMinutesRequest request,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || request.Version <= 0 || request.AdvanceToProposal is null
            || !TryReadIdempotencyKey(context.Request, out var idempotencyKey))
        {
            return Results.BadRequest(new { code = "invalid_minutes_confirmation" });
        }

        // The contract omits meetingId from the command. Resolve its opaque ID, then perform the
        // same meeting/resource authorization used by all other minute mutations.
        var meetingId = await dbContext.Minutes.AsNoTracking()
            .Where(item => item.AttendanceId == attendanceId)
            .Select(item => (Guid?)item.MeetingId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (meetingId is null)
        {
            return Results.NotFound();
        }

        var access = await AuthorizeMeetingAsync(context, attendanceId, meetingId.Value, cancellationToken)
            .ConfigureAwait(false);
        if (access.Failure is not null)
        {
            return access.Failure;
        }

        var actor = access.Actor!;
        var advance = request.AdvanceToProposal.Value;
        var fingerprint = HashText($"{PreContractFingerprintPrefix}:{attendanceId:D}:{request.Version}:{advance}");
        var idempotencyHash = HashText(idempotencyKey);

        var priorReceipt = await dbContext.MinuteConfirmationReceipts.AsNoTracking().SingleOrDefaultAsync(receipt =>
                receipt.ActorUserId == actor.User.Id
                && receipt.IdempotencyKeyHash == idempotencyHash,
            cancellationToken).ConfigureAwait(false);
        if (priorReceipt is not null)
        {
            if (!string.Equals(priorReceipt.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                return Results.Conflict(new { code = "idempotency_key_reused" });
            }

            return await ReceiptResponseAsync(priorReceipt, cancellationToken).ConfigureAwait(false);
        }

        // Preserve replay for confirmations created before the receipt table was introduced.
        var priorOperation = await dbContext.ExternalOperations.AsNoTracking().SingleOrDefaultAsync(operation =>
                    operation.RequestedByUserId == actor.User.Id
                    && operation.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
                    && operation.IdempotencyKeyHash == idempotencyHash,
                cancellationToken).ConfigureAwait(false);
        if (priorOperation is not null)
        {
            if (!priorOperation.MatchesRequestFingerprint(fingerprint))
            {
                return Results.Conflict(new { code = "idempotency_key_reused" });
            }

            var priorContract = await dbContext.PreContracts.AsNoTracking()
                .SingleOrDefaultAsync(item => item.ExternalOperationId == priorOperation.Id, cancellationToken)
                .ConfigureAwait(false);
            if (priorContract is null)
            {
                return Results.Conflict(new { code = "precontract_intent_unavailable" });
            }

            dbContext.MinuteConfirmationReceipts.Add(CreateReceipt(
                actor.User.Id,
                attendanceId,
                priorContract.MinuteVersionId,
                priorContract.MinuteVersionNumber,
                idempotencyHash,
                fingerprint,
                advanceToProposal: true,
                priorOperation.Id,
                timeProvider.GetUtcNow()));
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                {
                    SqlState: PostgresErrorCodes.UniqueViolation,
                    ConstraintName: "ux_minute_confirmation_receipts_actor_key"
                })
            {
                dbContext.ChangeTracker.Clear();
                return await ResolveConfirmationRaceAsync(actor.User.Id, idempotencyHash, fingerprint, cancellationToken)
                    .ConfigureAwait(false);
            }
            return ConfirmationResponse(priorContract.MinuteVersionNumber, priorContract, priorOperation.Id);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var minute = await dbContext.Minutes
                .Include(item => item.Versions)
                .ThenInclude(item => item.Fields)
                .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId && item.MeetingId == meetingId.Value,
                    cancellationToken)
                .ConfigureAwait(false);
            if (minute is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.NotFound();
            }

            if (request.Version != minute.CurrentVersion)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                dbContext.ChangeTracker.Clear();
                return await ResolveConfirmationRaceAsync(actor.User.Id, idempotencyHash, fingerprint, cancellationToken)
                    .ConfigureAwait(false);
            }

            var now = timeProvider.GetUtcNow();
            var confirmed = minute.ConfirmVersion(request.Version, actor.User.AdminUserId, now);
            if (!advance)
            {
                dbContext.MinuteConfirmationReceipts.Add(CreateReceipt(
                    actor.User.Id,
                    attendanceId,
                    confirmed.Id,
                    confirmed.Number,
                    idempotencyHash,
                    fingerprint,
                    advanceToProposal: false,
                    externalOperationId: null,
                    now));
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ConfirmationWithoutProposalResponse(confirmed.Number);
            }

            var currentIntent = await dbContext.PreContracts.AsNoTracking()
                .SingleOrDefaultAsync(item => item.AttendanceId == attendanceId && item.MinuteVersionId == confirmed.Id,
                    cancellationToken)
                .ConfigureAwait(false);
            if (currentIntent is not null)
            {
                dbContext.MinuteConfirmationReceipts.Add(CreateReceipt(
                    actor.User.Id,
                    attendanceId,
                    confirmed.Id,
                    confirmed.Number,
                    idempotencyHash,
                    fingerprint,
                    advanceToProposal: true,
                    currentIntent.ExternalOperationId,
                    now));
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ConfirmationResponse(confirmed.Number, currentIntent, currentIntent.ExternalOperationId);
            }

            var operation = new ExternalOperation(
                attendanceId,
                PreContractOperation.Type,
                actor.User.Id,
                JustinaAdministrationCatalog.ActionKeys.GeneratePreContract,
                PreContractOperation.ResourceType,
                confirmed.Id,
                confirmed.Number,
                idempotencyKey,
                fingerprint,
                now);
            var preContract = new PreContract(Guid.NewGuid(), attendanceId, confirmed, operation, now);
            dbContext.ExternalOperations.Add(operation);
            dbContext.PreContracts.Add(preContract);
            dbContext.MinuteConfirmationReceipts.Add(CreateReceipt(
                actor.User.Id,
                attendanceId,
                confirmed.Id,
                confirmed.Number,
                idempotencyHash,
                fingerprint,
                advanceToProposal: true,
                operation.Id,
                now));
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ConfirmationResponse(confirmed.Number, preContract, operation.Id);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            dbContext.ChangeTracker.Clear();
            return await ResolveConfirmationRaceAsync(actor.User.Id, idempotencyHash, fingerprint, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            dbContext.ChangeTracker.Clear();
            return await ResolveConfirmationRaceAsync(actor.User.Id, idempotencyHash, fingerprint, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Conflict(new { code = "minutes_version_conflict" });
        }
    }

    private async Task<IResult> ResolveConfirmationRaceAsync(
        Guid actorUserId,
        string idempotencyHash,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var receipt = await dbContext.MinuteConfirmationReceipts.AsNoTracking().SingleOrDefaultAsync(item =>
                item.ActorUserId == actorUserId && item.IdempotencyKeyHash == idempotencyHash,
            cancellationToken).ConfigureAwait(false);
        if (receipt is null)
        {
            return Results.Conflict(new { code = "minutes_version_conflict" });
        }

        if (!string.Equals(receipt.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return Results.Conflict(new { code = "idempotency_key_reused" });
        }

        return await ReceiptResponseAsync(receipt, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IResult> ReceiptResponseAsync(
        MinuteConfirmationReceipt receipt,
        CancellationToken cancellationToken)
    {
        if (!receipt.AdvanceToProposal)
        {
            return ConfirmationWithoutProposalResponse(receipt.MinuteVersionNumber);
        }

        if (receipt.ExternalOperationId is not Guid operationId)
        {
            return Results.Conflict(new { code = "precontract_intent_unavailable" });
        }

        var contract = await dbContext.PreContracts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ExternalOperationId == operationId
                && item.AttendanceId == receipt.AttendanceId
                && item.MinuteVersionId == receipt.MinuteVersionId
                && item.MinuteVersionNumber == receipt.MinuteVersionNumber,
                cancellationToken)
            .ConfigureAwait(false);
        return contract is null
            ? Results.Conflict(new { code = "precontract_intent_unavailable" })
            : ConfirmationResponse(receipt.MinuteVersionNumber, contract, operationId);
    }

    private static MinuteConfirmationReceipt CreateReceipt(
        Guid actorUserId,
        Guid attendanceId,
        Guid minuteVersionId,
        int minuteVersionNumber,
        string idempotencyHash,
        string fingerprint,
        bool advanceToProposal,
        Guid? externalOperationId,
        DateTimeOffset createdAt) =>
        new(
            Guid.NewGuid(),
            actorUserId,
            attendanceId,
            minuteVersionId,
            minuteVersionNumber,
            idempotencyHash,
            fingerprint,
            advanceToProposal,
            externalOperationId,
            createdAt);

    private async Task<MeetingAccess> AuthorizeMeetingAsync(
        HttpContext context,
        Guid attendanceId,
        Guid meetingId,
        CancellationToken cancellationToken)
    {
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session)
        {
            return new MeetingAccess(Results.Unauthorized(), null);
        }

        var outcome = await resourceAuthorization.AuthorizeAsync(
            context,
            new ResourceAuthorizationTarget(
                attendanceId,
                JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords,
                JustinaAdministrationCatalog.ResourceKeys.Meeting,
                meetingId),
            cancellationToken).ConfigureAwait(false);
        var result = ResourceAuthorization.ToHttpResult(outcome);
        return result is null
            ? new MeetingAccess(null, session)
            : new MeetingAccess(result, null);
    }

    private async Task<ApprovedActorRole?> ResolveApprovedRoleAsync(
        ValidatedSession actor,
        CancellationToken cancellationToken)
    {
        var candidates = await ResolveActorRolesAsync(actor).ConfigureAwait(false);
        foreach (var candidate in candidates)
        {
            if (await rolePolicy.IsApprovedAsync(candidate.Name, cancellationToken).ConfigureAwait(false))
            {
                return candidate;
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<ApprovedActorRole>> ResolveActorRolesAsync(ValidatedSession actor)
    {
        var audience = actor.Session.Audience;
        if (audience == IdentityAudiences.Partner)
        {
            return [new ApprovedActorRole("partner", actor.PartnerIdentity is not null)];
        }

        var persistedRoles = await userManager.GetRolesAsync(actor.User).ConfigureAwait(false);
        var knownRoles = persistedRoles
            .Where(role => role is "administrator" or "lawyer" or "commercial")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(role => new ApprovedActorRole(role, true))
            .ToArray();
        return knownRoles;
    }

    private static IResult ToVersionResponse(MinuteVersion version) => Results.Ok(new
    {
        meetingId = version.MeetingId,
        attendanceId = version.AttendanceId,
        version = version.Number,
        state = version.State,
        authoredAt = version.CreatedAt,
        fields = version.Fields.Select(field => new
        {
            field.Name,
            field.Value,
            field.State,
            field.SourceOrigin
        })
    });

    private static IResult ConfirmationResponse(int minuteVersion, PreContract contract, Guid operationId) => Results.Ok(new
    {
        minuteVersion,
        minuteState = MinuteVersionStates.Confirmed,
        preContractState = contract.State,
        operationId,
        reasonCode = contract.State == PreContractStates.Generated ? null : "generation_pending_review"
    });

    private static IResult ConfirmationWithoutProposalResponse(int minuteVersion) => Results.Ok(new
    {
        minuteVersion,
        minuteState = MinuteVersionStates.Confirmed,
        preContractState = "not_requested"
    });

    private static bool TryReadIdempotencyKey(HttpRequest request, out string idempotencyKey)
    {
        var values = request.Headers["Idempotency-Key"];
        idempotencyKey = values.Count == 1 ? values[0]?.Trim() ?? string.Empty : string.Empty;
        return idempotencyKey.Length is > 0 and <= 512 && !idempotencyKey.Contains(',');
    }

    private static string HashText(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool IsTechnicalCode(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= PersistenceValue.CodeLength
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or ':' or '-');

    private sealed record MeetingAccess(IResult? Failure, ValidatedSession? Actor);
    private sealed record ApprovedActorRole(string Name, bool Verified);
}
