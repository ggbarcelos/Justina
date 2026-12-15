using Justina.Api.Features.ContractExtraction;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Features.Documents;
using Microsoft.AspNetCore.Http.Features;
using System.Security.Cryptography;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Messaging;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using System.Net.Mail;

namespace Justina.Api.Features.Leads;

public sealed record RegisterLeadRequest(
    Guid? PartnerId,
    string? Name,
    string? Contact,
    string? Email,
    string? Reason,
    string? Source = null,
    string? PartyKind = null,
    string? TaxIdentifier = null,
    string? LegalName = null,
    string? Temperature = null);

public sealed record RegisterLeadResponse(Guid AttendanceId, string Status, string Stage, Guid? AssignedTo, long Version);

public sealed record AttendanceQueueItem(Guid Id, string Stage, string Status, int PendingCount, Guid? AssignedTo,
    Guid? MeetingParticipantUserId, string? MeetingParticipantName,
    string Temperature, string LeadName, string PartnerName, string MeetingRequestStatus,
    DateTimeOffset? MeetingRequestedAt, DateTimeOffset? MeetingScheduledAt, string? MeetingUrl,
    DateTimeOffset CreatedAt, long Version, string DiagnosisStatus = "awaiting_contract", bool CanDelete = false);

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
    string? TaxIdentifier,
    string? LegalName,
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
    IReadOnlyList<AttendanceHistoryItem> History,
    string MeetingRequestStatus,
    DateTimeOffset? MeetingRequestedAt,
    DateTimeOffset? MeetingScheduledAt,
    string? MeetingTimeZoneId,
    string? MeetingUrl,
    bool IsDeleted,
    string DiagnosisStatus = "awaiting_contract");

public sealed record AssignmentRequest(Guid? CommercialUserId, long ExpectedVersion);

public sealed record CommercialFollowUpRequest(string? Temperature, string? NextAction, DateTimeOffset? NextActionAt, long ExpectedVersion);

public sealed record CommercialFollowUpResponse(Guid AttendanceId, string Temperature, string NextAction, DateTimeOffset? NextActionAt, long Version);

public sealed record AssignmentResponse(Guid AttendanceId, Guid CommercialUserId, long Version, string Status);

public sealed record AssignmentPolicyRequest(string? Mode, long ExpectedVersion);

public sealed record AssignmentPolicyResponse(string Mode, Guid? CursorUserId, Guid? UpdatedByUserId, long Version, DateTimeOffset UpdatedAt);
public sealed record LeadEditRequest(string? Name, string? Contact, string? Email, string? Reason, string? Source, long ExpectedVersion);
public sealed record LeadEditResponse(Guid AttendanceId, long Version);
public sealed record MeetingRequestVersionRequest(long ExpectedVersion);
public sealed record MeetingRequestForwardRequest(Guid ParticipantUserId, long ExpectedVersion);
public sealed record MeetingTimeSuggestionRequest(DateTimeOffset At);
public sealed record MeetingRequestCreateRequest(IReadOnlyList<MeetingTimeSuggestionRequest>? Suggestions, string? TimeZoneId, long ExpectedVersion);
public sealed record MeetingRequestScheduleRequest(Guid SelectedOptionId, string? MeetingUrl, long ExpectedVersion);
public sealed record MeetingRequestOptionSummary(Guid Id, int Position, DateTimeOffset ProposedAt, string TimeZoneId, bool IsSelected);
public sealed record MeetingRequestParticipantSummary(Guid ParticipantUserId, string Name);
public sealed record MeetingRequestSummary(
    Guid AttendanceId,
    string LeadName,
    string LeadEmail,
    string PartnerName,
    string? RequesterContactName,
    string? RequesterContactEmail,
    string MeetingRequestStatus,
    DateTimeOffset MeetingRequestedAt,
    Guid? AssignedTo,
    Guid? MeetingParticipantUserId,
    string? MeetingParticipantName,
    long Version,
    IReadOnlyList<MeetingRequestOptionSummary> Suggestions,
    bool CanManageParticipant = false,
    bool CanSchedule = false);

