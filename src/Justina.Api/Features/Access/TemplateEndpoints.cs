using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.Features.Access;

public static class TemplateEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        MapTemplateKind(endpoints, "contract-templates", "Contract templates", TemplateKinds.Contract);
        MapTemplateKind(endpoints, "opinion-templates", "Opinion templates", TemplateKinds.Opinion);
        return endpoints;
    }

    private static void MapTemplateKind(
        IEndpointRouteBuilder endpoints,
        string route,
        string displayName,
        string kind)
    {
        var group = endpoints.MapGroup($"{ApiDefaults.ApiV1Prefix}/{route}")
            .WithTags(displayName)
            .RequireAuthorization();

        group.AddEndpointFilter(async (filterContext, next) =>
        {
            var context = filterContext.HttpContext;
            if (context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal
                || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated
                || validated.Session.Audience != IdentityAudiences.Internal
                || validated.Session.PartnerId is not null
                || validated.User.AdminUserId == Guid.Empty)
            {
                return Results.Forbid();
            }

            var userManager = context.RequestServices.GetRequiredService<UserManager<AppIdentityUser>>();
            if (!await userManager.IsInRoleAsync(validated.User, "administrator").ConfigureAwait(false))
            {
                return Results.Forbid();
            }

            return await next(filterContext).ConfigureAwait(false);
        });

        group.MapGet("", async (HttpContext context, [FromServices] TemplateCommandHandler handler, CancellationToken cancellationToken) =>
            await handler.ListAsync(context, kind, cancellationToken));

        group.MapGet("/{templateId:guid}/versions", async (
            Guid templateId,
            HttpContext context,
            [FromServices] TemplateCommandHandler handler,
            CancellationToken cancellationToken) =>
            await handler.ListVersionsAsync(context, kind, templateId, cancellationToken));

        group.MapPost("", async (HttpContext context, [FromServices] TemplateCommandHandler handler, CancellationToken cancellationToken) =>
        {
            var (request, valid) = await ReadRequestAsync<TemplateCreateRequest>(context, cancellationToken);
            return valid
                ? await handler.CreateAsync(context, kind, request!, cancellationToken)
                : InvalidRequest();
        });

        group.MapPost("/{templateId:guid}/versions", async (
            Guid templateId,
            HttpContext context,
            [FromServices] TemplateCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var (request, valid) = await ReadRequestAsync<TemplateVersionCreateRequest>(context, cancellationToken);
            return valid
                ? await handler.CreateVersionAsync(context, kind, templateId, request!, cancellationToken)
                : InvalidRequest();
        });

        group.MapPost("/{templateId:guid}/versions/{version:int}/approval", async (
            Guid templateId,
            int version,
            HttpContext context,
            [FromServices] TemplateCommandHandler handler,
            CancellationToken cancellationToken) =>
            await handler.ApproveVersionAsync(context, kind, templateId, version, cancellationToken));

        group.MapPatch("/{templateId:guid}", async (
            Guid templateId,
            HttpContext context,
            [FromServices] TemplateCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var (request, valid) = await ReadRequestAsync<TemplatePatchRequest>(context, cancellationToken);
            return valid
                ? await handler.PatchAsync(context, kind, templateId, request!, cancellationToken)
                : InvalidRequest();
        });
    }

    private static async Task<(T? Request, bool Valid)> ReadRequestAsync<T>(
        HttpContext context,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            var request = await context.Request.ReadFromJsonAsync<T>(cancellationToken);
            return (request, request is not null);
        }
        catch (JsonException)
        {
            return (null, false);
        }
        catch (InvalidOperationException)
        {
            return (null, false);
        }
        catch (NotSupportedException)
        {
            return (null, false);
        }
    }

    private static IResult InvalidRequest() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });
}

public sealed record TemplateCreateRequest(string? Name, string? Description);

public sealed record TemplateVersionCreateRequest(
    string? Content,
    string? ArtifactReference,
    string? Service,
    string? Type,
    long ExpectedVersion);

public sealed record TemplatePatchRequest(
    string? Name,
    string? Description,
    bool? Active,
    long? ExpectedVersion);

