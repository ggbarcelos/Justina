using System.Net.Mail;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.Features.Access;

public static class AdministrationEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiDefaults.ApiV1Prefix)
            .WithTags("Administration")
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

        Justina.Api.Features.Documents.ChecklistTemplateEndpoints.Map(group);
        group.MapGet("/partners", ListPartnersAsync);
        group.MapPost("/partners", CreatePartnerAsync).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPatch("/partners/{partnerId:guid}", PatchPartnerAsync).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapGet("/partners/{partnerId:guid}/contacts", ListContactsAsync);
        group.MapPost("/partners/{partnerId:guid}/contacts", CreateContactAsync).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPatch("/partners/{partnerId:guid}/contacts/{contactId:guid}", PatchContactAsync)
            .AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPost("/partners/{partnerId:guid}/contacts/preview", PreviewContactAsync)
            .AddEndpointFilter<CsrfEndpointFilter>();
        group.MapGet("/access/catalog", GetAccessCatalogAsync);
        group.MapGet("/users/administrative-access", async (HttpContext context, [FromServices] AdministrativeAccess access) =>
            Results.Ok(new { canManage = await access.CanManageAsync(context) }));
        group.MapPut("/users/{userId:guid}/administrative-access",
            (HttpContext context, Guid userId, AdministrativeAccessRequest request, [FromServices] AdministrativeAccess access, CancellationToken ct) =>
                access.SetAsync(context, userId, request, ct)).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapGet("/users", ListInternalUsersAsync);
        group.MapPost("/users", ProvisionInternalUserAsync).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPost("/users/{userId:guid}/activation", ResendInternalActivationAsync)
            .AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPatch("/users/{userId:guid}", PatchInternalUserAsync).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPut("/users/{userId:guid}/profiles", PatchInternalUserProfilesAsync)
            .AddEndpointFilter<CsrfEndpointFilter>();

        return endpoints;
    }

    private static async Task<IResult> ListInternalUsersAsync(HttpContext context,
        [FromServices] ListInternalUsersHandler handler, CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _)) return Results.Forbid();
        if (!TryReadPage(context, out var page, out var pageSize, out var error)) return error!;
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await handler.ExecuteAsync(page, pageSize, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<IResult> ListPartnersAsync(
        HttpContext context,
        [FromServices] AdministrationService administration,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        if (!TryReadPage(context, out var page, out var pageSize, out var queryError))
        {
            return queryError!;
        }

        if (!TryGetQuery(context, "kind", out var kindValue)
            || !TryGetQuery(context, "state", out var stateValue))
        {
            return InvalidField("query", "A query parameter may only appear once.");
        }

        if (!TryParsePartnerKind(kindValue, out var kind))
        {
            return InvalidField("kind", "Kind must be individual or company.");
        }

        if (!TryParsePartnerState(stateValue, out var state))
        {
            return InvalidField("state", "State must be active or inactive.");
        }

        if (!TryGetSearch(context, out var search))
        {
            return InvalidField("search", "Specify search or q once.");
        }

        var partners = await administration.ListPartnersAsync(search, kind, state, page, pageSize, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(new PagedResponse<PartnerResponse>(
            partners.Items.Select(ToResponse).ToArray(),
            partners.TotalCount,
            partners.Page,
            partners.PageSize));
    }

    private static async Task<IResult> CreatePartnerAsync(
        HttpContext context,
        [FromServices] AdministrationService administration,
        [FromServices] JustinaAdministrationCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<CreatePartnerRequest>(context, cancellationToken).ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (!TryParsePartnerKind(request!.Kind, out var kind) || kind is null)
        {
            return InvalidField("kind", "Kind must be individual or company.");
        }

        if (kind == PartnerKind.Individual && request.Cnpj is not null)
        {
            return InvalidField("cnpj", "CNPJ only applies to a company partner.");
        }

        if (kind == PartnerKind.Company && request.Cpf is not null)
        {
            return InvalidField("cpf", "CPF only applies to an individual partner.");
        }

        if (!TryCreateAddress(request.Address, out var address, out var addressError))
        {
            return addressError!;
        }

        if (!TryCreateScope(request.MaximumScope, catalog, "maximumScope", out var scope, out var scopeError))
        {
            return scopeError!;
        }

        try
        {
            var partnerId = Guid.NewGuid();
            var partner = kind == PartnerKind.Individual
                ? await administration.RegisterIndividualPartnerAsync(
                    partnerId,
                    request.Name ?? string.Empty,
                    request.Cpf ?? string.Empty,
                    address!,
                    scope!,
                    cancellationToken).ConfigureAwait(false)
                : await administration.RegisterCompanyPartnerAsync(
                    partnerId,
                    request.Name ?? string.Empty,
                    request.Cnpj ?? string.Empty,
                    address!,
                    scope!,
                    cancellationToken).ConfigureAwait(false);
            return Results.Json(ToResponse(partner), statusCode: StatusCodes.Status201Created);
        }
        catch (ArgumentException exception)
        {
            return InvalidDomainField(exception);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidField("maximumScope", exception.Message);
        }
        catch (DbUpdateException)
        {
            return Conflict();
        }
    }

    private static async Task<IResult> PatchPartnerAsync(
        Guid partnerId,
        HttpContext context,
        [FromServices] AdministrationService administration,
        [FromServices] JustinaAdministrationCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<PatchPartnerRequest>(context, cancellationToken).ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (request!.ExpectedRevision is null or < 1)
        {
            return InvalidField("expectedRevision", "A positive expectedRevision is required.");
        }

        var current = await administration.FindPartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return Results.NotFound();
        }

        if (request.Name is null
            && request.Cpf is null
            && request.Cnpj is null
            && request.Address is null
            && request.State is null
            && request.MaximumScope is null)
        {
            return InvalidField("request", "At least one partner field must be supplied.");
        }

        if (request.Cpf is not null && current.Kind != PartnerKind.Individual)
        {
            return InvalidField("cpf", "CPF only applies to an individual partner.");
        }

        if (request.Cnpj is not null && current.Kind != PartnerKind.Company)
        {
            return InvalidField("cnpj", "CNPJ only applies to a company partner.");
        }

        if (!TryParsePartnerState(request.State, out var state))
        {
            return InvalidField("state", "State must be active or inactive.");
        }

        if (!TryCreateAddress(request.Address, current.Address, out var address, out var addressError))
        {
            return addressError!;
        }

        var scope = current.MaximumScope;
        if (request.MaximumScope is not null
            && !TryCreateScope(request.MaximumScope, catalog, "maximumScope", out scope, out var scopeError))
        {
            return scopeError!;
        }

        try
        {
            var partner = await administration.RevisePartnerAsync(
                partnerId,
                request.ExpectedRevision.Value,
                request.Name ?? current.Name,
                request.Cpf ?? current.Cpf,
                request.Cnpj ?? current.Cnpj,
                address!,
                scope!,
                state ?? current.State,
                cancellationToken).ConfigureAwait(false);
            return Results.Ok(ToResponse(partner));
        }
        catch (AccessRevisionConflictException)
        {
            return Conflict();
        }
        catch (AdministrationEntityNotFoundException)
        {
            return Results.NotFound();
        }
        catch (ArgumentException exception)
        {
            return InvalidDomainField(exception);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidField("maximumScope", exception.Message);
        }
        catch (DbUpdateException)
        {
            return Conflict();
        }
    }

    private static async Task<IResult> ListContactsAsync(
        Guid partnerId,
        HttpContext context,
        [FromServices] AdministrationService administration,
        [FromServices] JustinaAdministrationCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        if (!TryReadPage(context, out var page, out var pageSize, out var queryError))
        {
            return queryError!;
        }

        if (!TryGetQuery(context, "state", out var stateValue) || !TryParseContactState(stateValue, out var state))
        {
            return InvalidField("state", "State must be pending, active, or blocked.");
        }

        if (!TryGetSearch(context, out var search))
        {
            return InvalidField("search", "Specify search or q once.");
        }

        try
        {
            var partner = await administration.FindPartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
            if (partner is null)
            {
                return Results.NotFound();
            }

            var contacts = await administration.ListContactsAsync(
                partnerId,
                search,
                state,
                page,
                pageSize,
                cancellationToken).ConfigureAwait(false);
            var responses = new List<ContactResponse>(contacts.Items.Count);
            foreach (var contact in contacts.Items)
            {
                var access = await administration.FindContactAccessAsync(partnerId, contact.Id, cancellationToken)
                    .ConfigureAwait(false);
                responses.Add(ToResponse(partner, contact, access, catalog));
            }

            return Results.Ok(new PagedResponse<ContactResponse>(responses, contacts.TotalCount, page, pageSize));
        }
        catch (AdministrationEntityNotFoundException)
        {
            return Results.NotFound();
        }
    }

    private static async Task<IResult> CreateContactAsync(
        Guid partnerId,
        HttpContext context,
        [FromServices] AdministrationService administration,
        [FromServices] JustinaAdministrationCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out var adminUserId))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<CreateContactRequest>(context, cancellationToken).ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (!TryCreateAccessSetup(request!.AccessSetup, catalog, out var accessSetup, out var setupError))
        {
            return setupError!;
        }

        try
        {
            var contact = await administration.AddContactAsync(
                partnerId,
                Guid.NewGuid(),
                request.Name ?? string.Empty,
                request.Email ?? string.Empty,
                accessSetup,
                accessSetup is null ? null : adminUserId,
                cancellationToken).ConfigureAwait(false);
            var partner = await administration.FindPartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
            var access = await administration.FindContactAccessAsync(partnerId, contact.Id, cancellationToken)
                .ConfigureAwait(false);
            return Results.Json(ToResponse(partner!, contact, access, catalog), statusCode: StatusCodes.Status201Created);
        }
        catch (AccessRevisionConflictException)
        {
            return Conflict();
        }
        catch (AdministrationEntityNotFoundException exception)
        {
            return exception.EntityName == "Partner" ? Results.NotFound() : InvalidField("accessSetup", "Access level was not found.");
        }
        catch (ArgumentException exception)
        {
            return InvalidDomainField(exception);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidField("accessSetup", exception.Message);
        }
        catch (DbUpdateException exception) when (IsDuplicateContactEmail(exception))
        {
            return ContactEmailConflict();
        }
        catch (DbUpdateException)
        {
            return Conflict();
        }
    }

    private static async Task<IResult> PatchContactAsync(
        Guid partnerId,
        Guid contactId,
        HttpContext context,
        [FromServices] AdministrationService administration,
        [FromServices] JustinaAdministrationCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out var adminUserId))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<PatchContactRequest>(context, cancellationToken).ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (request!.ExpectedRevision is null or < 1)
        {
            return InvalidField("expectedRevision", "A positive expectedRevision is required.");
        }

        if (!TryParseContactState(request.State, out var state))
        {
            return InvalidField("state", "State must be pending, active, or blocked.");
        }

        if (!TryCreateAccessSetup(request.AccessSetup, catalog, out var accessSetup, out var setupError))
        {
            return setupError!;
        }

        try
        {
            PartnerContact contact;
            if (accessSetup is not null)
            {
                var currentAssignment = await administration.FindContactAccessAsync(
                    partnerId,
                    contactId,
                    cancellationToken).ConfigureAwait(false);
                var expectedAssignmentRevision = request.ExpectedAssignmentRevision ?? currentAssignment?.AccessRevision;
                if (expectedAssignmentRevision is < 1)
                {
                    return InvalidField("expectedAssignmentRevision", "Assignment revision must be positive.");
                }

                contact = await administration.ConfigureContactAccessAsync(
                    partnerId,
                    contactId,
                    request.ExpectedRevision.Value,
                    expectedAssignmentRevision,
                    accessSetup,
                    adminUserId,
                    cancellationToken,
                    request.Name,
                    request.Email,
                    state).ConfigureAwait(false);
            }
            else
            {
                contact = await administration.UpdateContactProfileAsync(
                    partnerId,
                    contactId,
                    request.ExpectedRevision.Value,
                    request.Name,
                    request.Email,
                    state,
                    adminUserId,
                    cancellationToken).ConfigureAwait(false);
            }

            var partner = await administration.FindPartnerAsync(partnerId, cancellationToken).ConfigureAwait(false);
            var assignment = await administration.FindContactAccessAsync(partnerId, contactId, cancellationToken)
                .ConfigureAwait(false);
            return partner is null
                ? Results.NotFound()
                : Results.Ok(ToResponse(partner, contact, assignment, catalog));
        }
        catch (AccessRevisionConflictException)
        {
            return Conflict();
        }
        catch (AdministrationEntityNotFoundException exception)
        {
            return exception.EntityName is "Partner" or "PartnerContact"
                ? Results.NotFound()
                : InvalidField("accessSetup", "Access level was not found.");
        }
        catch (ArgumentException exception)
        {
            return InvalidDomainField(exception);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidField(accessSetup is null ? "state" : "accessSetup", exception.Message);
        }
        catch (DbUpdateException exception) when (IsDuplicateContactEmail(exception))
        {
            return ContactEmailConflict();
        }
        catch (DbUpdateException)
        {
            return Conflict();
        }
    }

    private static async Task<IResult> PreviewContactAsync(
        Guid partnerId,
        HttpContext context,
        [FromServices] AdministrationService administration,
        [FromServices] JustinaAdministrationCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<PreviewContactRequest>(context, cancellationToken)
            .ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (request!.ExpectedPartnerRevision is null or < 1)
        {
            return InvalidField("expectedPartnerRevision", "A positive expectedPartnerRevision is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 256)
        {
            return InvalidField("name", "A contact name of at most 256 characters is required.");
        }

        if (!IsSingleMailbox(request.Email))
        {
            return InvalidField("email", "A valid single mailbox email is required.");
        }

        if (request.AccessSetup is null)
        {
            return InvalidField("accessSetup", "An access setup is required for a preview.");
        }

        if (!TryCreateAccessSetup(request.AccessSetup, catalog, out var accessSetup, out var setupError))
        {
            return setupError!;
        }

        try
        {
            var preview = await administration.PreviewNewContactAccessAsync(
                partnerId,
                request.Name.Trim(),
                request.Email!.Trim(),
                accessSetup!,
                request.ExpectedPartnerRevision.Value,
                cancellationToken).ConfigureAwait(false);
            var canActivate = preview.CanActivate;
            return Results.Ok(new ContactPreviewResponse(
                request.Name.Trim(),
                request.Email.Trim().ToLowerInvariant(),
                new EffectiveAccessResponse(
                    request.AccessSetup.AccessLevelId!.Value,
                    preview.SelectedLevelVersion,
                    1,
                    preview.Grants,
                    preview.VisibleMenus,
                    preview.Grants.Count > 0,
                    canActivate,
                    canActivate,
                    preview.PartnerAccessRevision)));
        }
        catch (AccessRevisionConflictException)
        {
            return Conflict();
        }
        catch (AdministrationEntityNotFoundException exception)
        {
            return exception.EntityName == "Partner" ? Results.NotFound() : InvalidField("accessSetup", "Access level was not found.");
        }
        catch (ArgumentException exception)
        {
            var field = string.Equals(exception.ParamName, "email", StringComparison.Ordinal)
                ? "email"
                : "name";
            return InvalidField(field, exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidField("accessSetup", exception.Message);
        }
    }

    private static async Task<IResult> GetAccessCatalogAsync(
        HttpContext context,
        [FromServices] JustinaAdministrationCatalog catalog,
        [FromServices] AdministrationService administration,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        Guid? partnerId = null;
        Partner? partner = null;
        if (!TryGetQuery(context, "partnerId", out var partnerIdValue))
        {
            return InvalidField("partnerId", "partnerId may only appear once.");
        }

        if (!string.IsNullOrWhiteSpace(partnerIdValue))
        {
            if (!Guid.TryParse(partnerIdValue, out var parsedPartnerId))
            {
                return InvalidField("partnerId", "partnerId must be a valid identifier.");
            }

            partner = await administration.FindPartnerAsync(parsedPartnerId, cancellationToken).ConfigureAwait(false);
            if (partner is null)
            {
                return Results.NotFound();
            }

            partnerId = parsedPartnerId;
        }

        var actions = catalog.Actions
            .Where(action => partner is null || (action.IsEnabled && action.IsPartnerAssignable && partner.MaximumScope.Contains(action.Grant)))
            .ToArray();
        var moduleKeys = actions.Select(action => action.Grant.ModuleKey).ToHashSet(StringComparer.Ordinal);
        var resourceKeys = actions.Select(action => (action.Grant.ModuleKey, action.Grant.ResourceKey)).ToHashSet();
        var levels = catalog.InitialAccessLevels
            .Where(level => partner is null || level.Grants.All(partner.MaximumScope.Contains))
            .Select(level => new AccessLevelResponse(
                level.DefinitionId,
                level.Name,
                1,
                level.Grants,
                level.VisibleMenus))
            .ToArray();
        return Results.Ok(new AccessCatalogResponse(
            partnerId,
            levels,
            catalog.Modules.Where(module => partner is null || moduleKeys.Contains(module.Key)).ToArray(),
            catalog.Resources.Where(resource => partner is null || resourceKeys.Contains((resource.ModuleKey, resource.Key))).ToArray(),
            actions.Select(action => new AccessActionResponse(
                action.Grant,
                action.DisplayName,
                action.IsEnabled,
                action.IsPartnerAssignable,
                partner is null || partner.MaximumScope.Contains(action.Grant))).ToArray(),
            catalog.Menus.Where(menu => menu.IsEnabled).ToArray()));
    }

    private static async Task<IResult> ProvisionInternalUserAsync(
        HttpContext context,
        [FromServices] ProvisionInternalUserHandler handler,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<ProvisionInternalUserRequest>(context, cancellationToken)
            .ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (string.IsNullOrWhiteSpace(request!.Name))
        {
            return InvalidField("name", "Name is required.");
        }

        if (request.Name.Trim().Length > 256)
        {
            return InvalidField("name", "Name must be at most 256 characters.");
        }

        if (!IsSingleMailbox(request.Email))
        {
            return InvalidField("email", "A valid single mailbox email is required.");
        }

        var publicRequest = context.Features.Get<PublicRequestContext>();
        if (publicRequest?.Audience != PublicAudience.Internal)
        {
            return Results.Forbid();
        }

        var level = request.Level ?? AdministrativeAccess.Member;
        if (!AdministrativeAccess.IsLevel(level)) return InvalidField("level", "Invalid administrative access level.");
        if (level != AdministrativeAccess.Member && !await context.RequestServices.GetRequiredService<AdministrativeAccess>().CanManageAsync(context))
            return Results.Forbid();

        try
        {
            var account = await handler.ExecuteAsync(
                request.Name.Trim(),
                request.Email!.Trim(),
                publicRequest.Origin,
                cancellationToken,
                request.Profiles, level).ConfigureAwait(false);
            return Results.Json(new InternalUserResponse(
                account.AdminUserId,
                request.Name.Trim(),
                account.Email,
                "invited",
                1), statusCode: StatusCodes.Status201Created);
        }
        catch (InternalEmailAlreadyInUseException)
        {
            return InternalEmailConflict();
        }
        catch (ArgumentException exception)
        {
            return InvalidDomainField(exception);
        }
        catch (InvalidOperationException)
        {
            return Conflict();
        }
        catch (DbUpdateException exception) when (exception.GetBaseException() is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_identity_users_normalized_email" or "UserNameIndex" })
        {
            return InternalEmailConflict();
        }
        catch (DbUpdateException)
        {
            return Conflict();
        }
    }

    private static async Task<IResult> ResendInternalActivationAsync(
        Guid userId,
        HttpContext context,
        [FromServices] ProvisionInternalUserHandler handler,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<ResendInternalActivationRequest>(context, cancellationToken)
            .ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (request!.ExpectedRevision is null or < 1)
        {
            return InvalidField("expectedRevision", "A positive expectedRevision is required.");
        }

        var publicRequest = context.Features.Get<PublicRequestContext>();
        if (publicRequest?.Audience != PublicAudience.Internal)
        {
            return Results.Forbid();
        }

        try
        {
            var revision = await handler.ResendAsync(
                userId,
                request.ExpectedRevision.Value,
                publicRequest.Origin,
                cancellationToken).ConfigureAwait(false);
            return Results.Json(
                new InternalActivationResentResponse(userId, "invited", revision),
                statusCode: StatusCodes.Status202Accepted);
        }
        catch (AccessRevisionConflictException)
        {
            return Conflict();
        }
        catch (AdministrationEntityNotFoundException)
        {
            return Results.NotFound();
        }
        catch (ArgumentException exception)
        {
            return InvalidDomainField(exception);
        }
        catch (InvalidOperationException)
        {
            return Conflict();
        }
        catch (DbUpdateException)
        {
            return Conflict();
        }
    }

    private static async Task<IResult> PatchInternalUserAsync(
        Guid userId,
        HttpContext context,
        [FromServices] PatchInternalUserHandler handler,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<PatchInternalUserRequest>(context, cancellationToken)
            .ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (request!.ExpectedRevision is null or < 1)
        {
            return InvalidField("expectedRevision", "A positive expectedRevision is required.");
        }

        if (request.Name is null && request.State is null)
        {
            return InvalidField("body", "At least one supported profile or state field is required.");
        }

        if (request.Name is not null
            && (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 256))
        {
            return InvalidField("name", "Name must contain 1 to 256 characters.");
        }

        if (request.State is not null && request.State is not ("active" or "blocked"))
        {
            return InvalidField("state", "State must be active or blocked.");
        }

        try
        {
            var result = await handler.ExecuteAsync(
                userId,
                request.ExpectedRevision.Value,
                request.Name,
                request.State,
                cancellationToken,
                await context.RequestServices.GetRequiredService<AdministrativeAccess>().CanManageAsync(context)).ConfigureAwait(false);
            return result.Status switch
            {
                PatchInternalUserStatus.Updated when result.User is { } user => Results.Ok(new InternalUserResponse(
                    user.Id,
                    user.Name,
                    user.Email,
                    user.State,
                    user.Revision)),
                PatchInternalUserStatus.ProtectedAccount => Results.Forbid(),
                PatchInternalUserStatus.NotFound => Results.NotFound(),
                PatchInternalUserStatus.RevisionConflict => Conflict(),
                PatchInternalUserStatus.InvalidStateTransition => InvalidField(
                    "state",
                    "Only an already active internal user can be blocked or unblocked; invited users must activate through their link."),
                _ => throw new InvalidOperationException("The internal user patch result is invalid.")
            };
        }
        catch (ArgumentException exception)
        {
            return InvalidDomainField(exception);
        }
    }

    private static async Task<IResult> PatchInternalUserProfilesAsync(
        Guid userId,
        HttpContext context,
        [FromServices] PatchInternalUserProfilesHandler handler,
        CancellationToken cancellationToken)
    {
        if (!TryGetAdministrator(context, out _))
        {
            return Results.Forbid();
        }

        var (request, valid) = await ReadRequestAsync<PatchInternalUserProfilesRequest>(context, cancellationToken)
            .ConfigureAwait(false);
        if (!valid)
        {
            return InvalidBody();
        }

        if (request!.ExpectedRevision is null or < 1)
        {
            return InvalidField("expectedRevision", "A positive expectedRevision is required.");
        }

        if (request.Profiles is null)
        {
            return InvalidField("profiles", "Profiles must be an explicit array; use an empty array to remove both profiles.");
        }

        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in request.Profiles)
        {
            if (profile is not (InternalProfileRoles.Lawyer or InternalProfileRoles.Commercial))
            {
                return InvalidField("profiles", "Only lawyer and commercial profiles can be managed here.");
            }

            if (!profiles.Add(profile))
            {
                return InvalidField("profiles", "A profile may appear only once.");
            }
        }

        var result = await handler.ExecuteAsync(
            userId,
            request.ExpectedRevision.Value,
            profiles,
            cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            PatchInternalUserProfilesStatus.Updated when result.User is { } user => Results.Ok(new InternalUserProfilesResponse(
                user.Id,
                user.Profiles,
                user.Revision)),
            PatchInternalUserProfilesStatus.NotFound => Results.NotFound(),
            PatchInternalUserProfilesStatus.RevisionConflict => Conflict(),
            _ => throw new InvalidOperationException("The internal user profile update result is invalid.")
        };
    }

    private static async Task<(T? Request, bool Valid)> ReadRequestAsync<T>(HttpContext context, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            var request = await context.Request.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false);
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

    private static bool TryCreateAddress(
        AddressRequest? request,
        out PartnerAddress? address,
        out IResult? error) =>
        TryCreateAddress(request, null, out address, out error);

    private static bool TryCreateAddress(
        AddressRequest? request,
        PartnerAddress? fallback,
        out PartnerAddress? address,
        out IResult? error)
    {
        address = null;
        error = null;
        if (request is null && fallback is not null)
        {
            address = fallback;
            return true;
        }

        if (request is null)
        {
            error = InvalidField("address", "Address is required.");
            return false;
        }

        try
        {
            address = new PartnerAddress(request.Street ?? string.Empty, request.City ?? string.Empty, request.State ?? string.Empty);
            return true;
        }
        catch (ArgumentException exception)
        {
            error = InvalidDomainField(exception);
            return false;
        }
    }

    private static bool TryCreateScope(
        PermissionGrantRequest[]? requests,
        JustinaAdministrationCatalog catalog,
        string field,
        out PartnerScope? scope,
        out IResult? error)
    {
        scope = null;
        error = null;
        var grants = new List<PermissionGrant>();
        foreach (var request in requests ?? [])
        {
            if (!TryCreateGrant(request, out var grant))
            {
                error = InvalidField(field, "Each permission requires moduleKey, resourceKey, and actionKey.");
                return false;
            }

            if (!catalog.CanGrantToPartner(grant!))
            {
                error = InvalidField(field, "The maximum scope contains a permission unavailable to partners.");
                return false;
            }

            grants.Add(grant!);
        }

        scope = PartnerScope.Create(grants);
        return true;
    }

    private static bool TryCreateAccessSetup(
        AccessSetupRequest? request,
        JustinaAdministrationCatalog catalog,
        out ContactAccessSetup? setup,
        out IResult? error)
    {
        setup = null;
        error = null;
        if (request is null)
        {
            return true;
        }

        if (request.AccessLevelId is null || request.AccessLevelId == Guid.Empty)
        {
            error = InvalidField("accessSetup.accessLevelId", "A valid access level ID is required.");
            return false;
        }

        if (request.Version is null or < 1)
        {
            error = InvalidField("accessSetup.version", "A positive access level version is required.");
            return false;
        }

        var adjustments = new List<PermissionAdjustment>();
        foreach (var requestAdjustment in request.Adjustments ?? [])
        {
            if (requestAdjustment?.IsGranted is null || !TryCreateGrant(requestAdjustment.Grant, out var grant))
            {
                error = InvalidField("accessSetup.adjustments", "Each adjustment requires a permission and isGranted value.");
                return false;
            }

            if (!catalog.CanGrantToPartner(grant!))
            {
                error = InvalidField("accessSetup.adjustments", "The selected permission is not available to partners.");
                return false;
            }

            adjustments.Add(new PermissionAdjustment(grant!, requestAdjustment.IsGranted.Value));
        }

        var visibleMenus = request.VisibleMenus ?? [];
        if (visibleMenus.Any(menu => !catalog.ContainsMenu(menu)))
        {
            error = InvalidField("accessSetup.visibleMenus", "A visible menu is not available in this host.");
            return false;
        }

        try
        {
            setup = new ContactAccessSetup(request.AccessLevelId.Value, request.Version.Value, adjustments, visibleMenus);
            return true;
        }
        catch (ArgumentException exception)
        {
            error = InvalidDomainField(exception);
            return false;
        }
    }

    private static bool TryCreateGrant(PermissionGrantRequest? request, out PermissionGrant? grant)
    {
        grant = null;
        if (request is null
            || string.IsNullOrWhiteSpace(request.ModuleKey)
            || string.IsNullOrWhiteSpace(request.ResourceKey)
            || string.IsNullOrWhiteSpace(request.ActionKey))
        {
            return false;
        }

        try
        {
            grant = new PermissionGrant(request.ModuleKey, request.ResourceKey, request.ActionKey);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static ContactResponse ToResponse(
        Partner partner,
        PartnerContact contact,
        ContactAccessAssignment? assignment,
        JustinaAdministrationCatalog catalog)
    {
        var effectiveGrants = assignment?.SnapshotGrants
            .Where(grant => partner.MaximumScope.Contains(grant) && catalog.CanGrantToPartner(grant))
            .ToArray() ?? [];
        var canActivate = partner.State == PartnerState.Active
            && contact.State != PartnerContactState.Blocked
            && effectiveGrants.Length > 0;
        return new ContactResponse(
            contact.Id,
            contact.PartnerId,
            contact.Name,
            contact.Email,
            ToWire(contact.State),
            contact.AccessRevision,
            new EffectiveAccessResponse(
                assignment?.SelectedLevelVersion.DefinitionId,
                assignment?.SelectedLevelVersion.Version,
                assignment?.AccessRevision,
                effectiveGrants,
                assignment?.VisibleMenus ?? Array.Empty<string>(),
                effectiveGrants.Length > 0,
                canActivate,
                canActivate && contact.State == PartnerContactState.Active,
                partner.AccessRevision,
                assignment?.SnapshotGrants ?? Array.Empty<PermissionGrant>()));
    }

    private static PartnerResponse ToResponse(Partner partner) => new(
        partner.Id,
        ToWire(partner.Kind),
        partner.Name,
        partner.Cpf,
        partner.Cnpj,
        new AddressResponse(partner.Address.Street, partner.Address.City, partner.Address.State),
        ToWire(partner.State),
        partner.MaximumScope.Grants,
        partner.AccessRevision);

    private static bool TryReadPage(HttpContext context, out int page, out int pageSize, out IResult? error)
    {
        page = 1;
        pageSize = 50;
        error = null;
        if (!TryGetQuery(context, "page", out var pageValue)
            || !TryGetQuery(context, "pageSize", out var pageSizeValue))
        {
            error = InvalidField("query", "A query parameter may only appear once.");
            return false;
        }

        if (pageValue is not null
            && (!int.TryParse(pageValue, out page) || page < 1))
        {
            error = InvalidField("page", "Page must be a positive integer.");
            return false;
        }

        if (pageSizeValue is not null
            && (!int.TryParse(pageSizeValue, out pageSize) || pageSize is < 1 or > 100))
        {
            error = InvalidField("pageSize", "Page size must be between one and one hundred.");
            return false;
        }

        if ((long)(page - 1) * pageSize > int.MaxValue)
        {
            error = InvalidField("page", "Page and pageSize exceed the maximum result offset.");
            return false;
        }

        return true;
    }

    private static bool TryGetQuery(HttpContext context, string name, out string? value)
    {
        value = null;
        if (!context.Request.Query.TryGetValue(name, out var values))
        {
            return true;
        }

        if (values.Count != 1)
        {
            return false;
        }

        value = values[0];
        return true;
    }

    private static bool TryGetSearch(HttpContext context, out string? search)
    {
        search = null;
        if (!TryGetQuery(context, "search", out var searchValue)
            || !TryGetQuery(context, "q", out var queryValue)
            || (searchValue is not null && queryValue is not null))
        {
            return false;
        }

        var value = searchValue ?? queryValue;
        search = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return true;
    }

    private static bool TryParsePartnerKind(string? value, out PartnerKind? kind)
    {
        kind = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        kind = value.Trim().ToLowerInvariant() switch
        {
            "individual" or "pf" => PartnerKind.Individual,
            "company" or "pj" => PartnerKind.Company,
            _ => null
        };
        return kind is not null;
    }

    private static bool TryParsePartnerState(string? value, out PartnerState? state)
    {
        state = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        state = value.Trim().ToLowerInvariant() switch
        {
            "active" => PartnerState.Active,
            "inactive" => PartnerState.Inactive,
            _ => null
        };
        return state is not null;
    }

    private static bool TryParseContactState(string? value, out PartnerContactState? state)
    {
        state = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        state = value.Trim().ToLowerInvariant() switch
        {
            "pending" => PartnerContactState.Pending,
            "active" => PartnerContactState.Active,
            "blocked" => PartnerContactState.Blocked,
            _ => null
        };
        return state is not null;
    }

    private static bool IsSingleMailbox(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        try
        {
            var normalized = email.Trim();
            var parsed = new MailAddress(normalized);
            return string.Equals(parsed.Address, normalized, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static IResult InvalidBody() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });

    private static IResult InvalidField(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        [field] = [message]
    });

    private static IResult InternalEmailConflict() => Results.ValidationProblem(
        new Dictionary<string, string[]> { ["email"] = ["Este e-mail já está cadastrado. Procure a conta existente ou use outro e-mail."] },
        statusCode: StatusCodes.Status409Conflict,
        title: "E-mail já cadastrado.");

    private static IResult ContactEmailConflict() => Results.ValidationProblem(
        new Dictionary<string, string[]>
        {
            ["email"] = ["Este e-mail já está associado a outro contato de parceiro."]
        },
        statusCode: StatusCodes.Status409Conflict,
        title: "E-mail já cadastrado.");

    private static bool IsDuplicateContactEmail(DbUpdateException exception) =>
        exception.GetBaseException() is PostgresException postgres
        && postgres.SqlState == PostgresErrorCodes.UniqueViolation
        && postgres.ConstraintName == "ux_partner_contacts_normalized_email";

    private static IResult InvalidDomainField(ArgumentException exception)
    {
        var field = exception.ParamName?.ToLowerInvariant() switch
        {
            "fullname" or "legalname" or "name" or "displayname" => "name",
            "cpf" => "cpf",
            "cnpj" => "cnpj",
            "email" => "email",
            "street" or "city" or "state" => $"address.{exception.ParamName!.ToLowerInvariant()}",
            "page" => "page",
            "pagesize" => "pageSize",
            _ => "request"
        };
        return InvalidField(field, exception.Message);
    }

    private static IResult Conflict() => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The resource changed or conflicts with an existing record.");

    private static string ToWire(PartnerKind kind) => kind == PartnerKind.Individual ? "individual" : "company";

    private static string ToWire(PartnerState state) => state == PartnerState.Active ? "active" : "inactive";

    private static string ToWire(PartnerContactState state) => state switch
    {
        PartnerContactState.Pending => "pending",
        PartnerContactState.Active => "active",
        PartnerContactState.Blocked => "blocked",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    private sealed record PagedResponse<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);

    private sealed record CreatePartnerRequest(
        string? Kind,
        string? Name,
        string? Cpf,
        string? Cnpj,
        AddressRequest? Address,
        PermissionGrantRequest[]? MaximumScope);

    private sealed record PatchPartnerRequest(
        long? ExpectedRevision,
        string? Name,
        string? Cpf,
        string? Cnpj,
        AddressRequest? Address,
        string? State,
        PermissionGrantRequest[]? MaximumScope);

    private sealed record CreateContactRequest(string? Name, string? Email, AccessSetupRequest? AccessSetup);

    private sealed record PatchContactRequest(
        long? ExpectedRevision,
        long? ExpectedAssignmentRevision,
        string? Name,
        string? Email,
        string? State,
        AccessSetupRequest? AccessSetup);

    private sealed record AddressRequest(string? Street, string? City, string? State);

    private sealed record PermissionGrantRequest(string? ModuleKey, string? ResourceKey, string? ActionKey);

    private sealed record PermissionAdjustmentRequest(PermissionGrantRequest? Grant, bool? IsGranted);

    private sealed record AccessSetupRequest(
        Guid? AccessLevelId,
        int? Version,
        PermissionAdjustmentRequest[]? Adjustments,
        string[]? VisibleMenus);

    private sealed record ProvisionInternalUserRequest(string? Name, string? Email, string[]? Profiles, string? Level = null);

    private sealed record PreviewContactRequest(
        string? Name,
        string? Email,
        long? ExpectedPartnerRevision,
        AccessSetupRequest? AccessSetup);

    private sealed record ResendInternalActivationRequest(long? ExpectedRevision);

    private sealed record PatchInternalUserRequest(long? ExpectedRevision, string? Name, string? State);

    private sealed record AddressResponse(string Street, string City, string State);

    private sealed record PartnerResponse(
        Guid Id,
        string Kind,
        string Name,
        string? Cpf,
        string? Cnpj,
        AddressResponse Address,
        string State,
        IReadOnlyList<PermissionGrant> MaximumScope,
        long AccessRevision);

    private sealed record ContactResponse(
        Guid Id,
        Guid PartnerId,
        string Name,
        string Email,
        string State,
        long AccessRevision,
        EffectiveAccessResponse EffectiveAccess);

    private sealed record EffectiveAccessResponse(
        Guid? AccessLevelId,
        int? SelectedLevelVersion,
        long? AssignmentRevision,
        IReadOnlyList<PermissionGrant> Grants,
        IReadOnlyList<string> VisibleMenus,
        bool HasEffectiveGrants,
        bool CanActivate,
        bool CanAuthenticate,
        long PartnerAccessRevision,
        IReadOnlyList<PermissionGrant>? SnapshotGrants = null);

    private sealed record AccessLevelResponse(
        Guid Id,
        string Name,
        int Version,
        IReadOnlyList<PermissionGrant> Grants,
        IReadOnlyList<string> VisibleMenus);

    private sealed record AccessActionResponse(
        PermissionGrant Grant,
        string DisplayName,
        bool IsEnabled,
        bool IsPartnerAssignable,
        bool IsWithinMaximumScope);

    private sealed record AccessCatalogResponse(
        Guid? PartnerId,
        IReadOnlyList<AccessLevelResponse> Levels,
        IReadOnlyList<JustinaModuleDefinition> Modules,
        IReadOnlyList<JustinaResourceDefinition> Resources,
        IReadOnlyList<AccessActionResponse> Actions,
        IReadOnlyList<JustinaMenuDefinition> Menus);

    private sealed record InternalUserResponse(Guid Id, string Name, string Email, string State, long Revision);

    private sealed record InternalUserProfilesResponse(Guid Id, IReadOnlyList<string> Profiles, long Revision);

    private sealed record InternalActivationResentResponse(Guid Id, string State, long Revision);

    private sealed record ContactPreviewResponse(string Name, string Email, EffectiveAccessResponse EffectiveAccess);
}
