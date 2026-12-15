using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Features.OpenRouter;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.Features.ContractExtraction;

internal sealed record SuggestContractReviewFieldRequest(Guid OperationId, int ExpectedRevision, string? Key, int[]? Candidates);
internal sealed record SuggestContractReviewFieldResponse(ContractFieldSuggestion? Suggestion);

internal sealed class SuggestContractReviewField(
    JustinaDbContext db, UserManager<AppIdentityUser> users, JustinaPartnerAccessAuthorizationPolicy permissions,
    IConfiguration configuration, IHttpClientFactory clients, TimeProvider clock, ILogger<SuggestContractReviewField> logger)
{
    private const string Activity = "revisao-propostas-contrato";
    private const string ExtractionActivity = "extracao-dados-bancarios";
    private static readonly PermissionGrant ExtractGrant = new(JustinaAdministrationCatalog.ModuleKeys.Ai,
        JustinaAdministrationCatalog.ResourceKeys.Document, JustinaAdministrationCatalog.ActionKeys.ExtractDocument);

    public async Task<IResult> ExecuteAsync(HttpContext context, Guid attendanceId, Guid documentId,
        SuggestContractReviewFieldRequest request, CancellationToken cancellationToken)
    {
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session)
            return Results.Unauthorized();
        if (context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal ||
            session.Session.Audience != IdentityAudiences.Internal || session.Session.PartnerId is not null ||
            session.User.AdminUserId == Guid.Empty || !await InternalLeadDocumentAccess.HasAccessAsync(users, session.User))
            return Results.Forbid();

        var opinion = request.Key == CommercialOpinion.Draft;
        if (request.OperationId == Guid.Empty || request.ExpectedRevision < 0 ||
            request.Key is not { } key || (!opinion && !ContractFieldExtractor.IsExtractionField(key)) ||
            request.Candidates is not { Length: <= 100 } positions || opinion != (positions.Length == 0) ||
            positions.Any(position => position < 0) || positions.Distinct().Count() != positions.Length)
            return InvalidSelection();

        var documents = db.ContractExtractions.AsNoTracking().Where(row => row.Document.AttendanceId == attendanceId &&
            db.Attendances.Any(attendance => attendance.Id == attendanceId && !attendance.IsDeleted));
        var extraction = await documents.Where(row => row.DocumentId == documentId && row.Document.Category != "statement")
            .Select(row => new { row.DocumentId, row.Status, row.ResultJson, row.Document.UploadedByUserId })
            .FirstOrDefaultAsync(cancellationToken);
        if (extraction is null) return Results.NotFound();
        if (extraction.DocumentId != documentId || extraction.Status != ContractExtractionEntity.Ready ||
            extraction.ResultJson is null)
            return Results.Conflict(new { code = "contract_review_unavailable" });

        var review = await db.ContractReviewRevisions.Where(row => row.DocumentId == documentId)
            .OrderByDescending(row => row.Revision)
            .FirstOrDefaultAsync(cancellationToken);
        var view = ContractReviewView.From(review);
        if (view.Completed != opinion || view.Fields.Any(field => field.Key == CommercialOpinion.Approved)) return Results.Conflict(new { code = "contract_review_completed" });
        var revision = review?.Revision ?? 0;
        if (revision != request.ExpectedRevision)
            return Results.Conflict(new { code = "stale_contract_review" });

        var candidates = JsonSerializer.Deserialize<ContractFields>(extraction.ResultJson)?.Candidates?
            .Where(candidate => candidate.Key == key).Distinct().ToArray() ?? [];
        if (positions.Any(position => position >= candidates.Length)) return InvalidSelection();
        var selected = positions.Order().Select(position => candidates[position]).ToArray();
        if (selected.Any(candidate => candidate.Page <= 0 || string.IsNullOrWhiteSpace(candidate.Value)) ||
            selected.Sum(candidate => (long)candidate.Value.Length + candidate.Evidence.Length) > 32_000)
            return InvalidSelection();

        var apiKey = configuration["OpenRouter:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return Results.Json(new { code = "review_ai_key_missing" }, statusCode: 503);

        // Enabled controls only the administrative demonstration.
        var configurationKey = opinion ? CommercialOpinion.Activity : ExtractionActivity;
        var action = await db.Set<AiPrompt>().AsNoTracking()
            .SingleOrDefaultAsync(prompt => prompt.Activity == configurationKey, cancellationToken);
        if (action is null || string.IsNullOrWhiteSpace(action.Model) ||
            (opinion && !OpenRouterAdministration.IsValidPrompt(action.Prompt)))
            return Results.Json(new { code = opinion ? "opinion_not_configured" : "review_ai_model_missing" }, statusCode: 503);
        var model = action.Model;

        var uploader = extraction.UploadedByUserId;
        var internalUpload = await db.AdminUsers.AnyAsync(user => user.Id == uploader &&
            user.Audience == AdministrativeAudiences.Internal && user.State == "active", cancellationToken);
        if (!internalUpload)
        {
            var partnerMatches = await (from attendance in db.Attendances
                join contact in db.PartnerContacts on attendance.PartnerId equals contact.PartnerId
                join user in db.AdminUsers on (Guid?)contact.Id equals user.PartnerContactId
                where attendance.Id == attendanceId && !attendance.IsDeleted && user.Id == uploader
                select user.Id).AnyAsync(cancellationToken);
            if (!partnerMatches || !await permissions.IsAllowedAsync(uploader, ExtractGrant, cancellationToken))
                return Results.Forbid();
        }

        var activity = opinion ? CommercialOpinion.Activity : Activity;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{activity}/{documentId:D}/{session.User.AdminUserId:D}/{request.OperationId:D}"));
        var usage = new AiUsage(new Guid(bytes.AsSpan(0, 16)), activity, model, clock.GetUtcNow(), null, "pending");
        db.Add(usage);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, TableName: "ai_usage" })
        {
            return Results.Conflict(new { code = "review_ai_already_requested" });
        }

        (ContractFieldSuggestion? Suggestion, decimal? Cost, bool Valid) result = default;
        try
        {
            using var http = clients.CreateClient("OpenRouterInference");
            var client = new OpenRouterContractClient(http);
            result = opinion
                ? await client.OpinionAsync(apiKey, model, action.Prompt, CommercialOpinion.Evidence(
                    JsonSerializer.Deserialize<ContractFields>(extraction.ResultJson)!, view.Fields), cancellationToken)
                : await client.SuggestAsync(apiKey, model, key, selected, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            logger.LogWarning("Contract review AI could not respond for document {DocumentId}.", documentId);
        }
        finally
        {
            using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            db.Entry(usage).CurrentValues.SetValues(usage with
            {
                CostUsd = result.Cost, Status = result.Valid ? "completed" : "failed"
            });
            await db.SaveChangesAsync(recording.Token);
        }

        context.Response.Headers.CacheControl = "no-store";
        return result.Valid ? Results.Ok(new SuggestContractReviewFieldResponse(result.Suggestion))
            : Results.Json(new { code = "review_ai_unavailable" }, statusCode: 502);
    }

    private static IResult InvalidSelection() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["candidates"] = ["Selecione propostas válidas de um único campo para analisar com IA."]
    });
}
