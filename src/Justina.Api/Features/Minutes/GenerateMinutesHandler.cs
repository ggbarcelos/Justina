using System.Security.Cryptography;
using System.Text;
using Justina.Api.Features.Access;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.Features.Minutes;

public sealed record MinutesAiRequest(
    Guid OperationId,
    Guid AttendanceId,
    Guid MeetingId,
    long RequestedVersion,
    Guid SourceId,
    string SourceOrigin,
    string ContentType,
    string ContentReference);

public sealed record MinutesAiFieldProposal(string Name, string? Value);

public sealed record MinutesAiResponse(IReadOnlyList<MinutesAiFieldProposal> Fields);

/// <summary>Replaceable boundary for a minutes-generation provider. The default is deliberately disabled.</summary>
public interface IMinutesAiTransport
{
    Task<MinutesAiResponse> GenerateAsync(MinutesAiRequest request, CancellationToken cancellationToken);
}

public sealed class UnavailableMinutesAiTransport : IMinutesAiTransport
{
    public Task<MinutesAiResponse> GenerateAsync(MinutesAiRequest request, CancellationToken cancellationToken) =>
        Task.FromException<MinutesAiResponse>(new InvalidOperationException("Minutes AI transport is not configured."));
}

/// <summary>
/// Selects purposes approved for automatic minutes generation. No production purpose has been
/// approved, so the default denies every purpose. Tests may install a synthetic policy.
/// </summary>
public interface IMinutesGenerationPurposePolicy
{
    ValueTask<bool> IsApprovedAsync(string purpose, CancellationToken cancellationToken);
}

public sealed class FailClosedMinutesGenerationPurposePolicy : IMinutesGenerationPurposePolicy
{
    public ValueTask<bool> IsApprovedAsync(string purpose, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(false);
    }
}

/// <summary>Determines whether a verified actor role may authorize automatic minutes generation.</summary>
public interface IMinutesGenerationRolePolicy
{
    ValueTask<bool> IsApprovedAsync(string actorRole, CancellationToken cancellationToken);
}

/// <summary>No meeting-authorization role has been approved for AI processing.</summary>
public sealed class FailClosedMinutesGenerationRolePolicy : IMinutesGenerationRolePolicy
{
    public ValueTask<bool> IsApprovedAsync(string actorRole, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(false);
    }
}

public static class MinutesFeature
{
    public static IServiceCollection AddMinutesFeature(this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<IMinutesAiTransport, UnavailableMinutesAiTransport>();
        services.TryAddScoped<IMinutesGenerationPurposePolicy, FailClosedMinutesGenerationPurposePolicy>();
        services.TryAddScoped<IMinutesGenerationRolePolicy, FailClosedMinutesGenerationRolePolicy>();
        services.AddScoped<GenerateMinutesHandler>();
        return services;
    }
}