/// <summary>Owns HTTP use cases for lead registration, queue/history reads, and assignment.</summary>
public sealed class LeadCommandHandler(
    JustinaDbContext dbContext,
    JustinaAdministrationCatalog catalog,
    JustinaPartnerAccessAuthorizationPolicy partnerAccessPolicy,
    IAssignmentAuthorizationPolicy assignmentAuthorizationPolicy,
    UserManager<AppIdentityUser> userManager,
    TimeProvider timeProvider,
    NotificationDispatcher notificationDispatcher,
    LeadCrmRealtimePublisher realtimePublisher,
    IdentityMessageEnvelopeProtector messageEnvelopeProtector,
    IConfiguration configuration,
    LeadRegistrationDocuments registrationDocuments)
{
    private static readonly TimeSpan MeetingRequestDuration = TimeSpan.FromMinutes(60);
    private static readonly PermissionGrant LeadCreateGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        JustinaAdministrationCatalog.ActionKeys.CreateLead);
    private static readonly PermissionGrant LeadReadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        JustinaAdministrationCatalog.ActionKeys.ReadLead);

    private const long MaximumRegistrationBytes = 48 * 1024 * 1024;
    private static readonly JsonSerializerOptions RegistrationJson = new(JsonSerializerDefaults.Web);

    public async Task<IResult> RegisterRequestAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
            return Results.Unauthorized();

        if (actor.Audience == PublicAudience.Partner && !context.Request.HasFormContentType
            && context.RequestServices.GetService<HistoricalCrmFixtures>() is null)
            return InvalidField("contract", "Anexe o contrato bancário para cadastrar o lead.");

        try
        {
            if (!context.Request.HasFormContentType)
            {
                if (!context.Request.HasJsonContentType())
                    return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
                var request = await context.Request.ReadFromJsonAsync<RegisterLeadRequest>(cancellationToken);
                return await RegisterAsync(context, request, cancellationToken);
            }

            if (!Guid.TryParseExact(context.Request.Headers["Idempotency-Key"].ToString(), "N", out var key))
                return InvalidField("Idempotency-Key", "A chave de envio é obrigatória.");
            if (context.Request.ContentLength > MaximumRegistrationBytes)
                return InvalidField("other", "O tamanho total dos documentos ultrapassa o limite de 47 MB.");
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaximumRegistrationBytes;

            var form = await context.Request.ReadFormAsync(cancellationToken);
            var requestData = JsonSerializer.Deserialize<RegisterLeadRequest>(form["lead"].ToString(), RegistrationJson);
            var documents = await LeadRegistrationDocuments.ValidateAsync(form.Files, configuration, cancellationToken);
            if (documents.Error is not null)
                return documents.Error;

            return await RegisterAsync(context, requestData, cancellationToken, documents.Files, key);
        }
        catch (JsonException)
        {
            return InvalidField("lead", "Os dados do lead são inválidos.");
        }
        catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException or EndOfStreamException)
        {
            return InvalidField("contract", "Não foi possível ler os arquivos. Confira os PDFs e o limite total de 47 MB.");
        }
    }

    private async Task<IResult> RegisterAsync(
        HttpContext context,
        RegisterLeadRequest? request,
        CancellationToken cancellationToken,
        IReadOnlyList<LeadRegistrationFile>? files = null,
        Guid registrationKey = default)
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

        var validation = ValidateLead(
            request,
            requirePartnerId: actor.Audience == PublicAudience.Internal,
            requirePartnerTemperature: actor.Audience == PublicAudience.Partner);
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

        if (files is not null && actor.Audience == PublicAudience.Partner)
        {
            var uploadGrant = new PermissionGrant(JustinaAdministrationCatalog.ModuleKeys.Documents,
                JustinaAdministrationCatalog.ResourceKeys.Document, JustinaAdministrationCatalog.ActionKeys.UploadDocument);
            if (!catalog.CanGrantToPartner(uploadGrant)
                || !await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, uploadGrant, cancellationToken))
                return Results.Forbid();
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

        string? keyHash = null;
        string? fingerprint = null;
        if (files is not null)
        {
            keyHash = DocumentEntity.HashIdempotencyKey($"lead-registration:{registrationKey:N}");
            fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Lead = validRequest,
                Files = files.Select(file => new { file.Category, file.Checksum })
            }, RegistrationJson)));
            var previous = await (from document in dbContext.Documents.AsNoTracking()
                join existing in dbContext.Attendances.AsNoTracking() on document.AttendanceId equals existing.Id
                where document.UploadedByUserId == actor.AdminUserId && document.IdempotencyKeyHash == keyHash
                select new { document.RequestFingerprint, Attendance = existing })
                .SingleOrDefaultAsync(cancellationToken);

            if (previous is not null)
                return previous.RequestFingerprint == fingerprint && previous.Attendance.PartnerId == partnerId
                    ? RegistrationCreated(previous.Attendance)
                    : Results.Conflict(new { code = "idempotency_key_reused" });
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
            validRequest.PartyKind!.Trim(),
            validRequest.TaxIdentifier!.Trim(),
            string.IsNullOrWhiteSpace(validRequest.LegalName) ? null : validRequest.LegalName.Trim());
        var attendance = new AttendanceEntity(
            attendanceId,
            leadId,
            partnerId,
            actor.AdminUserId,
            assignedTo,
            now,
            string.IsNullOrWhiteSpace(validRequest.Temperature)
                ? LeadTemperatures.Unclassified
                : validRequest.Temperature.Trim());

        dbContext.Leads.Add(lead);
        dbContext.Attendances.Add(attendance);
        var registrationEvent = new AttendanceEvent(
            attendanceId,
            actor.AdminUserId,
            "lead.registered",
            "attendance",
            attendanceId,
            attendance.Revision,
            now,
            newState: attendance.Status);
        dbContext.AttendanceEvents.Add(registrationEvent);

        if (files is not null)
        {
            var uploadError = await registrationDocuments.StoreAsync(attendance.Id, actor.AdminUserId, files,
                keyHash!, fingerprint!, cancellationToken);
            if (uploadError is not null)
                return uploadError;
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var registrationRecipients = assignedTo is Guid assignedUser
            ? new[] { assignedUser }
            : await assignmentAuthorizationPolicy.GetEligibleCommercialUserIdsAsync(cancellationToken).ConfigureAwait(false);
        await EnqueueInternalPushesAsync(registrationEvent, registrationRecipients, actor.IdentityUser.Id, "lead.registered", cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishChangedAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken).ConfigureAwait(false);

        return RegistrationCreated(attendance);
    }

    private static IResult RegistrationCreated(AttendanceEntity attendance) =>
        Results.Json(new RegisterLeadResponse(attendance.Id, attendance.Status, attendance.Stage,
            attendance.AssignedToUserId, attendance.Revision), statusCode: StatusCodes.Status201Created);

    private IQueryable<ContractExtractionEntity> OrderedContracts() =>
        dbContext.ContractExtractions.Where(e => e.Document.Category != "statement")
            .OrderBy(e => e.Status == ContractExtractionEntity.Processing ? 0 :
                e.Status == ContractExtractionEntity.Pending ? 1 :
                dbContext.ContractReviewRevisions.Any(r => r.DocumentId == e.DocumentId && r.Completed) ? 4 :
                e.Status == ContractExtractionEntity.Failed ? 2 : 3)
            .ThenByDescending(e => e.Document.UploadedAt).ThenByDescending(e => e.DocumentId);

    private IQueryable<string> DiagnosisStatuses(Guid attendanceId) =>
        from extraction in OrderedContracts()
        where extraction.Document.AttendanceId == attendanceId
        select dbContext.ContractReviewRevisions.Any(review => review.DocumentId == extraction.DocumentId && review.Completed)
            ? "review_completed" : extraction.Status;

    public async Task<IResult> ListAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor))
        {
            return context.Features.Get<PublicRequestContext>()?.Audience == PublicAudience.Partner
                ? Results.Forbid()
                : Results.Unauthorized();
        }

        if (actor.Audience == PublicAudience.Internal
            && !await CanViewLeadCrmAsync(actor, cancellationToken).ConfigureAwait(false))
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

        var canDelete = actor.Audience == PublicAudience.Internal &&
            await userManager.IsInRoleAsync(actor.IdentityUser, "administrator");
        var query = dbContext.Attendances.AsNoTracking().Where(item => !item.IsDeleted);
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
        var orderedQuery = query.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id);
        var contracts = OrderedContracts();
        var items = await (from attendance in orderedQuery.Skip((page - 1) * pageSize).Take(pageSize)
            join lead in dbContext.Leads.AsNoTracking() on attendance.LeadId equals lead.Id
            join partner in dbContext.Partners.AsNoTracking() on attendance.PartnerId equals partner.Id
            join participantRow in dbContext.AdminUsers.AsNoTracking() on attendance.MeetingParticipantUserId equals participantRow.Id into participantJoin
            from participant in participantJoin.DefaultIfEmpty()
            select new AttendanceQueueItem(
                attendance.Id,
                attendance.Stage,
                attendance.Status,
                attendance.PendingCount,
                attendance.AssignedToUserId,
                actor.Audience == PublicAudience.Internal ? attendance.MeetingParticipantUserId : null,
                actor.Audience == PublicAudience.Internal && participant != null ? participant.DisplayName : null,
                attendance.Temperature,
                lead.Name,
                partner.Name,
                attendance.MeetingRequestStatus,
                attendance.MeetingRequestedAt,
                attendance.MeetingScheduledAt,
                attendance.MeetingUrl,
                attendance.CreatedAt,
                attendance.Revision,
                (from extraction in contracts
                 where extraction.Document.AttendanceId == attendance.Id
                 select dbContext.ContractReviewRevisions.Any(review => review.DocumentId == extraction.DocumentId && review.Completed)
                     ? "review_completed" : extraction.Status).FirstOrDefault() ?? "awaiting_contract", canDelete))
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
            && !await CanViewLeadCrmAsync(actor, cancellationToken).ConfigureAwait(false))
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
        if (actor.Audience == PublicAudience.Partner && attendance.IsDeleted) return Results.NotFound();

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
                actor.Audience == PublicAudience.Partner ? MaskTaxIdentifier(lead.TaxIdentifier) : lead.TaxIdentifier,
                lead.LegalName,
                lead.CreatedAt),
            history,
            attendance.MeetingRequestStatus,
            attendance.MeetingRequestedAt,
            attendance.MeetingScheduledAt,
            attendance.MeetingTimeZoneId,
            attendance.MeetingUrl,
            attendance.IsDeleted,
            await DiagnosisStatuses(attendance.Id).FirstOrDefaultAsync(cancellationToken) ?? "awaiting_contract"));
    }

    public async Task<IResult> UpdatePartnerLeadAsync(HttpContext context, Guid attendanceId, LeadEditRequest? request, CancellationToken cancellationToken)
    {
        var actor = await TryGetPartnerLeadActorAsync(context, cancellationToken).ConfigureAwait(false);
        if (actor is null) return Results.Forbid();
        if (request is null || request.ExpectedVersion < 1 || !IsValidRequiredText(request.Name, 256)
            || !IsValidRequiredText(request.Contact, 256) || !IsValidEmail(request.Email)
            || !IsValidRequiredText(request.Reason, 4000) || request.Source is null || !LeadSources.IsValid(request.Source.Trim()))
            return InvalidField("lead", "Informe nome, contato, e-mail, motivo e uma origem válidos.");

        var attendance = await dbContext.Attendances.SingleOrDefaultAsync(item => item.Id == attendanceId
            && item.PartnerId == actor.PartnerIdentity!.PartnerId, cancellationToken).ConfigureAwait(false);
        if (attendance is null || attendance.IsDeleted) return Results.NotFound();
        if (await DiagnosisStatuses(attendance.Id).FirstOrDefaultAsync(cancellationToken) == "review_completed")
            return Results.Conflict(new { code = "contract_review_completed" });
        if (attendance.MeetingRequestStatus != MeetingRequestStates.None)
            return Results.Conflict(new { code = "lead_locked_after_meeting_request" });
        if (attendance.Revision != request.ExpectedVersion)
            return Results.Conflict(new { code = "stale_attendance_version" });
        var lead = await dbContext.Leads.SingleAsync(item => item.Id == attendance.LeadId, cancellationToken).ConfigureAwait(false);
        lead.UpdateContactDetails(request.Name!, request.Contact!, request.Email!, request.Reason!, request.Source!.Trim());
        var previousState = "lead_details";
        attendance.RecordLeadUpdate(timeProvider.GetUtcNow());
        dbContext.AttendanceEvents.Add(new AttendanceEvent(attendance.Id, actor.AdminUserId, "lead.updated", "attendance",
            attendance.Id, attendance.Revision, attendance.UpdatedAt, previousState, "lead_details"));
        try { await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "stale_attendance_version" }); }
        await realtimePublisher.PublishChangedAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new LeadEditResponse(attendance.Id, attendance.Revision));
    }

    public async Task<IResult> GetPublishedContractReviewAsync(HttpContext context, Guid attendanceId,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor) || actor.Audience != PublicAudience.Partner ||
            actor.PartnerIdentity is null ||
            !await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, LeadReadGrant, cancellationToken))
            return Results.Forbid();

        var contracts = await dbContext.ContractExtractions.AsNoTracking()
            .Where(row => row.Document.Category != "statement" && row.Document.AttendanceId == attendanceId && dbContext.Attendances.Any(attendance =>
                attendance.Id == attendanceId && !attendance.IsDeleted && attendance.PartnerId == actor.PartnerIdentity.PartnerId))
            .OrderByDescending(row => row.Document.UploadedAt).ThenByDescending(row => row.DocumentId)
            .Select(row => new
            {
                row.ResultJson,
                CompletedAt = dbContext.ContractReviewRevisions.Where(r => r.DocumentId == row.DocumentId && r.Completed)
                    .OrderBy(r => r.Revision).Select(r => (DateTimeOffset?)r.SavedAt).FirstOrDefault(),
                Review = dbContext.ContractReviewRevisions.Where(review => review.DocumentId == row.DocumentId && review.Completed)
                    .OrderByDescending(review => review.Revision).FirstOrDefault()
            }).ToListAsync(cancellationToken);
        var reports = contracts.Where(row => row.Review != null).Select(row =>
        {
            var review = ContractReviewView.From(row.Review);
            var fields = (row.ResultJson is null ? null : JsonSerializer.Deserialize<ContractFields>(row.ResultJson))?.Extracted
                .ToDictionary(field => field.Key, field => (string?)field.Value) ?? [];
            foreach (var field in review.Fields) fields[field.Key] = field.Value;
            return new
            {
                completedAt = row.CompletedAt,
                hasPending = !review.WithAnalysis(row.ResultJson).Analysis!.Complete,
                opinion = CommercialOpinion.Publish(review),
                fields = fields.Where(field => !ContractFieldExtractor.IsInternalEvidence(field.Key) &&
                    (ContractFieldExtractor.IsExtractionField(field.Key) || field.Key == "interest_regime") &&
                    !string.IsNullOrWhiteSpace(field.Value)).Select(field => new { key = field.Key, value = field.Value }).ToArray()
            };
        }).ToArray();
        if (reports.Length == 0) return Results.NotFound();
        var latest = reports[0];
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { latest.completedAt, latest.hasPending, latest.fields, latest.opinion, others = reports.Skip(1) });
    }


    public async Task<IResult> DeleteLeadAsync(HttpContext context, Guid attendanceId, long? expectedVersion, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor) || actor.Audience != PublicAudience.Internal ||
            !await userManager.IsInRoleAsync(actor.IdentityUser, "administrator")) return Results.Forbid();
        if (expectedVersion is null or < 1) return InvalidField("expectedVersion", "Informe uma revisão válida.");
        var attendance = await dbContext.Attendances.SingleOrDefaultAsync(item => item.Id == attendanceId, cancellationToken).ConfigureAwait(false);
        if (attendance is null || attendance.IsDeleted) return Results.NotFound();
        if (attendance.Revision != expectedVersion)
            return Results.Conflict(new { code = "stale_attendance_version" });
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        attendance.Delete(now);
        dbContext.AttendanceEvents.Add(new AttendanceEvent(attendance.Id, actor.AdminUserId, "lead.deleted", "attendance",
            attendance.Id, attendance.Revision, now, "active", "deleted"));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await registrationDocuments.RemoveAsync(attendanceId, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "stale_attendance_version" }); }
        await realtimePublisher.PublishChangedAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    public async Task<IResult> RequestMeetingAsync(
        HttpContext context,
        Guid attendanceId,
        MeetingRequestCreateRequest? request,
        CancellationToken cancellationToken)
    {
        var actor = await TryGetPartnerLeadActorAsync(context, cancellationToken).ConfigureAwait(false);
        if (actor is null) return Results.Forbid();
        if (request is null || request.ExpectedVersion < 1 || string.IsNullOrWhiteSpace(request.TimeZoneId)
            || request.TimeZoneId.Length > 128 || request.Suggestions is null
            || request.Suggestions.Count is < 1 or > 12
            || request.Suggestions.Any(suggestion => suggestion is null))
            return InvalidField("suggestions", "Informe entre 1 e 12 opções futuras e um fuso horário válido.");
        TimeZoneInfo timeZone;
        try { timeZone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId); }
        catch (TimeZoneNotFoundException) { return InvalidField("timeZoneId", "Escolha um fuso horário válido."); }
        catch (InvalidTimeZoneException) { return InvalidField("timeZoneId", "Escolha um fuso horário válido."); }
        var now = timeProvider.GetUtcNow();
        var proposedInstants = new HashSet<DateTimeOffset>();
        for (var index = 0; index < request.Suggestions.Count; index++)
        {
            var suggestion = request.Suggestions[index];
            if (suggestion.At <= now)
                return InvalidField($"suggestions[{index}].at", "Cada horário precisa estar no futuro.");
            if (timeZone.GetUtcOffset(suggestion.At.UtcDateTime) != suggestion.At.Offset)
                return InvalidField($"suggestions[{index}].at", "O horário e o fuso informado não correspondem.");
            if (!proposedInstants.Add(suggestion.At.ToUniversalTime()))
                return InvalidField($"suggestions[{index}].at", "Não repita a mesma data e hora.");
        }
        var attendance = await dbContext.Attendances.SingleOrDefaultAsync(item => item.Id == attendanceId
            && item.PartnerId == actor.PartnerIdentity!.PartnerId, cancellationToken).ConfigureAwait(false);
        if (attendance is null || attendance.IsDeleted) return Results.NotFound();
        if (attendance.Revision != request.ExpectedVersion
            || attendance.MeetingRequestStatus is not (MeetingRequestStates.None or MeetingRequestStates.NeedsOptions))
            return Results.Conflict(new { code = "stale_meeting_request" });
        var requester = actor.PartnerIdentity!;
        var previous = attendance.MeetingRequestStatus;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        attendance.RequestMeeting(now, requester.ContactId, requester.ContactName, requester.NormalizedEmail);
        var options = request.Suggestions.Select((suggestion, index) => new MeetingRequestOptionEntity(
            Guid.NewGuid(), attendance.Id, index + 1, suggestion.At, request.TimeZoneId)).ToArray();
        dbContext.MeetingRequestOptions.AddRange(options);
        var requestAction = previous == MeetingRequestStates.NeedsOptions ? "meeting.options.resubmitted" : "meeting.requested";
        var meetingRequestedEvent = new AttendanceEvent(attendance.Id, actor.AdminUserId, requestAction, "attendance",
            attendance.Id, attendance.Revision, now, previous, attendance.MeetingRequestStatus);
        dbContext.AttendanceEvents.Add(meetingRequestedEvent);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            var recipients = attendance.AssignedToUserId is Guid assignedUser
                ? new[] { assignedUser }
                : await assignmentAuthorizationPolicy.GetEligibleCommercialUserIdsAsync(cancellationToken).ConfigureAwait(false);
            await EnqueueInternalPushesAsync(meetingRequestedEvent, recipients, actor.IdentityUser.Id, "meeting.requested", cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "stale_meeting_request" }); }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception,
            "ux_meeting_request_options_attendance_position", "ux_meeting_request_options_attendance_instant"))
        {
            return Results.Conflict(new { code = "stale_meeting_request" });
        }
        await realtimePublisher.PublishChangedAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new LeadEditResponse(attendance.Id, attendance.Revision));
    }

    public async Task<IResult> ListMeetingRequestsAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor)) return Results.Unauthorized();
        if (!await CanManageOrViewMeetingRequestsAsync(actor, cancellationToken).ConfigureAwait(false)) return Results.Forbid();
        var canManageParticipants = await assignmentAuthorizationPolicy
            .CanManageAssignmentsAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false);
        var requestQuery = from attendance in dbContext.Attendances.AsNoTracking()
            join lead in dbContext.Leads.AsNoTracking() on attendance.LeadId equals lead.Id
            join partner in dbContext.Partners.AsNoTracking() on attendance.PartnerId equals partner.Id
            where !attendance.IsDeleted && (attendance.MeetingRequestStatus == MeetingRequestStates.Requested
                || attendance.MeetingRequestStatus == MeetingRequestStates.Forwarded
                || attendance.MeetingRequestStatus == MeetingRequestStates.NeedsOptions)
            select new { attendance, lead, partner };
        if (!canManageParticipants)
        {
            requestQuery = requestQuery.Where(item => item.attendance.MeetingParticipantUserId == actor.AdminUserId
                && item.attendance.MeetingRequestStatus == MeetingRequestStates.Forwarded);
        }
        var requests = await requestQuery.OrderBy(item => item.attendance.MeetingRequestedAt)
            .Select(item => new MeetingRequestSummary(item.attendance.Id, item.lead.Name, item.lead.Email, item.partner.Name,
                item.attendance.MeetingRequesterName, item.attendance.MeetingRequesterEmail, item.attendance.MeetingRequestStatus,
                item.attendance.MeetingRequestedAt!.Value, item.attendance.AssignedToUserId, item.attendance.MeetingParticipantUserId,
                null, item.attendance.Revision, Array.Empty<MeetingRequestOptionSummary>(), canManageParticipants,
                item.attendance.MeetingParticipantUserId == actor.AdminUserId))
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var attendanceIds = requests.Select(item => item.AttendanceId).ToArray();
        var options = await dbContext.MeetingRequestOptions.AsNoTracking()
            .Where(item => attendanceIds.Contains(item.AttendanceId))
            .OrderBy(item => item.AttendanceId).ThenBy(item => item.Position)
            .Select(item => new { item.AttendanceId, Option = new MeetingRequestOptionSummary(
                item.Id, item.Position, item.ProposedAt, item.TimeZoneId, item.SelectedAt != null) })
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var optionsByAttendance = options.GroupBy(item => item.AttendanceId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<MeetingRequestOptionSummary>)group.Select(item => item.Option).ToArray());
        var participantIds = requests.Where(item => item.MeetingParticipantUserId.HasValue)
            .Select(item => item.MeetingParticipantUserId!.Value).Distinct().ToArray();
        var participantNames = participantIds.Length == 0
            ? new Dictionary<Guid, string?>()
            : await dbContext.AdminUsers.AsNoTracking()
                .Where(item => participantIds.Contains(item.Id))
                .Select(item => new { item.Id, item.DisplayName })
                .ToDictionaryAsync(item => item.Id, item => item.DisplayName, cancellationToken)
                .ConfigureAwait(false);
        requests = requests.Select(item => item with
        {
            Suggestions = optionsByAttendance.GetValueOrDefault(item.AttendanceId, []),
            MeetingParticipantUserId = actor.Audience == PublicAudience.Internal ? item.MeetingParticipantUserId : null,
            MeetingParticipantName = actor.Audience == PublicAudience.Internal && item.MeetingParticipantUserId is Guid participantId
                ? participantNames.GetValueOrDefault(participantId)
                : null
        }).ToArray();
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(requests);
    }

    public async Task<IResult> ListMeetingRequestParticipantsAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor)) return Results.Unauthorized();
        var canManageParticipants = await assignmentAuthorizationPolicy
            .CanManageAssignmentsAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Guid> eligibleIds;
        if (canManageParticipants)
            eligibleIds = await assignmentAuthorizationPolicy.GetEligibleCommercialUserIdsAsync(cancellationToken).ConfigureAwait(false);
        else if (await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false))
            eligibleIds = [actor.AdminUserId];
        else
            return Results.Forbid();
        if (eligibleIds.Count == 0)
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(Array.Empty<MeetingRequestParticipantSummary>());
        }

        var users = await dbContext.AdminUsers.AsNoTracking()
            .Where(admin => eligibleIds.Contains(admin.Id))
            .OrderBy(admin => admin.DisplayName).ThenBy(admin => admin.Id)
            .Select(admin => new { admin.Id, Name = admin.DisplayName ?? "Comercial interno" })
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var participants = users.Select(item => new MeetingRequestParticipantSummary(item.Id, item.Name)).ToArray();
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(participants);
    }

    public async Task<IResult> ForwardMeetingRequestAsync(
        HttpContext context,
        Guid attendanceId,
        MeetingRequestForwardRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor)) return Results.Unauthorized();
        if (!await assignmentAuthorizationPolicy.CanManageAssignmentsAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false)) return Results.Forbid();
        if (request is null || request.ExpectedVersion < 1 || request.ParticipantUserId == Guid.Empty)
            return InvalidField("meetingParticipant", "Escolha o comercial interno que participará desta reunião.");
        if (!await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(request.ParticipantUserId, cancellationToken).ConfigureAwait(false))
            return InvalidField("participantUserId", "O participante escolhido não é um comercial interno ativo.");

        var attendance = await dbContext.Attendances.SingleOrDefaultAsync(item => item.Id == attendanceId && !item.IsDeleted, cancellationToken).ConfigureAwait(false);
        if (attendance is null) return Results.NotFound();
        if (attendance.Revision != request.ExpectedVersion
            || attendance.MeetingRequestStatus is not (MeetingRequestStates.Requested or MeetingRequestStates.Forwarded))
            return Results.Conflict(new { code = "stale_meeting_request" });

        if (attendance.MeetingRequestStatus == MeetingRequestStates.Forwarded
            && attendance.MeetingParticipantUserId == request.ParticipantUserId)
        {
            return Results.Ok(new LeadEditResponse(attendance.Id, attendance.Revision));
        }

        var participant = await (from identity in dbContext.Users.AsNoTracking()
            join admin in dbContext.AdminUsers.AsNoTracking() on identity.AdminUserId equals admin.Id
            where identity.AdminUserId == request.ParticipantUserId
            select new { identity.Id, identity.Email, Name = admin.DisplayName ?? identity.UserName ?? "Comercial interno" })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (participant is null || !IsValidMeetingEmail(participant.Email))
            return Results.Conflict(new { code = "meeting_participant_email_required" });

        var meetingContext = await (from lead in dbContext.Leads.AsNoTracking()
            join partner in dbContext.Partners.AsNoTracking() on lead.PartnerId equals partner.Id
            where lead.Id == attendance.LeadId
            select new { lead.Name, PartnerName = partner.Name })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (meetingContext is null) return Results.NotFound();
        var suggestedTimeRows = await dbContext.MeetingRequestOptions.AsNoTracking()
            .Where(option => option.AttendanceId == attendanceId)
            .OrderBy(option => option.Position)
            .Select(option => new { option.ProposedAt, option.TimeZoneId })
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var suggestedTimes = suggestedTimeRows.Select(option => (option.ProposedAt, option.TimeZoneId)).ToArray();
        if (!Uri.TryCreate(configuration["TrustedProxy:DashboardOrigin"], UriKind.Absolute, out var dashboardOrigin)
            || dashboardOrigin.Scheme is not ("https" or "http"))
            throw new InvalidOperationException("TrustedProxy:DashboardOrigin must be a valid absolute URL.");
        var dashboardUri = new Uri(dashboardOrigin, "/alerts/meetings");

        var now = timeProvider.GetUtcNow();
        var isForwarding = attendance.MeetingRequestStatus == MeetingRequestStates.Requested;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (isForwarding)
            attendance.ForwardMeetingRequest(actor.AdminUserId, request.ParticipantUserId, now);
        else
            attendance.AssignMeetingParticipant(request.ParticipantUserId, now);

        var meetingForwardedEvent = new AttendanceEvent(attendance.Id, actor.AdminUserId,
            isForwarding ? "meeting.forwarded" : "meeting.participant.assigned", "attendance",
            attendance.Id, attendance.Revision, now,
            isForwarding ? MeetingRequestStates.Requested : MeetingRequestStates.Forwarded,
            MeetingRequestStates.Forwarded);
        dbContext.AttendanceEvents.Add(meetingForwardedEvent);
        var envelope = MeetingInvitationComposer.CreateForwardNotice(participant.Email!, participant.Name,
            meetingContext.Name, meetingContext.PartnerName, suggestedTimes, dashboardUri);
        EnqueueMeetingEmail(meetingForwardedEvent, envelope, now, now.AddDays(14));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            Guid[] recipients = attendance.AssignedToUserId is Guid assignedUser
                ? [request.ParticipantUserId, assignedUser]
                : [request.ParticipantUserId];
            await EnqueueInternalPushesAsync(meetingForwardedEvent, recipients, actor.IdentityUser.Id, "meeting.forwarded", cancellationToken)
                .ConfigureAwait(false);
            await EnqueueRequiredMeetingForwardPushAsync(meetingForwardedEvent, participant.Id,
                actor.IdentityUser.Id, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "stale_meeting_request" }); }
        await realtimePublisher.PublishChangedAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new LeadEditResponse(attendance.Id, attendance.Revision));
    }

    public async Task<IResult> RequestMoreMeetingOptionsAsync(
        HttpContext context,
        Guid attendanceId,
        MeetingRequestVersionRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor)) return Results.Unauthorized();
        if (!await CanManageMeetingRequestsAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false)) return Results.Forbid();
        if (request is null || request.ExpectedVersion < 1)
            return InvalidField("expectedVersion", "Informe a revisão atual do atendimento.");

        var attendance = await dbContext.Attendances.SingleOrDefaultAsync(
            item => item.Id == attendanceId && !item.IsDeleted, cancellationToken).ConfigureAwait(false);
        if (attendance is null) return Results.NotFound();
        if (attendance.MeetingParticipantUserId != actor.AdminUserId
            && !await assignmentAuthorizationPolicy.CanManageAssignmentsAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false))
            return Results.Forbid();
        if (attendance.Revision != request.ExpectedVersion || attendance.MeetingRequestStatus != MeetingRequestStates.Forwarded)
            return Results.Conflict(new { code = "stale_meeting_request" });

        var options = await dbContext.MeetingRequestOptions
            .Where(item => item.AttendanceId == attendanceId)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        if (options.Length is < 1 or > 12)
            return Results.Conflict(new { code = "meeting_options_missing" });

        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        dbContext.MeetingRequestOptions.RemoveRange(options);
        attendance.RequestMoreMeetingOptions(now);
        var optionsRequestedEvent = new AttendanceEvent(attendance.Id, actor.AdminUserId, "meeting.options.requested", "attendance",
            attendance.Id, attendance.Revision, now, MeetingRequestStates.Forwarded, MeetingRequestStates.NeedsOptions);
        dbContext.AttendanceEvents.Add(optionsRequestedEvent);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "stale_meeting_request" }); }

        await realtimePublisher.PublishChangedAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new LeadEditResponse(attendance.Id, attendance.Revision));
    }

    public async Task<IResult> ScheduleMeetingRequestAsync(HttpContext context, Guid attendanceId, MeetingRequestScheduleRequest? request, CancellationToken cancellationToken)
    {
        if (!TryGetInternalActor(context, out var actor)) return Results.Unauthorized();
        if (!await CanManageMeetingRequestsAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false)) return Results.Forbid();
        if (request is null || request.ExpectedVersion < 1 || request.SelectedOptionId == Guid.Empty)
            return InvalidField("meeting", "Escolha uma das opções enviadas pelo parceiro.");
        if (!IsValidMeetingUrl(request.MeetingUrl))
            return InvalidField("meetingUrl", "Cole um link HTTPS válido da reunião.");
        var attendance = await dbContext.Attendances.SingleOrDefaultAsync(item => item.Id == attendanceId && !item.IsDeleted, cancellationToken).ConfigureAwait(false);
        if (attendance is null) return Results.NotFound();
        if (attendance.Revision != request.ExpectedVersion || attendance.MeetingRequestStatus != MeetingRequestStates.Forwarded)
            return Results.Conflict(new { code = "stale_meeting_request" });
        var now = timeProvider.GetUtcNow();
        var selectedOption = await dbContext.MeetingRequestOptions.SingleOrDefaultAsync(item =>
            item.AttendanceId == attendanceId && item.Id == request.SelectedOptionId, cancellationToken).ConfigureAwait(false);
        if (selectedOption is null) return InvalidField("selectedOptionId", "Escolha uma das opções enviadas neste pedido.");
        if (selectedOption.ProposedAt <= now)
            return Results.Conflict(new { code = "meeting_option_passed" });
        if (attendance.MeetingParticipantUserId is not Guid participantUserId)
            return Results.Conflict(new { code = "meeting_participant_required" });
        if (participantUserId != actor.AdminUserId) return Results.Forbid();
        if (!await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(participantUserId, cancellationToken).ConfigureAwait(false))
            return Results.Conflict(new { code = "meeting_participant_ineligible" });

        var lead = await (from leadItem in dbContext.Leads.AsNoTracking()
            join partner in dbContext.Partners.AsNoTracking() on leadItem.PartnerId equals partner.Id
            where leadItem.Id == attendance.LeadId
            select new { leadItem.Name, leadItem.Email, PartnerName = partner.Name })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (lead is null) return Results.NotFound();
        var participantIdentity = await dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AdminUserId == participantUserId, cancellationToken).ConfigureAwait(false);
        if (participantIdentity is null) return Results.Conflict(new { code = "meeting_invitee_email_required" });
        var attendees = new[]
        {
            new MeetingInvitee(attendance.MeetingRequesterEmail ?? string.Empty, attendance.MeetingRequesterName),
            new MeetingInvitee(lead.Email, lead.Name),
            new MeetingInvitee(participantIdentity.Email ?? string.Empty, participantIdentity.UserName)
        };
        if (attendees.Any(item => !IsValidMeetingEmail(item.Email)))
            return Results.Conflict(new { code = "meeting_invitee_email_required" });
        var uniqueAttendees = attendees
            .Select(item => item with { Email = item.Email.Trim() })
            .DistinctBy(item => item.Email, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var senderEmail = configuration["Mail:From"]?.Trim();
        if (!IsValidMeetingEmail(senderEmail)
            || !IdentityMailOptions.IsApprovedSender(senderEmail))
            return Results.Problem(title: "O e-mail remetente do Justina está incompleto.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?> { ["code"] = "meeting_mail_configuration_missing" });

        now = timeProvider.GetUtcNow();
        if (selectedOption.ProposedAt <= now)
            return Results.Conflict(new { code = "meeting_option_passed" });
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        selectedOption.MarkSelected(now);
        var meetingUrl = request.MeetingUrl!.Trim();
        attendance.ScheduleMeeting(selectedOption.ProposedAt, selectedOption.TimeZoneId, meetingUrl, now);
        var meetingScheduledEvent = new AttendanceEvent(attendance.Id, actor.AdminUserId,
            "meeting.scheduled", "attendance",
            attendance.Id, attendance.Revision, now, MeetingRequestStates.Forwarded, MeetingRequestStates.Scheduled);
        dbContext.AttendanceEvents.Add(meetingScheduledEvent);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var attendee in uniqueAttendees)
            {
                var envelope = MeetingInvitationComposer.CreateInvite(attendee.Email, lead.Name, lead.PartnerName,
                    selectedOption.ProposedAt, selectedOption.ProposedAt.Add(MeetingRequestDuration), selectedOption.TimeZoneId,
                    meetingUrl, uniqueAttendees, senderEmail!, now, attendance.Id, selectedOption.Id);
                EnqueueMeetingEmail(meetingScheduledEvent, envelope, now, selectedOption.ProposedAt);
            }
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            Guid[] recipients = attendance.AssignedToUserId is Guid assignedUser
                ? [participantUserId, assignedUser]
                : [participantUserId];
            await EnqueueInternalPushesAsync(meetingScheduledEvent, recipients, actor.IdentityUser.Id, "meeting.scheduled", cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "stale_meeting_request" }); }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception,
            "ux_meeting_request_options_selected_per_attendance"))
        {
            return Results.Conflict(new { code = "stale_meeting_request" });
        }
        await realtimePublisher.PublishChangedAsync(cancellationToken).ConfigureAwait(false);
        await realtimePublisher.PublishPartnerChangedAsync(attendance.PartnerId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new LeadEditResponse(attendance.Id, attendance.Revision));
    }

    private static bool IsValidMeetingEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email)
        && MailAddress.TryCreate(email.Trim(), out var address)
        && string.Equals(address.Address, email.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool IsValidMeetingUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 2048
        && !value.Any(char.IsControl)
        && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrWhiteSpace(uri.Host)
        && string.IsNullOrEmpty(uri.UserInfo);

    private void EnqueueMeetingEmail(AttendanceEvent businessEvent, MeetingEmailEnvelope envelope,
        DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        var protectedEnvelope = messageEnvelopeProtector.Protect(JsonSerializer.Serialize(envelope));
        dbContext.MeetingEmailDeliveries.Add(new MeetingEmailDeliveryEntity(Guid.NewGuid(), businessEvent.Id,
            envelope.Recipient, protectedEnvelope, createdAt, expiresAt));
    }

    private async Task<RequestActor?> TryGetPartnerLeadActorAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor) || actor.Audience != PublicAudience.Partner || actor.PartnerIdentity is null)
            return null;
        return catalog.CanGrantToPartner(LeadReadGrant) && catalog.CanGrantToPartner(LeadCreateGrant)
            && await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, LeadReadGrant, cancellationToken).ConfigureAwait(false)
            && await partnerAccessPolicy.IsAllowedAsync(actor.AdminUserId, LeadCreateGrant, cancellationToken).ConfigureAwait(false)
                ? actor : null;
    }

    private async Task<bool> CanManageOrViewMeetingRequestsAsync(RequestActor actor, CancellationToken cancellationToken) =>
        await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false)
        || await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false);

    private async Task<bool> CanManageMeetingRequestsAsync(Guid userId, CancellationToken cancellationToken) =>
        await assignmentAuthorizationPolicy.CanManageAssignmentsAsync(userId, cancellationToken).ConfigureAwait(false)
        || await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(userId, cancellationToken).ConfigureAwait(false);

    private async Task<bool> CanViewLeadCrmAsync(RequestActor actor, CancellationToken cancellationToken) =>
        await InternalLeadDocumentAccess.HasAccessAsync(userManager, actor.IdentityUser).ConfigureAwait(false)
        || await assignmentAuthorizationPolicy.IsEligibleCommercialAsync(actor.AdminUserId, cancellationToken).ConfigureAwait(false);

    private async Task EnqueueInternalPushesAsync(
        AttendanceEvent businessEvent,
        IEnumerable<Guid> recipientAdminIds,
        Guid creatorIdentityUserId,
        string eventType,
        CancellationToken cancellationToken)
    {
        var configuredDashboardOrigin = configuration["TrustedProxy:DashboardOrigin"];
        if (!Uri.TryCreate(configuredDashboardOrigin, UriKind.Absolute, out var dashboardOrigin)
            || dashboardOrigin.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException("TrustedProxy:DashboardOrigin must be a valid absolute URL.");
        }

        var adminIds = recipientAdminIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var identityRecipients = await dbContext.Users.AsNoTracking()
            .Where(user => adminIds.Contains(user.AdminUserId)
                && dbContext.AdminUsers.Any(admin => admin.Id == user.AdminUserId
                    && admin.Audience == AdministrativeAudiences.Internal
                    && admin.PartnerContactId == null))
            .Select(user => user.Id)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var internalOrigin = dashboardOrigin.GetLeftPart(UriPartial.Authority);
        foreach (var recipientIdentityId in identityRecipients)
        {
            await notificationDispatcher.EnqueueAsync(businessEvent.Id, recipientIdentityId, creatorIdentityUserId,
                IdentityAudiences.Internal, internalOrigin, eventType, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task EnqueueRequiredMeetingForwardPushAsync(
        AttendanceEvent businessEvent,
        Guid recipientIdentityUserId,
        Guid creatorIdentityUserId,
        CancellationToken cancellationToken)
    {
        var configuredDashboardOrigin = configuration["TrustedProxy:DashboardOrigin"];
        if (!Uri.TryCreate(configuredDashboardOrigin, UriKind.Absolute, out var dashboardOrigin)
            || dashboardOrigin.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException("TrustedProxy:DashboardOrigin must be a valid absolute URL.");
        }

        await notificationDispatcher.EnqueueRequiredPushAsync(businessEvent.Id, recipientIdentityUserId,
            creatorIdentityUserId, IdentityAudiences.Internal, dashboardOrigin.GetLeftPart(UriPartial.Authority),
            businessEvent.Action, cancellationToken).ConfigureAwait(false);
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
            && !await CanViewLeadCrmAsync(actor, cancellationToken).ConfigureAwait(false))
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
                        || (item.PartnerId == actor.PartnerIdentity!.PartnerId && !item.IsDeleted)), cancellationToken)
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
            || (request.NextAction == "schedule_meeting" && context.RequestServices.GetService<HistoricalCrmFixtures>() is null)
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

    private IResult? ValidateLead(RegisterLeadRequest? request, bool requirePartnerId, bool requirePartnerTemperature)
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

        var temperature = request.Temperature?.Trim();
        if (requirePartnerTemperature && temperature is not (LeadTemperatures.Cold or LeadTemperatures.Warm or LeadTemperatures.Hot))
        {
            return InvalidField("temperature", "Choose cold, warm, or hot for the lead.");
        }

        if (!string.IsNullOrWhiteSpace(temperature) && !LeadTemperatures.IsValid(temperature))
        {
            return InvalidField("temperature", "Choose a valid lead temperature.");
        }

        if (request.PartyKind is null || !LeadPartyKinds.IsValid(request.PartyKind.Trim()) || request.PartyKind.Trim() == LeadPartyKinds.Unknown)
        {
            return InvalidField("partyKind", "Choose pessoa física or pessoa jurídica.");
        }

        if (string.IsNullOrWhiteSpace(request.TaxIdentifier))
            return InvalidField("taxIdentifier", "CPF or CNPJ is required.");
        try
        {
            if (request.PartyKind.Trim() == LeadPartyKinds.Individual)
            {
                _ = BrazilianDocument.NormalizeAndValidateCpf(request.TaxIdentifier);
                if (!string.IsNullOrWhiteSpace(request.LegalName))
                    return InvalidField("legalName", "Legal name is only used for a company.");
            }
            else
            {
                _ = BrazilianDocument.NormalizeAndValidateCnpj(request.TaxIdentifier);
                if (!IsValidRequiredText(request.LegalName, 256))
                    return InvalidField("legalName", "Company legal name is required and must be at most 256 characters.");
            }
        }
        catch (ArgumentException)
        {
            return InvalidField("taxIdentifier", request.PartyKind.Trim() == LeadPartyKinds.Individual
                ? "Enter a valid CPF."
                : "Enter a valid CNPJ.");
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

    private static string? MaskTaxIdentifier(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : $"••••••••{value[^4..]}";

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

    private static bool IsUniqueConstraintViolation(DbUpdateException exception, params string[] constraintNames) =>
        exception.GetBaseException() is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: string constraintName
        }
        && constraintNames.Contains(constraintName, StringComparer.Ordinal);

    private static IResult InvalidField(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private sealed record RequestActor(
        Guid AdminUserId,
        PublicAudience Audience,
        PartnerSessionIdentity? PartnerIdentity,
        AppIdentityUser IdentityUser);
}
