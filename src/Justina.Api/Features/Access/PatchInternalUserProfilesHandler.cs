using Justina.AdminCore.Administration;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

public static class InternalProfileRoles
{
    public const string Lawyer = "lawyer";
    public const string Commercial = "commercial";
}

public sealed record PatchInternalUserProfilesRequest(long? ExpectedRevision, string[]? Profiles);

public sealed class PatchInternalUserProfilesHandler(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    TimeProvider timeProvider)
{
    public async Task<PatchInternalUserProfilesResult> ExecuteAsync(
        Guid adminUserId,
        long expectedRevision,
        IReadOnlySet<string> requestedProfiles,
        CancellationToken cancellationToken)
    {
        if (adminUserId == Guid.Empty)
        {
            throw new ArgumentException("An internal user ID is required.", nameof(adminUserId));
        }

        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        }

        ArgumentNullException.ThrowIfNull(requestedProfiles);
        if (requestedProfiles.Any(profile => profile is not (InternalProfileRoles.Lawyer or InternalProfileRoles.Commercial)))
        {
            throw new ArgumentException("Only lawyer and commercial profiles can be managed here.", nameof(requestedProfiles));
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var identityUserId = await dbContext.Users.AsNoTracking()
            .Where(item => item.AdminUserId == adminUserId)
            .Select(item => item.Id)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (identityUserId == Guid.Empty)
        {
            return PatchInternalUserProfilesResult.NotFound;
        }

        var lockedIdentityUserId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value"
                FROM justina.identity_users
                WHERE "Id" = {identityUserId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (lockedIdentityUserId == Guid.Empty)
        {
            return PatchInternalUserProfilesResult.NotFound;
        }

        var identityUser = await dbContext.Users.SingleOrDefaultAsync(
            item => item.Id == identityUserId,
            cancellationToken).ConfigureAwait(false);
        var adminUser = await dbContext.AdminUsers.SingleOrDefaultAsync(
            item => item.Id == adminUserId,
            cancellationToken).ConfigureAwait(false);
        if (identityUser is null
            || identityUser.AdminUserId != adminUserId
            || adminUser is null
            || adminUser.Audience != AdministrativeAudiences.Internal
            || adminUser.PartnerContactId is not null)
        {
            return PatchInternalUserProfilesResult.NotFound;
        }

        var lockedAdminUserId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM justina.admin_users
                WHERE id = {adminUserId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (lockedAdminUserId == Guid.Empty)
        {
            return PatchInternalUserProfilesResult.NotFound;
        }

        await dbContext.Entry(identityUser).ReloadAsync(cancellationToken).ConfigureAwait(false);
        await dbContext.Entry(adminUser).ReloadAsync(cancellationToken).ConfigureAwait(false);
        if (identityUser.AdminUserId != adminUserId
            || adminUser.Audience != AdministrativeAudiences.Internal
            || adminUser.PartnerContactId is not null)
        {
            return PatchInternalUserProfilesResult.NotFound;
        }

        if (adminUser.Revision != expectedRevision)
        {
            return PatchInternalUserProfilesResult.RevisionConflict;
        }

        var existingRoleNames = await userManager.GetRolesAsync(identityUser).ConfigureAwait(false);
        var currentProfiles = existingRoleNames
            .Where(profile => profile is InternalProfileRoles.Lawyer or InternalProfileRoles.Commercial)
            .ToHashSet(StringComparer.Ordinal);
        if (currentProfiles.SetEquals(requestedProfiles))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return PatchInternalUserProfilesResult.Updated(new InternalUserProfilesSnapshot(
                adminUser.Id,
                OrderProfiles(currentProfiles),
                adminUser.Revision));
        }

        var now = timeProvider.GetUtcNow();
        try
        {
            foreach (var profile in requestedProfiles.Except(currentProfiles, StringComparer.Ordinal))
            {
                if (!await EnsureRoleAsync(profile, cancellationToken).ConfigureAwait(false))
                {
                    return PatchInternalUserProfilesResult.RevisionConflict;
                }

                var added = await userManager.AddToRoleAsync(identityUser, profile).ConfigureAwait(false);
                if (!added.Succeeded)
                {
                    return PatchInternalUserProfilesResult.RevisionConflict;
                }
            }

            foreach (var profile in currentProfiles.Except(requestedProfiles, StringComparer.Ordinal))
            {
                var removed = await userManager.RemoveFromRoleAsync(identityUser, profile).ConfigureAwait(false);
                if (!removed.Succeeded)
                {
                    return PatchInternalUserProfilesResult.RevisionConflict;
                }
            }

            adminUser.Revise(expectedRevision, displayName: null, state: null, now);
            var stampResult = await userManager.UpdateSecurityStampAsync(identityUser).ConfigureAwait(false);
            if (!stampResult.Succeeded)
            {
                return PatchInternalUserProfilesResult.RevisionConflict;
            }

            var lockedSessionIds = await dbContext.Database.SqlQuery<Guid>($"""
                    SELECT id AS "Value"
                    FROM justina.auth_sessions
                    WHERE user_id = {identityUser.Id}
                        AND revoked_at IS NULL
                    ORDER BY id
                    FOR UPDATE
                    """)
                .ToArrayAsync(cancellationToken).ConfigureAwait(false);
            var activeSessions = await dbContext.AuthSessions
                .Where(item => lockedSessionIds.Contains(item.Id) && item.RevokedAt == null)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var session in activeSessions)
            {
                session.Revoke(now);
            }

            var activeSubscriptions = await dbContext.PushSubscriptions
                .Where(item => item.UserId == identityUser.Id && item.State == PushSubscriptionStates.Active)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var subscription in activeSubscriptions)
            {
                subscription.Revoke(now);
            }

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return PatchInternalUserProfilesResult.Updated(new InternalUserProfilesSnapshot(
                adminUser.Id,
                OrderProfiles(requestedProfiles),
                adminUser.Revision));
        }
        catch (AccessRevisionConflictException)
        {
            return PatchInternalUserProfilesResult.RevisionConflict;
        }
        catch (DbUpdateConcurrencyException)
        {
            return PatchInternalUserProfilesResult.RevisionConflict;
        }
        catch (DbUpdateException)
        {
            return PatchInternalUserProfilesResult.RevisionConflict;
        }
    }

    private async Task<bool> EnsureRoleAsync(string roleName, CancellationToken cancellationToken)
    {
        if (await roleManager.RoleExistsAsync(roleName).ConfigureAwait(false))
        {
            return true;
        }

        var created = await roleManager.CreateAsync(new IdentityRole<Guid>(roleName)).ConfigureAwait(false);
        return created.Succeeded || await roleManager.RoleExistsAsync(roleName).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> OrderProfiles(IEnumerable<string> profiles) =>
        profiles.Order(StringComparer.Ordinal).ToArray();
}

public sealed record InternalUserProfilesSnapshot(Guid Id, IReadOnlyList<string> Profiles, long Revision);

public sealed record PatchInternalUserProfilesResult(
    PatchInternalUserProfilesStatus Status,
    InternalUserProfilesSnapshot? User = null)
{
    public static PatchInternalUserProfilesResult NotFound { get; } = new(PatchInternalUserProfilesStatus.NotFound);
    public static PatchInternalUserProfilesResult RevisionConflict { get; } = new(PatchInternalUserProfilesStatus.RevisionConflict);

    public static PatchInternalUserProfilesResult Updated(InternalUserProfilesSnapshot user) =>
        new(PatchInternalUserProfilesStatus.Updated, user);
}

public enum PatchInternalUserProfilesStatus
{
    Updated,
    NotFound,
    RevisionConflict
}
