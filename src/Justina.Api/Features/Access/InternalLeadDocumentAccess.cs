using Justina.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace Justina.Api.Features.Access;

/// <summary>
/// Restricts the approved internal lead and document actions to persisted Identity roles.
/// This is intentionally not a general role policy.
/// </summary>
internal static class InternalLeadDocumentAccess
{
    private const string AdministratorRole = "administrator";
    private const string LawyerRole = "lawyer";

    public static async Task<bool> HasAccessAsync(
        UserManager<AppIdentityUser> userManager,
        AppIdentityUser user)
    {
        if (await userManager.IsInRoleAsync(user, AdministratorRole).ConfigureAwait(false))
        {
            return true;
        }

        return await userManager.IsInRoleAsync(user, LawyerRole).ConfigureAwait(false);
    }
}
