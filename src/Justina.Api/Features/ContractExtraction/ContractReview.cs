using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql;

namespace Justina.Api.Features.ContractExtraction;

public sealed record ContractReviewField(string Key, string? Value, string? Source);
public sealed record CompleteContractReviewRequest(int ExpectedRevision, bool ConfirmPending = false);
public sealed record SaveContractReviewFieldRequest(int ExpectedRevision, string? Key, string? Value, string? Source);
public sealed record ContractReviewView(int Revision, DateTimeOffset? SavedAt, ContractReviewField[] Fields,
    ContractAnalysisReadiness? Analysis = null, bool Completed = false)
{
    public static ContractReviewView From(ContractReviewRevision? revision) => revision is null
        ? new(0, null, [])
        : new(revision.Revision, revision.SavedAt,
            JsonSerializer.Deserialize<ContractReviewField[]>(revision.FieldsJson) ?? [], Completed: revision.Completed);

    public ContractReviewView WithAnalysis(string? extractionJson) => this with
    {
        Analysis = ContractAnalysisReadiness.Evaluate(
            extractionJson is null ? null : JsonSerializer.Deserialize<ContractFields>(extractionJson), Fields)
    };
}

public sealed class ContractReviewRevision(Guid documentId, int revision, Guid actorId, DateTimeOffset savedAt, string fieldsJson, bool completed = false)
{
    public Guid DocumentId { get; private set; } = documentId;
    public int Revision { get; private set; } = revision;
    public Guid ActorId { get; private set; } = actorId;
    public DateTimeOffset SavedAt { get; private set; } = savedAt;
    public bool Completed { get; private set; } = completed;
    public string FieldsJson { get; private set; } = fieldsJson;
}

internal sealed class ContractReviewRevisionConfiguration : IEntityTypeConfiguration<ContractReviewRevision>
{
    public void Configure(EntityTypeBuilder<ContractReviewRevision> builder)
    {
        builder.ToTable("contract_review_revisions", table =>
            table.HasCheckConstraint("ck_contract_review_revision_positive", "revision > 0"));
        builder.HasKey(item => new { item.DocumentId, item.Revision }).HasName("pk_contract_review_revisions");
        builder.Property(item => item.DocumentId).HasColumnName("document_id");
        builder.Property(item => item.Revision).HasColumnName("revision");
        builder.Property(item => item.ActorId).HasColumnName("actor_id");
        builder.Property(item => item.SavedAt).HasColumnName("saved_at");
        builder.Property(item => item.Completed).HasColumnName("completed").HasDefaultValue(false);
        builder.Property(item => item.FieldsJson).HasColumnName("fields").HasColumnType("jsonb");
        builder.HasOne<ContractExtractionEntity>().WithMany().HasForeignKey(item => item.DocumentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ContractReviewHandler(
    JustinaDbContext db,
    UserManager<AppIdentityUser> users,
    TimeProvider clock)
{
    public Task<IResult> SaveFieldAsync(HttpContext context, Guid attendanceId, Guid documentId,
        SaveContractReviewFieldRequest request, CancellationToken cancellationToken) =>
        SaveAsync(context, attendanceId, documentId, request, false, cancellationToken);

    public Task<IResult> CompleteAsync(HttpContext context, Guid attendanceId, Guid documentId,
        int expectedRevision, bool confirmPending, CancellationToken cancellationToken) =>
        SaveAsync(context, attendanceId, documentId, new(expectedRevision, null, null, null), true, cancellationToken, confirmPending);

    private async Task<IResult> SaveAsync(HttpContext context, Guid attendanceId, Guid documentId,
        SaveContractReviewFieldRequest request, bool complete, CancellationToken cancellationToken, bool confirmPending = false)
    {
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session)
            return Results.Unauthorized();
        if (context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal ||
            session.Session.Audience != IdentityAudiences.Internal || session.Session.PartnerId is not null ||
            session.User.AdminUserId == Guid.Empty || !await InternalLeadDocumentAccess.HasAccessAsync(users, session.User))
            return Results.Forbid();

        var errors = Validate(request, complete);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var extractions = db.ContractExtractions.AsNoTracking().Where(item => item.Document.Category != "statement" && item.Document.AttendanceId == attendanceId &&
            db.Attendances.Any(attendance => attendance.Id == attendanceId && !attendance.IsDeleted));
        var extraction = await extractions.Where(item => item.DocumentId == documentId).Select(item => new { item.Status, item.ResultJson })
            .SingleOrDefaultAsync(cancellationToken);
        if (extraction is null) return Results.NotFound();

        if (extraction.Status != ContractExtractionEntity.Ready &&
            (complete || extraction.Status != ContractExtractionEntity.Failed))
            return Results.Conflict(new { code = "contract_review_unavailable" });

        var current = ContractReviewView.From(await db.ContractReviewRevisions
            .AsNoTracking().Where(item => item.DocumentId == documentId).OrderByDescending(item => item.Revision)
            .FirstOrDefaultAsync(cancellationToken));
        var opinion = request.Key is CommercialOpinion.Draft or CommercialOpinion.Approved;
        if (opinion && (!current.Completed || current.Fields.Any(item => item.Key == CommercialOpinion.Approved)))
            return Results.Conflict(new { code = "opinion_unavailable" });
        if (current.Completed && !opinion)
            return complete && (current.Revision == request.ExpectedRevision || current.Revision - 1 == request.ExpectedRevision)
                ? Results.Ok(current.WithAnalysis(extraction.ResultJson))
                : Results.Conflict(new { code = "contract_review_completed" });
        if (current.Revision != request.ExpectedRevision)
            return Results.Conflict(new { code = "stale_contract_review" });

        var field = new ContractReviewField(request.Key!, Normalize(request.Value), Normalize(request.Source));
        if (complete && !confirmPending && current.WithAnalysis(extraction.ResultJson).Analysis?.Complete != true)
            return Results.Conflict(new { code = "contract_review_incomplete" });

        if (!complete && current.Fields.Any(item => item == field))
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(current.WithAnalysis(extraction.ResultJson));
        }

        var fields = complete ? current.Fields : current.Fields.Where(item => item.Key != field.Key).Append(field).ToArray();
        var next = new ContractReviewRevision(documentId, current.Revision + 1, session.User.AdminUserId,
            clock.GetUtcNow(), JsonSerializer.Serialize(fields), complete || opinion);
        db.ContractReviewRevisions.Add(next);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "pk_contract_review_revisions" })
        {
            return Results.Conflict(new { code = "stale_contract_review" });
        }

