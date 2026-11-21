using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Documents;

internal static class AttendanceChecklistEndpoints
{
    internal sealed record Draft(string Service, long Version);
    internal sealed record Adjustment([property: System.Text.Json.Serialization.JsonPropertyName("adjustment")] string AdjustmentText, string Reason, long ExpectedVersion);
    internal sealed record Send(long ExpectedVersion);
    internal sealed record Classification(Guid ItemId, string Reason, long ExpectedVersion);

    public static void Map(RouteGroupBuilder group)
    {
        var attendance = group.MapGroup("/attendances/{attendanceId:guid}").RequireAuthorization();
        attendance.AddEndpointFilter<CsrfEndpointFilter>();
        attendance.AddEndpointFilter(async (filter, next) =>
        {
            var context = filter.HttpContext;
            if (context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal ||
                context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session ||
                !await InternalLeadDocumentAccess.HasAccessAsync(context.RequestServices.GetRequiredService<UserManager<AppIdentityUser>>(), session.User))
                return Results.Forbid();
            try { return await next(filter); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            { return Results.Conflict(); }
        });
        attendance.MapPost("/checklist", CreateAsync);
        attendance.MapPatch("/checklist/items/{itemId:guid}", AdjustAsync);
        attendance.MapPost("/checklist/send", SendAsync);
        attendance.MapPatch("/documents/{documentId:guid}", ClassifyAsync);
    }

    private static async Task<IResult> CreateAsync(Guid attendanceId, Draft input, [FromServices] JustinaDbContext db, CancellationToken ct)
    {
        if (!await db.Attendances.AnyAsync(a => a.Id == attendanceId, ct)) return Results.NotFound();
        var template = await db.ChecklistTemplates.SingleOrDefaultAsync(t => t.Service == input.Service && t.Version == input.Version && t.ApprovedAt != null, ct);
        if (template == null) return Results.Conflict();
        var draft = new AttendanceChecklist { AttendanceId = attendanceId, TemplateId = template.Id,
            Items = template.Items.Select(name => new AttendanceChecklistItem { Id = Guid.NewGuid(), Name = name, AttendanceChecklistId = attendanceId }).ToList() };
        db.Add(draft);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/attendances/{attendanceId}/checklist", new { draft.Version, publicationState = "draft",
            items = draft.Items.Select(i => new { itemId = i.Id, i.Name }) });
    }

    private static async Task<IResult> AdjustAsync(Guid attendanceId, Guid itemId, Adjustment input, HttpContext context, [FromServices] JustinaDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.AdjustmentText) || string.IsNullOrWhiteSpace(input.Reason)) return Results.BadRequest();
        var item = await db.Set<AttendanceChecklistItem>().Include(i => i.AttendanceChecklist)
            .SingleOrDefaultAsync(i => i.Id == itemId && i.AttendanceChecklistId == attendanceId, ct);
        if (item == null) return Results.NotFound();
        var checklist = item.AttendanceChecklist;
        if (checklist.Version != input.ExpectedVersion || checklist.SentAt != null) return Results.Conflict();
        item.Adjustment = input.AdjustmentText.Trim();
        item.Reason = input.Reason.Trim();
        item.AdjustedBy = Actor(context).User.AdminUserId;
        checklist.Version++;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { checklist.Version });
    }

    private static async Task<IResult> SendAsync(Guid attendanceId, Send input, HttpContext context, [FromServices] JustinaDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var keys = context.Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || keys[0]?.Trim() is not { Length: > 0 and <= 512 } key) return Results.BadRequest();
        var checklist = await db.Set<AttendanceChecklist>().SingleOrDefaultAsync(c => c.AttendanceId == attendanceId, ct);
        var hash = DocumentEntity.HashIdempotencyKey(key);
        if (checklist == null || checklist.Version != input.ExpectedVersion || (checklist.SentAt != null && checklist.SendKeyHash != hash)) return Results.Conflict();
        if (checklist.SentAt == null)
        {
            // PostgreSQL timestamps have microsecond precision. Return the persisted value on every replay.
            var now = clock.GetUtcNow();
            checklist.SentAt = now.AddTicks(-(now.Ticks % 10));
            checklist.SendKeyHash = hash;
            db.ExternalOperations.Add(new ExternalOperation(attendanceId, "checklist.notify", Actor(context).User.Id,
                "checklist.send", "checklist", attendanceId, checklist.Version, key,
                DocumentEntity.HashIdempotencyKey(ChecklistRules.GetNotificationIntentKey(attendanceId, checklist.Version)), checklist.SentAt.Value));
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok(new { checklist.Version, checklist.SentAt, publicationState = "sent", notificationStatus = "pending" });
    }

    private static async Task<IResult> ClassifyAsync(
        Guid attendanceId, Guid documentId, Classification input, HttpContext context,
        [FromServices] JustinaDbContext db, [FromServices] UserManager<AppIdentityUser> users,
        IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        var actor = Actor(context).User;
        var classifierRole = configuration["Documents:ClassifierRole"];
        if (string.IsNullOrWhiteSpace(classifierRole) || !await users.IsInRoleAsync(actor, classifierRole))
        {
            return Results.Forbid();
        }
        if (string.IsNullOrWhiteSpace(input.Reason)) return Results.BadRequest();
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId && d.AttendanceId == attendanceId, ct);
        if (document == null || !await db.Set<AttendanceChecklistItem>().AnyAsync(i => i.Id == input.ItemId && i.AttendanceChecklistId == attendanceId, ct)) return Results.NotFound();
        if (document.Revision != input.ExpectedVersion) return Results.Conflict();
        var previousState = document.State;
        document.Classify(input.ItemId);
        db.AttendanceEvents.Add(new AttendanceEvent(attendanceId, actor.AdminUserId, "document.classify",
            "document", document.Id, document.Revision, clock.GetUtcNow(), previousState, document.State));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { documentId, document.ItemId, document.State, version = document.Revision });
    }

    private static ValidatedSession Actor(HttpContext context) => (ValidatedSession)context.Items[SessionValidator.ValidatedSessionItemKey]!;
}
