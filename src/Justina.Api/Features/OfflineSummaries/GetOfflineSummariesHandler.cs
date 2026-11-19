using System.Security.Cryptography;
using System.Text;
using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Justina.Api.Features.OfflineSummaries;

/// <summary>Reads the currently authorized, minimal offline summary for one session.</summary>
public sealed class GetOfflineSummariesHandler(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    JustinaAdministrationCatalog catalog,
    JustinaPartnerAccessAuthorizationPolicy partnerAccessPolicy,
    IConfiguration configuration,
    TimeProvider timeProvider)
{
    private static readonly PermissionGrant LeadReadGrant = new(
        JustinaAdministrationCatalog.ModuleKeys.Leads,
        JustinaAdministrationCatalog.ResourceKeys.Lead,
        JustinaAdministrationCatalog.ActionKeys.ReadLead);

    public async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var audience = context.Features.Get<PublicRequestContext>()?.Audience;
        if (audience is not (PublicAudience.Internal or PublicAudience.Partner)
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated)
        {
            return Results.Unauthorized();
        }

        if (audience == PublicAudience.Internal)
        {
            if (validated.Session.Audience != IdentityAudiences.Internal
                || validated.Session.PartnerId is not null)
            {
                return Results.Forbid();
            }

            var isAdministrator = await userManager.IsInRoleAsync(validated.User, "administrator").ConfigureAwait(false);
            var isLawyer = await userManager.IsInRoleAsync(validated.User, "lawyer").ConfigureAwait(false);
            if (!isAdministrator && !isLawyer)
            {
                return Results.Forbid();
            }
        }
        else if (validated.Session.Audience != IdentityAudiences.Partner
            || validated.Session.PartnerId is not Guid sessionPartnerId
            || validated.PartnerIdentity?.PartnerId != sessionPartnerId
            || !catalog.CanGrantToPartner(LeadReadGrant)
            || !await partnerAccessPolicy.IsAllowedAsync(validated.User.AdminUserId, LeadReadGrant, cancellationToken)
                .ConfigureAwait(false))
        {
            return Results.Forbid();
        }

        var aliasKey = configuration["OfflineSummaries:AliasKey"];
        if (string.IsNullOrWhiteSpace(aliasKey) || Encoding.UTF8.GetByteCount(aliasKey) < 32)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var attendances = dbContext.Attendances.AsNoTracking().Where(item => !item.IsDeleted);
        if (audience == PublicAudience.Partner)
        {
            attendances = attendances.Where(item => item.PartnerId == validated.PartnerIdentity!.PartnerId);
        }

        var rows = await attendances
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id)
            .Select(item => new { item.Id, item.Stage, item.Status, item.PendingCount })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        var permissionsVersion = audience == PublicAudience.Partner
            ? validated.PartnerIdentity!.PermissionsVersion
            : await CreateInternalPermissionsVersionAsync(userManager, validated.User).ConfigureAwait(false);
        var syncedAt = timeProvider.GetUtcNow();
        var response = new OfflineSummaryResponse(
            permissionsVersion,
            syncedAt,
            syncedAt.AddHours(24),
            Array.AsReadOnly(rows.Select(item => new OfflineSummaryItem(
                CreateAlias(aliasKey, validated.User.AdminUserId, item.Id),
                item.Stage,
                item.Status,
                item.PendingCount)).ToArray()));
        return Results.Ok(response);
    }

    private static async Task<string> CreateInternalPermissionsVersionAsync(
        UserManager<AppIdentityUser> userManager,
        AppIdentityUser user)
    {
        var roles = await userManager.GetRolesAsync(user).ConfigureAwait(false);
        var canonicalRoles = string.Join('\n', roles.Order(StringComparer.OrdinalIgnoreCase));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRoles))).ToLowerInvariant();
    }

    private static string CreateAlias(string key, Guid userId, Guid attendanceId)
    {
        var message = Encoding.UTF8.GetBytes($"{userId:N}:{attendanceId:N}");
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), message);
        return "osa_" + Convert.ToBase64String(hash.AsSpan(0, 18))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