public sealed record TemplateResponse(
    Guid Id,
    string Name,
    string? Description,
    bool Active,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record TemplateVersionResponse(
    Guid TemplateId,
    int Version,
    string Service,
    string Type,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt,
    long TemplateRevision,
    string? Content,
    string? ArtifactReference,
    Guid CreatedByUserId,
    Guid? ApprovedByUserId);

public sealed class TemplateCommandHandler(JustinaDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<IResult> ListAsync(HttpContext context, string kind, CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var templates = await dbContext.TemplateDefinitions.AsNoTracking()
            .Where(item => item.Kind == kind)
            .OrderBy(item => item.Name)
            .ToListAsync(cancellationToken);
        return Results.Ok(templates.Select(ToResponse).ToArray());
    }

    public async Task<IResult> ListVersionsAsync(
        HttpContext context,
        string kind,
        Guid templateId,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var template = await dbContext.TemplateDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == templateId && item.Kind == kind, cancellationToken);
        if (template is null)
        {
            return Results.NotFound();
        }

        var versionEntities = await dbContext.TemplateVersions.AsNoTracking()
            .Where(item => item.TemplateId == templateId)
            .OrderBy(item => item.Version)
            .ToArrayAsync(cancellationToken);

        return Results.Ok(versionEntities.Select(item => ToVersionResponse(item, template.Revision)).ToArray());
    }

    public async Task<IResult> CreateAsync(
        HttpContext context,
        string kind,
        TemplateCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return InvalidField("name", "Name is required.");
        }

        var name = request.Name.Trim();
        if (name.Length > 128)
        {
            return InvalidField("name", "Name must be at most 128 characters.");
        }

        var now = timeProvider.GetUtcNow();
        var rules = CreateRules(kind, Guid.NewGuid(), name);
        var template = new TemplateDefinitionEntity(
            rules.Id, kind, rules.Name, request.Description, rules.IsActive, rules.Revision, now, now);
        dbContext.TemplateDefinitions.Add(template);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Results.Json(ToResponse(template), statusCode: StatusCodes.Status201Created);
    }

    public async Task<IResult> CreateVersionAsync(
        HttpContext context,
        string kind,
        Guid templateId,
        TemplateVersionCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out var adminUserId))
        {
            return Results.Forbid();
        }

        var template = await dbContext.TemplateDefinitions.SingleOrDefaultAsync(
            item => item.Id == templateId && item.Kind == kind,
            cancellationToken);
        if (template is null)
        {
            return Results.NotFound();
        }

        if (request.ExpectedVersion < 1)
        {
            return InvalidField("expectedVersion", "A positive expectedVersion is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Service))
        {
            return InvalidField("service", "Service is required.");
        }

        if (request.Service.Trim().Length > 128)
        {
            return InvalidField("service", "Service must be at most 128 characters.");
        }

        if (string.IsNullOrWhiteSpace(request.Type))
        {
            return InvalidField("type", "Type is required.");
        }

        if (request.Type.Trim().Length > 128)
        {
            return InvalidField("type", "Type must be at most 128 characters.");
        }

        var hasContent = !string.IsNullOrWhiteSpace(request.Content);
        var hasArtifactReference = !string.IsNullOrWhiteSpace(request.ArtifactReference);
        if (hasContent == hasArtifactReference)
        {
            return InvalidField("content", "Provide exactly one of content or artifactReference.");
        }

        if (template.Revision != request.ExpectedVersion)
        {
            return ConcurrencyConflict();
        }

        var existingVersions = await dbContext.TemplateVersions.AsNoTracking()
            .Where(item => item.TemplateId == templateId)
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken);
        var rules = RestoreRules(template, existingVersions);
        var now = timeProvider.GetUtcNow();
        var contentReference = hasContent ? request.Content! : request.ArtifactReference!.Trim();
        var draft = rules.AddDraftVersion(
            request.Service.Trim(),
            request.Type.Trim(),
            contentReference,
            adminUserId,
            now);
        var version = new TemplateVersionEntity(
            template.Id,
            draft.Number,
            draft.ServiceKey,
            draft.TypeKey,
            hasContent ? request.Content : null,
            hasArtifactReference ? request.ArtifactReference!.Trim() : null,
            adminUserId,
            now);
        template.ApplyRules(rules.Name, template.Description, rules.IsActive, rules.Revision, now);
        dbContext.TemplateVersions.Add(version);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConcurrencyConflict();
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return ConcurrencyConflict();
        }

        return Results.Json(
            ToVersionResponse(version, template.Revision),
            statusCode: StatusCodes.Status201Created);
    }

    public async Task<IResult> ApproveVersionAsync(
        HttpContext context,
        string kind,
        Guid templateId,
        int versionNumber,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out var adminUserId))
        {
            return Results.Forbid();
        }

        var template = await dbContext.TemplateDefinitions.SingleOrDefaultAsync(
            item => item.Id == templateId && item.Kind == kind,
            cancellationToken);
        if (template is null)
        {
            return Results.NotFound();
        }

        var existingVersions = await dbContext.TemplateVersions.AsNoTracking()
            .Where(item => item.TemplateId == templateId)
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken);
        var rules = RestoreRules(template, existingVersions);
        var now = timeProvider.GetUtcNow();
        TemplateVersionRule approvedVersion;
        try
        {
            rules.ApproveVersion(versionNumber, adminUserId, now);
            approvedVersion = rules.Versions.Single(item => item.Number == versionNumber);
        }
        catch (InvalidOperationException)
        {
            return ConcurrencyConflict("The requested version is not an approvable draft.");
        }

        var updated = await dbContext.TemplateVersions
            .Where(item => item.TemplateId == templateId
                && item.Version == versionNumber
                && item.State == TemplateVersionStates.Draft)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.State, TemplateVersionStates.Approved)
                    .SetProperty(item => item.ApprovedByUserId, adminUserId)
                    .SetProperty(item => item.ApprovedAt, now),
                cancellationToken);
        if (updated != 1)
        {
            return ConcurrencyConflict("The requested version is not an approvable draft.");
        }

        var approvedEntity = existingVersions.Single(item => item.Version == versionNumber);
        return Results.Ok(new TemplateVersionResponse(
            template.Id,
            approvedVersion.Number,
            approvedVersion.ServiceKey,
            approvedVersion.TypeKey,
            TemplateVersionStates.Approved,
            approvedVersion.CreatedAt,
            now,
            rules.Revision,
            approvedEntity.Content,
            approvedEntity.ArtifactReference,
            approvedEntity.CreatedByUserId,
            adminUserId));
    }

    public async Task<IResult> PatchAsync(
        HttpContext context,
        string kind,
        Guid templateId,
        TemplatePatchRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        if (request.ExpectedVersion is null)
        {
            return InvalidField("expectedVersion", "A positive expectedVersion is required.");
        }

        if (request.Name is not null && string.IsNullOrWhiteSpace(request.Name))
        {
            return InvalidField("name", "Name cannot be empty.");
        }

        if (request.Name?.Trim().Length > 128)
        {
            return InvalidField("name", "Name must be at most 128 characters.");
        }

        if (request.Active is true)
        {
            return InvalidField("active", "Templates can only be deactivated through this route.");
        }

        var updateName = request.Name is not null;
        var updateDescription = request.Description is not null;
        var deactivate = request.Active is false;
        if (!updateName && !updateDescription && !deactivate)
        {
            return InvalidField("body", "Provide metadata changes or active: false.");
        }

        var template = await dbContext.TemplateDefinitions.SingleOrDefaultAsync(
            item => item.Id == templateId && item.Kind == kind,
            cancellationToken);
        if (template is null)
        {
            return Results.NotFound();
        }

        if (template.Revision != request.ExpectedVersion)
        {
            return ConcurrencyConflict();
        }

        var now = timeProvider.GetUtcNow();
        var rules = await RestoreRulesAsync(template, cancellationToken);
        rules.ApplyMetadataChange(
            updateName ? request.Name!.Trim() : null,
            updateName,
            updateDescription,
            deactivate);
        template.ApplyRules(
            rules.Name,
            updateDescription ? request.Description : template.Description,
            rules.IsActive,
            rules.Revision,
            now);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConcurrencyConflict();
        }

        return Results.Ok(ToResponse(template));
    }

    private static bool TryGetAdministrator(HttpContext context, out Guid adminUserId)
    {
        adminUserId = Guid.Empty;
        if (context.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated
            || validated.Session.Audience != IdentityAudiences.Internal
            || validated.Session.PartnerId is not null
            || validated.User.AdminUserId == Guid.Empty)
        {
            return false;
        }

        adminUserId = validated.User.AdminUserId;
        return true;
    }

    private static TemplateResponse ToResponse(TemplateDefinitionEntity template) => new(
        template.Id,
        template.Name,
        template.Description,
        template.IsActive,
        template.Revision,
        template.CreatedAt,
        template.UpdatedAt);

    private static TemplateVersionResponse ToVersionResponse(TemplateVersionEntity version, long templateRevision) => new(
        version.TemplateId,
        version.Version,
        version.Service,
        version.Type,
        version.State,
        version.CreatedAt,
        version.ApprovedAt,
        templateRevision,
        version.Content,
        version.ArtifactReference,
        version.CreatedByUserId,
        version.ApprovedByUserId);

    private static TemplateRules CreateRules(string kind, Guid id, string name) => kind switch
    {
        TemplateKinds.Contract => ContractTemplate.Create(id, name),
        TemplateKinds.Opinion => OpinionTemplate.Create(id, name),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "Unknown template kind.")
    };

    private static TemplateRules RestoreRules(
        TemplateDefinitionEntity template,
        IEnumerable<TemplateVersionEntity> versions) => TemplateRulesFactory.Restore(
            template.Kind,
            template.Id,
            template.Name,
            template.IsActive,
            template.Revision,
            versions.Select(TemplateVersionRuleFactory.Restore));

    private async Task<TemplateRules> RestoreRulesAsync(
        TemplateDefinitionEntity template,
        CancellationToken cancellationToken)
    {
        var versions = await dbContext.TemplateVersions.AsNoTracking()
            .Where(item => item.TemplateId == template.Id)
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken);
        return RestoreRules(template, versions);
    }

    private static IResult InvalidField(string field, string message) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = [message] });

    private static IResult ConcurrencyConflict(string? title = null) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: title ?? "The template was changed by another request.");

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.GetBaseException() is PostgresException postgresException
        && postgresException.SqlState == PostgresErrorCodes.UniqueViolation;
}
