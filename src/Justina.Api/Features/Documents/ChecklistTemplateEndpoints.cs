using Justina.Api.Infrastructure.Http;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Documents;

public sealed class ChecklistTemplate
{
    public Guid Id { get; init; }
    public required string Service { get; init; }
    public required string[] Items { get; init; }
    public long Version { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
}

internal static class ChecklistTemplateEndpoints
{
    internal sealed record Item(string Name);
    internal sealed record CreateRequest(string? Service, Item[]? Items);

    public static void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/checklist-templates", async ([FromServices] JustinaDbContext db, CancellationToken ct) =>
            await db.ChecklistTemplates.AsNoTracking().OrderBy(t => t.Service).ThenByDescending(t => t.Version)
                .Select(t => new { templateId = t.Id, t.Service, t.Version, approved = t.ApprovedAt != null }).ToListAsync(ct));
        admin.MapPost("/checklist-templates", CreateAsync).AddEndpointFilter<CsrfEndpointFilter>();
        admin.MapPost("/checklist-templates/{id:guid}/versions/{version:long}/approval", ApproveAsync)
            .AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static async Task<IResult> CreateAsync(CreateRequest request, HttpContext context,
        [FromServices] JustinaDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var service = request.Service?.Trim();
        if (string.IsNullOrEmpty(service) || service.Length > 128 || request.Items is not { Length: > 0 and <= 128 }
            || request.Items.Any(item => string.IsNullOrWhiteSpace(item?.Name) || item.Name.Trim().Length > 256))
        {
            return Results.BadRequest();
        }
        var actor = (ValidatedSession)context.Items[SessionValidator.ValidatedSessionItemKey]!;
        var template = new ChecklistTemplate
        {
            Id = Guid.NewGuid(), Service = service, Version = 1,
            Items = request.Items.Select(item => item.Name.Trim()).ToArray(),
            CreatedBy = actor.User.AdminUserId, CreatedAt = clock.GetUtcNow()
        };
        db.ChecklistTemplates.Add(template);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/checklist-templates/{template.Id}", new { templateId = template.Id, template.Version });
    }

    private static async Task<IResult> ApproveAsync(Guid id, long version, HttpContext context,
        [FromServices] JustinaDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var actor = (ValidatedSession)context.Items[SessionValidator.ValidatedSessionItemKey]!;
        var selected = db.ChecklistTemplates.Where(t => t.Id == id && t.Version == version);
        var now = clock.GetUtcNow();
        await selected.Where(t => t.ApprovedAt == null).ExecuteUpdateAsync(update => update
            .SetProperty(t => t.ApprovedAt, now).SetProperty(t => t.ApprovedBy, actor.User.AdminUserId), ct);
        return await selected.AnyAsync(ct) ? Results.Ok(new { templateId = id, version, state = "approved" }) : Results.NotFound();
    }
}