/// <summary>Queues minutes-generation intent and processes it only while both persisted gates remain current.</summary>
public sealed class GenerateMinutesHandler(
    JustinaDbContext dbContext,
    ResourceAuthorization resourceAuthorization,
    IMinutesGenerationPurposePolicy purposePolicy,
    IMinutesGenerationRolePolicy rolePolicy,
    IMinutesAiTransport aiTransport,
    TimeProvider timeProvider,
    ILogger<GenerateMinutesHandler> logger)
{
    public const string OperationType = "minutes.generate";
    private const int BatchSize = 16;
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>Persists an intent only when the caller, current source authorization, and AI action are allowed.</summary>
    public async Task<IResult> EnqueueAsync(
        HttpContext context,
        Guid attendanceId,
        Guid meetingId,
        long version,
        CancellationToken cancellationToken)
    {
        if (attendanceId == Guid.Empty || meetingId == Guid.Empty || version <= 0)
        {
            return Results.BadRequest();
        }

        var authorization = await resourceAuthorization.AuthorizeAsync(
            context,
            new ResourceAuthorizationTarget(
                attendanceId,
                JustinaAdministrationCatalog.ActionKeys.GenerateMinutes,
                JustinaAdministrationCatalog.ResourceKeys.AiWorkflow,
                meetingId),
            cancellationToken).ConfigureAwait(false);
        var authorizationResult = ResourceAuthorization.ToHttpResult(authorization);
        if (authorizationResult is not null)
        {
            return authorizationResult;
        }

        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session
            || context.Features.Get<Justina.Api.Infrastructure.Http.PublicRequestContext>()?.Audience
                != Justina.Api.Infrastructure.Http.PublicAudience.Internal)
        {
            return Results.Unauthorized();
        }

        var meeting = await dbContext.Meetings.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == meetingId && item.AttendanceId == attendanceId, cancellationToken)
            .ConfigureAwait(false);
        if (meeting is null)
        {
            return Results.NotFound();
        }

        var source = await ResolveAuthorizedSourceAsync(meetingId, attendanceId, version, fingerprint: null, cancellationToken)
            .ConfigureAwait(false);
        if (source is null)
        {
            return Results.Conflict(new { code = "minutes_generation_not_authorized" });
        }

        var fingerprint = ComputeRequestFingerprint(
            attendanceId,
            meetingId,
            source.Content.Id,
            source.Authorization.Id,
            source.Authorization.ActorRole,
            version,
            source.Authorization.Purpose);
        var existing = await dbContext.ExternalOperations.SingleOrDefaultAsync(operation =>
                operation.OperationType == OperationType
                && operation.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
                && operation.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow
                && operation.ResourceId == meetingId
                && operation.ResourceVersion == version,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.RequestedByUserId == session.User.Id && existing.MatchesRequestFingerprint(fingerprint)
                ? Accepted(existing.Id)
                : Results.Conflict(new { code = "minutes_generation_already_requested" });
        }

        var now = timeProvider.GetUtcNow();
        var operation = new ExternalOperation(
            attendanceId,
            OperationType,
            session.User.Id,
            JustinaAdministrationCatalog.ActionKeys.GenerateMinutes,
            JustinaAdministrationCatalog.ResourceKeys.AiWorkflow,
            meetingId,
            version,
            $"minutes-generate:{meetingId:N}:{version}",
            fingerprint,
            now);
        dbContext.ExternalOperations.Add(operation);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Accepted(operation.Id);
        }
        catch (DbUpdateException)
        {
            dbContext.ChangeTracker.Clear();
            var concurrent = await dbContext.ExternalOperations.AsNoTracking().SingleOrDefaultAsync(item =>
                    item.OperationType == OperationType
                    && item.Action == JustinaAdministrationCatalog.ActionKeys.GenerateMinutes
                    && item.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow
                    && item.ResourceId == meetingId
                    && item.ResourceVersion == version,
                cancellationToken).ConfigureAwait(false);
            return concurrent is not null
                && concurrent.RequestedByUserId == session.User.Id
                && concurrent.MatchesRequestFingerprint(fingerprint)
                ? Accepted(concurrent.Id)
                : Results.Conflict(new { code = "minutes_generation_already_requested" });
        }
    }

    /// <summary>Claims due generation intents and reauthorizes each one immediately before any AI transport call.</summary>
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

    private async Task<Claim?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var operation = await dbContext.ExternalOperations
            .FromSql($"""
                SELECT * FROM justina.external_operations
                WHERE operation_type = {OperationType}
                    AND action = {JustinaAdministrationCatalog.ActionKeys.GenerateMinutes}
                    AND (
                        (state IN ('Pending', 'Unknown') AND next_attempt_at <= {now})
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

        var lease = operation.BeginAttempt(Guid.NewGuid(), now, LeaseDuration);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new Claim(operation, lease);
    }

    private async Task ProcessClaimedAsync(Claim claim, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.Meetings.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == claim.Operation.ResourceId
                && item.AttendanceId == claim.Operation.AttendanceId,
                cancellationToken).ConfigureAwait(false);
        if (meeting is null
            || !await dbContext.MeetingOccurrences.AsNoTracking()
                .AnyAsync(item => item.MeetingId == meeting.Id, cancellationToken).ConfigureAwait(false))
        {
            await ScheduleRetryAsync(claim, "minutes_generation.meeting_unavailable", cancellationToken).ConfigureAwait(false);
            return;
        }

        var actorAdminUserId = await dbContext.Users.AsNoTracking()
            .Where(user => user.Id == claim.Operation.RequestedByUserId)
            .Select(user => (Guid?)user.AdminUserId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (actorAdminUserId is null || actorAdminUserId == Guid.Empty)
        {
            await ScheduleRetryAsync(claim, "minutes_generation.actor_unavailable", cancellationToken).ConfigureAwait(false);
            return;
        }

        // These are deliberately the last persisted authorization reads before the external side effect.
        var permission = await resourceAuthorization.ReauthorizeExternalOperationAsync(
            claim.Operation,
            cancellationToken).ConfigureAwait(false);
        if (permission != ResourceAuthorizationOutcome.Allowed)
        {
            await ScheduleRetryAsync(claim, "minutes_generation.permission_denied", cancellationToken).ConfigureAwait(false);
            return;
        }

        var source = await ResolveAuthorizedSourceAsync(
            meeting.Id,
            meeting.AttendanceId,
            claim.Operation.ResourceVersion,
            claim.Operation.RequestFingerprint,
            cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            await ScheduleRetryAsync(claim, "minutes_generation.authorization_unavailable", cancellationToken).ConfigureAwait(false);
            return;
        }

        MinutesAiResponse response;
        try
        {
            // Keep both checks adjacent to the transport call; the queued request itself grants no authority.
            response = await aiTransport.GenerateAsync(
                new MinutesAiRequest(
                    claim.Operation.Id,
                    meeting.AttendanceId,
                    meeting.Id,
                    claim.Operation.ResourceVersion,
                    source.Content.Id,
                    source.Content.SourceOrigin,
                    source.Content.ContentType,
                    source.Content.ContentReference),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            await ScheduleRetryAsync(claim, "minutes_generation.transport_failed", cancellationToken).ConfigureAwait(false);
            logger.LogWarning(
                "Minutes generation remains pending with category {FailureCategory}.",
                "minutes_generation.transport_failed");
            return;
        }

        if (response?.Fields is null || response.Fields.Count == 0)
        {
            await ScheduleRetryAsync(claim, "minutes_generation.empty_response", cancellationToken).ConfigureAwait(false);
            return;
        }

        var generatedAt = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var minute = await dbContext.Minutes
            .Include(item => item.Versions)
            .ThenInclude(version => version.Fields)
            .SingleOrDefaultAsync(item => item.MeetingId == meeting.Id, cancellationToken)
            .ConfigureAwait(false);
        if (minute is null)
        {
            minute = Minute.Create(meeting.AttendanceId, meeting.Id, generatedAt);
            dbContext.Minutes.Add(minute);
        }

        var fields = response.Fields.Select(field => MinuteField.Create(
            field.Name,
            field.Value,
            MinuteFieldStates.Proposed,
            "ai",
            source.Content.Id,
            actorAdminUserId.Value,
            generatedAt)).ToArray();
        minute.AddVersion(fields, actorAdminUserId.Value, generatedAt);
        claim.Operation.Complete(claim.Lease, generatedAt);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<MinutesGenerationSource?> ResolveAuthorizedSourceAsync(
        Guid meetingId,
        Guid attendanceId,
        long version,
        string? fingerprint,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from meeting in dbContext.Meetings.AsNoTracking()
            join authorization in dbContext.ContentUseAuthorizations.AsNoTracking()
                on meeting.Id equals authorization.MeetingId
            join content in dbContext.MeetingContents.AsNoTracking()
                on new { authorization.SourceId, authorization.MeetingId }
                equals new { SourceId = content.Id, content.MeetingId }
            where meeting.Id == meetingId && meeting.AttendanceId == attendanceId
            select new MinutesGenerationSource(
                content,
                authorization))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var eligible = new List<MinutesGenerationSource>();
        foreach (var source in rows)
        {
            var authorization = source.Authorization;
            if (authorization.ActorUserId == Guid.Empty
                || string.IsNullOrWhiteSpace(authorization.ActorRole)
                || !authorization.ActorRoleVerified
                || string.IsNullOrWhiteSpace(authorization.EvidenceReference)
                || string.IsNullOrWhiteSpace(authorization.Purpose)
                || !MinuteRules.IsUsableTranscriptSource(
                    source.Content.SourceOrigin,
                    source.Content.ContentType,
                    source.Content.ContentReference))
            {
                continue;
            }

            bool rolePolicyApproved;
            bool purposePolicyApproved;
            try
            {
                rolePolicyApproved = await rolePolicy.IsApprovedAsync(
                    authorization.ActorRole,
                    cancellationToken).ConfigureAwait(false);
                purposePolicyApproved = await purposePolicy.IsApprovedAsync(
                    authorization.Purpose,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // A missing or unavailable policy cannot authorize sending persisted meeting content.
                continue;
            }

            if (!MinuteRules.CanGenerateAutomatically(
                    authorization,
                    meetingId,
                    source.Content.Id,
                    authorization.Purpose,
                    rolePolicyApproved,
                    purposePolicyApproved,
                    hasGenerateMinutesPermission: true,
                    sourceOrigin: source.Content.SourceOrigin,
                    sourceAvailable: true,
                    now: timeProvider.GetUtcNow()))
            {
                continue;
            }

            var sourceFingerprint = ComputeRequestFingerprint(
                attendanceId,
                meetingId,
                source.Content.Id,
                authorization.Id,
                authorization.ActorRole,
                version,
                authorization.Purpose);
            if (fingerprint is null || string.Equals(sourceFingerprint, fingerprint, StringComparison.Ordinal))
            {
                eligible.Add(source);
            }
        }

        return eligible.Count == 1 ? eligible[0] : null;
    }

    private async Task ScheduleRetryAsync(Claim claim, string failureCode, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        claim.Operation.ScheduleRetry(claim.Lease, now, now.Add(RetryDelay), failureCode);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string ComputeRequestFingerprint(
        Guid attendanceId,
        Guid meetingId,
        Guid sourceId,
        Guid authorizationId,
        string actorRole,
        long version,
        string purpose)
    {
        var canonical = $"{attendanceId:D}\n{meetingId:D}\n{sourceId:D}\n{authorizationId:D}\n{actorRole}\n{version}\n{purpose}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static IResult Accepted(Guid operationId) => Results.Accepted(value: new
    {
        operationId,
        state = "pending"
    });

    private sealed record Claim(ExternalOperation Operation, ExternalOperationLease Lease);
    private sealed record MinutesGenerationSource(MeetingContent Content, ContentUseAuthorization Authorization);
}