        context.Response.Headers.CacheControl = "no-store";
        if (complete || request.Key == CommercialOpinion.Approved)
        {
            var publisher = context.RequestServices.GetRequiredService<Justina.Api.Features.Leads.LeadCrmRealtimePublisher>();
            var partnerId = await db.Attendances.Where(row => row.Id == attendanceId)
                .Select(row => row.PartnerId).SingleAsync(cancellationToken);
            await publisher.PublishChangedAsync(cancellationToken);
            await publisher.PublishPartnerChangedAsync(partnerId, cancellationToken);
        }
        return Results.Ok(ContractReviewView.From(next).WithAnalysis(extraction.ResultJson));
    }

    private static Dictionary<string, string[]> Validate(SaveContractReviewFieldRequest request, bool complete)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.ExpectedRevision is < 0 or int.MaxValue)
            errors["expectedRevision"] = ["Informe uma revisão válida."];
        if (complete) return errors;
        if (request.Key is CommercialOpinion.Draft or CommercialOpinion.Approved)
        {
            if (request.Source != null || CommercialOpinion.Parse(request.Value, request.Key == CommercialOpinion.Approved) is null)
                errors["value"] = ["Confira as respostas e justificativas antes de salvar o parecer."];
            return errors;
        }
        if (request.Key is null || !ContractFieldExtractor.IsReviewField(request.Key))
            errors["key"] = ["Selecione um campo do diagnóstico."];
        if (request.Value is { Length: > 4000 } || request.Value?.Contains('\0') == true)
            errors["value"] = ["Use até 4.000 caracteres de texto no valor."];
        if (request.Source is { Length: > 500 } || request.Source?.Contains('\0') == true)
            errors["source"] = ["Use até 500 caracteres de texto na fonte."];
        if (request.Key is { } key && (ContractAnalysisReadiness.IsEssential(key) || ContractFieldExtractor.IsInternalEvidence(key)) &&
            !string.IsNullOrWhiteSpace(request.Value) && string.IsNullOrWhiteSpace(request.Source))
            errors["source"] = ["Informe a página, cláusula ou fonte que comprova o dado essencial."];
        return errors;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
