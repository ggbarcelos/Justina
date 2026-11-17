using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Leads;

public sealed record RegisterLeadRequest(
    Guid? PartnerId,
    string? Name,
    string? Contact,
    string? Email,
    string? Reason,
    string? Source = null,
    string? PartyKind = null);

public sealed record RegisterLeadResponse(Guid AttendanceId, string Status, string Stage, Guid? AssignedTo, long Version);

public sealed record AttendanceQueueItem(Guid Id, string Stage, string Status, int PendingCount, Guid? AssignedTo, string Temperature, string NextAction, DateTimeOffset? NextActionAt);

public sealed record AttendanceQueueResponse(
    IReadOnlyList<AttendanceQueueItem> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record AttendanceLeadDetails(
    Guid Id,
    Guid PartnerId,
    Guid CreatedByUserId,
    string Name,
    string Contact,
    string Email,
    string Reason,
    string Origin,
    string Source,
    string PartyKind,
    DateTimeOffset CreatedAt);

public sealed record AttendanceHistoryItem(
    Guid Id,
    Guid ActorUserId,
    string Action,
    string ResourceType,
    Guid ResourceId,
    long ResourceVersion,
    DateTimeOffset OccurredAt,
    string? PreviousState,
    string? NewState,
    string? AssignmentMode,
    Guid? PreviousUserId,
    Guid? AssignedUserId);

public sealed record AttendanceDetailResponse(
    Guid Id,
    string Stage,
    string Status,
    int PendingCount,
    Guid? AssignedTo,
    string Temperature,
    string NextAction,
    DateTimeOffset? NextActionAt,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    AttendanceLeadDetails Lead,
    IReadOnlyList<AttendanceHistoryItem> History);

public sealed record AssignmentRequest(Guid? CommercialUserId, long ExpectedVersion);

public sealed record CommercialFollowUpRequest(string? Temperature, string? NextAction, DateTimeOffset? NextActionAt, long ExpectedVersion);

public sealed record CommercialFollowUpResponse(Guid AttendanceId, string Temperature, string NextAction, DateTimeOffset? NextActionAt, long Version);

public sealed record AssignmentResponse(Guid AttendanceId, Guid CommercialUserId, long Version, string Status);

public sealed record AssignmentPolicyRequest(string? Mode, long ExpectedVersion);

public sealed record AssignmentPolicyResponse(string Mode, Guid? CursorUserId, Guid? UpdatedByUserId, long Version, DateTimeOffset UpdatedAt);

/// <summary>Owns HTTP use cases for lead registration, queue/history reads, and assignment.</summary>
public sealed class LeadCommandHandler(
    JustinaDbContext dbContext,
    JustinaAdministrationCatalog catalog,
    JustinaPartnerAccessAuthorizationPolicy partnerAccessPolicy,
    IAssignmentAuthorizationPolicy assignmentAuthorizationPolicy,
    UserManager<AppIdentityUser> userManager,
    TimeProvider timeProvider)
{
    private static readonly PermissionGrant LeadCreateGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        JustinaAdministrationCatalog.ActionKeys.CreateLead);
    private static readonly PermissionGrant LeadReadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        JustinaAdministrationCatalog.ActionKeys.ReadLead);

    public async Task<IResult> RegisterAsync(
        HttpContext context,
        RegisterLeadRequest? request,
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

        var validation = ValidateLead(request, requirePartnerId: actor.Audience == PublicAudience.Internal);
        if (validation is not null)
        {
            return validation;
        }

        var validRequest = request!;
        var partnerId = actor.Audience == PublicAudience.Partner
            ? actor.PartnerIdentity!.PartnerId
            : validRequest.PartnerId!.Value;
        if (actor.Audience == PublicAudience.Partner)
        {
            if (validRequest.PartnerId is Guid requestedPartnerId && requestedPartnerId != partnerId)
            {
                return Results.NotFound();
            }

            if (!catalog.CanGrantToPartner(LeadCreateGrant)
                || !await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, LeadCreateGrant, cancellationToken)
                    .ConfigureAwait(false))
            {
                return Results.Forbid();
            }
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var partnerIsActive = await dbContext.Partners.AsNoTracking()
            .AnyAsync(item => item.Id == partnerId && item.Status == "active", cancellationToken)
            .ConfigureAwait(false);
        if (!partnerIsActive)
        {
            return Results.NotFound();
        }

        // The singleton row serializes concurrent registrations while the rotation cursor is read
        // and advanced. A missing policy is a broken migration, so registration fails closed.
        var policy = await dbContext.AssignmentPolicies
            .FromSql($"SELECT * FROM justina.assignment_policies WHERE id = {AssignmentPolicyEntity.GlobalId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (policy is null)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var now = timeProvider.GetUtcNow();
        var leadId = Guid.NewGuid();
        var attendanceId = Guid.NewGuid();
        Guid? assignedTo = null;
        if (policy.Mode == AssignmentPolicyEntity.RotationMode)
        {
            var eligibleUserIds = assignmentAuthorizationPolicy.IsConfigured
                ? await assignmentAuthorizationPolicy.GetEligibleCommercialUserIdsAsync(cancellationToken).ConfigureAwait(false)
                : Array.Empty<Guid>();
            var lockedCandidateIds = eligibleUserIds.ToHashSet();
            await LockAssignmentCandidatesAsync(eligibleUserIds, cancellationToken).ConfigureAwait(false);
            // Profile/state updates lock identity_users, then admin_users. Re-read after taking
            // those same locks so a concurrent revocation either wins first or waits for this
            // registration to commit.
            eligibleUserIds = assignmentAuthorizationPolicy.IsConfigured
                ? await assignmentAuthorizationPolicy.GetEligibleCommercialUserIdsAsync(cancellationToken).ConfigureAwait(false)
                : Array.Empty<Guid>();
            // A user who became eligible after the initial query was not locked, so defer adding
            // that user to rotation until the next registration rather than assigning unlocked state.
            eligibleUserIds = eligibleUserIds.Where(lockedCandidateIds.Contains).ToArray();
            assignedTo = AssignmentRules.SelectNext(policy.Mode, eligibleUserIds, policy.CursorUserId);
            if (assignedTo is not null)
            {
                policy.AdvanceCursor(assignedTo.Value, actor.AdminUserId, now);
            }

            dbContext.AssignmentEvents.Add(new AssignmentEventEntity(
                attendanceId,
                mode: policy.Mode,
                previousUserId: null,
                assignedUserId: assignedTo,
                actorUserId: actor.AdminUserId,
                attendanceRevision: 1,
                occurredAt: now));
        }

        var lead = new LeadEntity(
            leadId,
            partnerId,
            actor.AdminUserId,
            validRequest.Name!,
            validRequest.Contact!,
            validRequest.Email!,
            validRequest.Reason!,
            actor.Audience == PublicAudience.Internal ? "internal" : "partner",
            now,
            string.IsNullOrWhiteSpace(validRequest.Source) ? LeadSources.Unspecified : validRequest.Source.Trim(),
            string.IsNullOrWhiteSpace(validRequest.PartyKind) ? LeadPartyKinds.Unknown : validRequest.PartyKind.Trim());
        var attendance = new AttendanceEntity(
            attendanceId,
            leadId,
            partnerId,
            actor.AdminUserId,
            assignedTo,
            now);

        dbContext.Leads.Add(lead);
        dbContext.Attendances.Add(attendance);
        dbContext.AttendanceEvents.Add(new AttendanceEvent(
            attendanceId,
            actor.AdminUserId,
            "lead.registered",
            "attendance",
            attendanceId,
            attendance.Revision,
            now,
            newState: attendance.Status));

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return Results.Json(
            new RegisterLeadResponse(attendance.Id, attendance.Status, attendance.Stage, attendance.AssignedToUserId, attendance.Revision),
            statusCode: StatusCodes.Status201Created,
            contentType: "application/json");
    }

    public async Task<IResult> ListAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
        {
            return context.Features.Get<PublicRequestContext>()?.Audience == PublicAudience.Partner
                ? Results.Forbid()
                : Results.Unauthorized();
        }

        if (actor.Audience == PublicAudience.Internal
            && !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (actor.Audience == PublicAudience.Partner
            && (actor.PartnerIdentity is null
                || !catalog.CanGrantToPartner(LeadReadGrant)
                || !await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, LeadReadGrant, cancellationToken)
                    .ConfigureAwait(false)))
        {
            return Results.Forbid();
        }

        if (!TryReadPositiveInteger(context.Request.Query["page"].ToString(), 1, out var page)
            || !TryReadPositiveInteger(context.Request.Query["pageSize"].ToString(), 50, out var pageSize)
            || pageSize > 100
            || page > int.MaxValue / pageSize)
        {
            return InvalidField("page", "Page must be positive and pageSize must be between 1 and 100.");
        }

        var query = dbContext.Attendances.AsNoTracking();
        var stage = context.Request.Query["stage"].ToString().Trim();
        var status = context.Request.Query["status"].ToString().Trim();
        if (!string.IsNullOrEmpty(stage))
        {
            if (stage.Length > PersistenceValue.CodeLength)
            {
                return InvalidField("stage", "Stage is too long.");
            }

            query = query.Where(item => item.Stage == stage);
        }

        if (!string.IsNullOrEmpty(status))
        {
            if (status.Length > PersistenceValue.CodeLength)
            {
                return InvalidField("status", "Status is too long.");
            }

            query = query.Where(item => item.Status == status);
        }

        var temperature = context.Request.Query["temperature"].ToString().Trim();
        if (!string.IsNullOrEmpty(temperature))
        {
            if (!LeadTemperatures.IsValid(temperature))
            {
                return InvalidField("temperature", "Choose a valid lead temperature.");
            }

            query = query.Where(item => item.Temperature == temperature);
        }

        if (context.Request.Query.ContainsKey("partnerId"))
        {
            if (!TryReadOptionalGuid(context.Request.Query["partnerId"].ToString(), out var partnerId))
            {
                return InvalidField("partnerId", "Partner ID must be a valid opaque ID.");
            }

            if (actor.Audience == PublicAudience.Partner && actor.PartnerIdentity?.PartnerId != partnerId)
            {
                return Results.NotFound();
            }

            query = query.Where(item => item.PartnerId == partnerId);
        }

        if (actor.Audience == PublicAudience.Partner)
        {
            query = query.Where(item => item.PartnerId == actor.PartnerIdentity!.PartnerId);
        }

        if (TryReadOptionalGuid(context.Request.Query["assignedToUserId"].ToString(), out var assignedTo))
        {
            query = query.Where(item => item.AssignedToUserId == assignedTo);
        }
        else if (context.Request.Query.ContainsKey("assignedToUserId"))
        {
            return InvalidField("assignedToUserId", "Assigned user ID must be a valid opaque ID.");
        }

        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var orderedQuery = actor.Audience == PublicAudience.Internal
            ? query.OrderBy(item => item.NextActionAt == null)
                .ThenBy(item => item.NextActionAt)
                .ThenByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.Id)
            : query.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id);
        var items = await orderedQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new AttendanceQueueItem(
                item.Id,
                item.Stage,
                item.Status,
                item.PendingCount,
                item.AssignedToUserId,
                item.Temperature,
                actor.Audience == PublicAudience.Partner ? LeadNextActions.None : item.NextAction,
                actor.Audience == PublicAudience.Partner ? null : item.NextActionAt))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(new AttendanceQueueResponse(items, page, pageSize, totalCount));
    }

    public async Task<IResult> GetAsync(HttpContext context, Guid attendanceId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
        {
            return context.Features.Get<PublicRequestContext>()?.Audience == PublicAudience.Partner
                ? Results.NotFound()
                : Results.Unauthorized();
        }

        if (actor.Audience == PublicAudience.Internal
            && !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (actor.Audience == PublicAudience.Partner
            && (actor.PartnerIdentity is null
                || !catalog.CanGrantToPartner(LeadReadGrant)
                || !await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, LeadReadGrant, cancellationToken)
                    .ConfigureAwait(false)))
        {
            return Results.Forbid();
        }

        var attendanceQuery = dbContext.Attendances.AsNoTracking().Where(item => item.Id == attendanceId);
        if (actor.Audience == PublicAudience.Partner)
        {
            attendanceQuery = attendanceQuery.Where(item => item.PartnerId == actor.PartnerIdentity!.PartnerId);
        }

        var attendance = await attendanceQuery.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (attendance is null)
        {
            return Results.NotFound();
        }

        var lead = await dbContext.Leads.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == attendance.LeadId, cancellationToken)
            .ConfigureAwait(false);
        if (lead is null)
        {
            return Results.NotFound();
        }

        var history = await ReadHistoryAsync(
            attendanceId,
            includeCommercialFollowUpEvents: actor.Audience == PublicAudience.Internal,
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(new AttendanceDetailResponse(
            attendance.Id,
            attendance.Stage,
            attendance.Status,
            attendance.PendingCount,
            attendance.AssignedToUserId,
            attendance.Temperature,
            actor.Audience == PublicAudience.Partner ? LeadNextActions.None : attendance.NextAction,
            actor.Audience == PublicAudience.Partner ? null : attendance.NextActionAt,
            attendance.Revision,
            attendance.CreatedAt,
            attendance.UpdatedAt,
            new AttendanceLeadDetails(
                lead.Id,
                lead.PartnerId,
                lead.CreatedByUserId,
                lead.Name,
                lead.Contact,
                lead.Email,
                lead.Reason,
                lead.Origin,
                lead.Source,
                lead.PartyKind,
                lead.CreatedAt),
            history));
    }

    public async Task<IResult> GetHistoryAsync(HttpContext context, Guid attendanceId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
        {
            return context.Features.Get<PublicRequestContext>()?.Audience == PublicAudience.Partner
                ? Results.NotFound()
                : Results.Unauthorized();
        }

        if (actor.Audience == PublicAudience.Internal
            && !await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (actor.Audience == PublicAudience.Partner
            && (actor.PartnerIdentity is null
                || !catalog.CanGrantToPartner(LeadReadGrant)
                || !await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, LeadReadGrant, cancellationToken)
                    .ConfigureAwait(false)))
        {
            return Results.Forbid();
        }

        if (!await dbContext.Attendances.AsNoTracking()
                .AnyAsync(item => item.Id == attendanceId
                    && (actor.Audience != PublicAudience.Partner
                        || item.PartnerId == actor.PartnerIdentity!.PartnerId), cancellationToken)
                .ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        return Results.Ok(await ReadHistoryAsync(
            attendanceId,
            includeCommercialFollowUpEvents: actor.Audience == PublicAudience.Internal,
            cancellationToken).ConfigureAwait(false));
    }

    public async Task<IResult> AssignAsync(
        HttpContext context,
        Guid attendanceId,
        AssignmentRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor))
        {
            return context.Features.Get<PublicRequestContext>()?.Audience == PublicAudience.Partner
                ? Results.Forbid()
                : Results.Unauthorized();
        }

        if (!assignmentAuthorizationPolicy.IsConfigured)
        {
            return AssignmentProfilesNotConfigured();
        }

        if (!await assignmentAuthorizationPolicy.CanManageAssignmentsAsync(actor.AdminUserId, cancellationToken)
                .ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (request?.CommercialUserId is not Guid commercialUserId || commercialUserId == Guid.Empty)
        {
            return InvalidField("commercialUserId", "An active internal commercial user is required.");
        }

        if (request.ExpectedVersion < 1)
        {
            return InvalidField("expectedVersion", "A positive expectedVersion is required.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await LockAssignmentCandidatesAsync([commercialUserId], cancellationToken).ConfigureAwait(false);
        var isEligible = await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(commercialUserId, cancellationToken)
            .ConfigureAwait(false);
        if (!isEligible)
        {
            return Results.Conflict(new { code = "commercial_user_ineligible" });
        }

        var attendance = await dbContext.Attendances.SingleOrDefaultAsync(
            item => item.Id == attendanceId,
            cancellationToken).ConfigureAwait(false);
        if (attendance is null)
        {
            return Results.NotFound();
        }

        if (attendance.Revision != request.ExpectedVersion)
        {
            return Results.Conflict(new { code = "stale_attendance_version" });
        }

        var previousUserId = attendance.AssignedToUserId;
        var previousState = attendance.Status;
        var now = timeProvider.GetUtcNow();
        attendance.Assign(commercialUserId, now);
        dbContext.AssignmentEvents.Add(new AssignmentEventEntity(
            attendanceId,
            AssignmentPolicyEntity.ManualMode,
            previousUserId,
            commercialUserId,
            actor.AdminUserId,
            attendance.Revision,
            now));
        dbContext.AttendanceEvents.Add(new AttendanceEvent(
            attendanceId,
            actor.AdminUserId,
            "assignment.changed",
            "attendance",
            attendanceId,
            attendance.Revision,
            now,
            previousState,
            attendance.Status));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { code = "stale_attendance_version" });
        }

        return Results.Ok(new AssignmentResponse(attendance.Id, commercialUserId, attendance.Revision, attendance.Status));
    }

    public async Task<IResult> ConfigureAssignmentAsync(
        HttpContext context,
        AssignmentPolicyRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor))
        {
            return context.Features.Get<PublicRequestContext>()?.Audience == PublicAudience.Partner
                ? Results.Forbid()
                : Results.Unauthorized();
        }

        if (!assignmentAuthorizationPolicy.IsConfigured)
        {
            return AssignmentProfilesNotConfigured();
        }

        if (!await assignmentAuthorizationPolicy.CanManageAssignmentsAsync(actor.AdminUserId, cancellationToken)
                .ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        if (request is null || request.Mode is not (AssignmentPolicyEntity.ManualMode or AssignmentPolicyEntity.RotationMode))
        {
            return InvalidField("mode", "Mode must be manual or rotation.");
        }

        if (request.ExpectedVersion < 1)
        {
            return InvalidField("expectedVersion", "A positive expectedVersion is required.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var policy = await dbContext.AssignmentPolicies
            .FromSql($"SELECT * FROM justina.assignment_policies WHERE id = {AssignmentPolicyEntity.GlobalId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (policy is null)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (policy.Revision != request.ExpectedVersion)
        {
            return Results.Conflict(new { code = "stale_assignment_policy_version" });
        }

        var now = timeProvider.GetUtcNow();
        policy.Configure(request.Mode, actor.AdminUserId, now);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { code = "stale_assignment_policy_version" });
        }

        return Results.Ok(new AssignmentPolicyResponse(
            policy.Mode,
            policy.CursorUserId,
            policy.UpdatedByUserId,
            policy.Revision,
            policy.UpdatedAt));
    }

    public async Task<IResult> UpdateCommercialFollowUpAsync(
        HttpContext context,
        Guid attendanceId,
        CommercialFollowUpRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor))
        {
            return context.Features.Get<PublicRequestContext>()?.Audience == PublicAudience.Partner
                ? Results.Forbid()
                : Results.Unauthorized();
        }

        if (!assignmentAuthorizationPolicy.IsConfigured
            || request is null
            || !LeadTemperatures.IsValid(request.Temperature)
            || !LeadNextActions.IsValid(request.NextAction)
            || request.ExpectedVersion < 1
            || ((request.NextAction == LeadNextActions.None) != (request.NextActionAt is null)))
        {
            return InvalidField("commercialFollowUp", "A valid temperature, next action, date and positive expected version are required.");
        }

        var isAdministrator = await assignmentAuthorizationPolicy
            .CanManageAssignmentsAsync(actor.AdminUserId, cancellationToken)
            .ConfigureAwait(false);
        var isCommercial = await assignmentAuthorizationPolicy
            .IsEligibleCommercialAsync(actor.AdminUserId, cancellationToken)
            .ConfigureAwait(false);
        if (!isAdministrator && !isCommercial)
        {
            return Results.Forbid();
        }

        var attendance = await dbContext.Attendances
            .SingleOrDefaultAsync(item => item.Id == attendanceId, cancellationToken)
            .ConfigureAwait(false);
        if (attendance is null)
        {
            return Results.NotFound();
        }

        if (!isAdministrator && attendance.AssignedToUserId != actor.AdminUserId)
        {
            return Results.Forbid();
        }

        if (attendance.Revision != request.ExpectedVersion)
        {
            return Results.Conflict(new { code = "stale_attendance_version" });
        }

        var requestedNextActionAt = request.NextActionAt?.ToUniversalTime();
        if (attendance.Temperature == request.Temperature
            && attendance.NextAction == request.NextAction
            && attendance.NextActionAt == requestedNextActionAt)
        {
            return Results.Ok(new CommercialFollowUpResponse(
                attendance.Id,
                attendance.Temperature,
                attendance.NextAction,
                attendance.NextActionAt,
                attendance.Revision));
        }

        var previousState = FollowUpState(attendance.Temperature, attendance.NextAction, attendance.NextActionAt);
        var now = timeProvider.GetUtcNow();
        attendance.UpdateCommercialFollowUp(request.Temperature!, request.NextAction!, requestedNextActionAt, now);
        var newState = FollowUpState(attendance.Temperature, attendance.NextAction, attendance.NextActionAt);
        dbContext.AttendanceEvents.Add(new AttendanceEvent(
            attendanceId,
            actor.AdminUserId,
            "lead.follow_up.updated",
            "attendance",
            attendanceId,
            attendance.Revision,
            now,
            previousState,
            newState));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { code = "stale_attendance_version" });
        }

        return Results.Ok(new CommercialFollowUpResponse(
            attendance.Id,
            attendance.Temperature,
            attendance.NextAction,
            attendance.NextActionAt,
            attendance.Revision));
    }

    private static string FollowUpState(string temperature, string nextAction, DateTimeOffset? nextActionAt) =>
        $"{temperature}:{nextAction}:{(nextActionAt is null ? "none" : nextActionAt.Value.ToUniversalTime().ToString("yyyyMMddTHHmmssZ"))}";

    private async Task<IReadOnlyList<AttendanceHistoryItem>> ReadHistoryAsync(
        Guid attendanceId,
        bool includeCommercialFollowUpEvents,
        CancellationToken cancellationToken)
    {
        var eventsQuery = dbContext.AttendanceEvents.AsNoTracking()
            .Where(item => item.AttendanceId == attendanceId);
        if (!includeCommercialFollowUpEvents)
        {
            eventsQuery = eventsQuery.Where(item => item.Action != "lead.follow_up.updated");
        }

        var attendanceEvents = await eventsQuery
            .Select(item => new AttendanceHistoryItem(
                item.Id,
                item.ActorUserId,
                item.Action,
                item.ResourceType,
                item.ResourceId,
                item.ResourceVersion,
                item.OccurredAt,
                item.PreviousState,
                item.NewState,
                null,
                null,
                null))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var assignmentEvents = await dbContext.AssignmentEvents.AsNoTracking()
            .Where(item => item.AttendanceId == attendanceId)
            .Select(item => new AttendanceHistoryItem(
                item.Id,
                item.ActorUserId,
                "assignment.changed",
                "attendance",
                item.AttendanceId,
                item.AttendanceRevision,
                item.OccurredAt,
                null,
                item.AssignedUserId == null ? "awaiting_assignment" : "assigned",
                item.Mode,
                item.PreviousUserId,
                item.AssignedUserId))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        return attendanceEvents.Concat(assignmentEvents)
            .OrderBy(item => item.OccurredAt)
            .ThenBy(item => item.Id)
            .ToArray();
    }

    private async Task LockAssignmentCandidatesAsync(
        IReadOnlyCollection<Guid> candidateAdminUserIds,
        CancellationToken cancellationToken)
    {
        if (candidateAdminUserIds.Count == 0)
        {
            return;
        }

        var candidates = await dbContext.Users.AsNoTracking()
            .Where(item => candidateAdminUserIds.Contains(item.AdminUserId))
            .Select(item => new { item.Id, item.AdminUserId })
            .OrderBy(item => item.Id)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var identityUserIds = candidates.Select(item => item.Id).Distinct().Order().ToArray();
        var adminUserIds = candidates.Select(item => item.AdminUserId).Distinct().Order().ToArray();

        // Match the global order in PatchInternalUserHandler and
        // PatchInternalUserProfilesHandler: identity users first, then admin users, each sorted.
        await dbContext.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value"
                FROM justina.identity_users
                WHERE "Id" = ANY({identityUserIds})
                ORDER BY "Id"
                FOR UPDATE
                """)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM justina.admin_users
                WHERE id = ANY({adminUserIds})
                ORDER BY id
                FOR UPDATE
                """)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private IResult? ValidateLead(RegisterLeadRequest? request, bool requirePartnerId)
    {
        if (request is null)
        {
            return InvalidField("body", "A valid lead request is required.");
        }

        if (request.PartnerId == Guid.Empty || (requirePartnerId && request.PartnerId is null))
        {
            return InvalidField("partnerId", "A valid partner is required before an attendance can be registered.");
        }

        if (!IsValidRequiredText(request.Name, 256))
        {
            return InvalidField("name", "Name is required and must be at most 256 characters.");
        }

        if (!IsValidRequiredText(request.Contact, 256))
        {
            return InvalidField("contact", "Contact is required and must be at most 256 characters.");
        }

        if (!IsValidEmail(request.Email))
        {
            return InvalidField("email", "A valid contact email is required.");
        }

        if (!IsValidRequiredText(request.Reason, 4000))
        {
            return InvalidField("reason", "Reason is required and must be at most 4000 characters.");
        }

        if (request.Source is not null && !LeadSources.IsValid(request.Source.Trim()))
        {
            return InvalidField("source", "Choose a valid lead source.");
        }

        if (request.PartyKind is not null && !LeadPartyKinds.IsValid(request.PartyKind.Trim()))
        {
            return InvalidField("partyKind", "Choose individual, company or unknown.");
        }

        return null;
    }

    private static bool IsValidRequiredText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Trim().Length <= maxLength;

    private static bool IsValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email)
        && email.Trim().Length <= 320
        && System.Net.Mail.MailAddress.TryCreate(email.Trim(), out var address)
        && string.Equals(address.Address, email.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool TryGetActor(HttpContext context, out RequestActor actor)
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

        actor = new RequestActor(validated.User.AdminUserId, audience.Value, validated.PartnerIdentity, validated.User);
        return true;
    }

    private static bool TryGetInternalActor(HttpContext context, out RequestActor actor)
    {
        if (TryGetActor(context, out actor) && actor.Audience == PublicAudience.Internal)
        {
            return true;
        }

        actor = default!;
        return false;
    }

    private static bool TryReadPositiveInteger(string value, int defaultValue, out int result)
    {
        if (string.IsNullOrEmpty(value))
        {
            result = defaultValue;
            return true;
        }

        return int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out result)
            && result > 0;
    }

    private static bool TryReadOptionalGuid(string value, out Guid result)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = Guid.Empty;
            return false;
        }

        return Guid.TryParse(value, out result) && result != Guid.Empty;
    }

    private static IResult AssignmentProfilesNotConfigured() => Results.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "Assignment profiles are not configured.",
        extensions: new Dictionary<string, object?> { ["code"] = "assignment_profiles_not_configured" });

    private static IResult InvalidField(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private sealed record RequestActor(
        Guid AdminUserId,
        PublicAudience Audience,
        PartnerSessionIdentity? PartnerIdentity,
        AppIdentityUser IdentityUser);
}
