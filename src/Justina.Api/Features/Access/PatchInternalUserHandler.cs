using Justina.AdminCore.Administration;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

public sealed class PatchInternalUserHandler(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    TimeProvider timeProvider)
{
    public async Task<PatchInternalUserResult> ExecuteAsync(
        Guid userId,
        long expectedRevision,
        string? name,
        string? state,
        CancellationToken cancellationToken, bool canManageAdministrativeAccess = false)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("An internal user ID is required.", nameof(userId));
        }

        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        }

        if (name is not null && (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 256))
        {
            throw new ArgumentException("Name must contain 1 to 256 characters.", nameof(name));
        }

        if (state is not null && state is not ("active" or "blocked"))
        {
            throw new ArgumentException("State must be active or blocked.", nameof(state));
        }

        if (name is null && state is null)
        {
            throw new ArgumentException("At least one supported profile or state field is required.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var identityUserId = await dbContext.Users
            .Where(item => item.AdminUserId == userId)
            .Select(item => item.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (identityUserId == Guid.Empty)
        {
            return PatchInternalUserResult.NotFound;
        }

        var lockedIdentityUserId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value"
                FROM justina.identity_users
                WHERE "Id" = {identityUserId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (lockedIdentityUserId == Guid.Empty)
        {
            return PatchInternalUserResult.NotFound;
        }

        var identityUser = await dbContext.Users
            .SingleOrDefaultAsync(item => item.Id == identityUserId, cancellationToken)
            .ConfigureAwait(false);
        if (identityUser is null)
        {
            return PatchInternalUserResult.NotFound;
        }

        await dbContext.Entry(identityUser).ReloadAsync(cancellationToken).ConfigureAwait(false);
        if (identityUser.AdminUserId != userId)
        {
            return PatchInternalUserResult.NotFound;
        }

        var lockedAdminUserId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM justina.admin_users
                WHERE id = {userId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (lockedAdminUserId == Guid.Empty)
        {
            return PatchInternalUserResult.NotFound;
        }

        var adminUser = await dbContext.AdminUsers.SingleOrDefaultAsync(
            item => item.Id == userId && item.Audience == AdministrativeAudiences.Internal,
            cancellationToken).ConfigureAwait(false);
        if (adminUser is null)
        {
            return PatchInternalUserResult.NotFound;
        }

        await dbContext.Entry(adminUser).ReloadAsync(cancellationToken).ConfigureAwait(false);
        if (adminUser.Audience != AdministrativeAudiences.Internal || adminUser.PartnerContactId is not null)
        {
            return PatchInternalUserResult.NotFound;
        }

        if (adminUser.Revision != expectedRevision)
        {
            return PatchInternalUserResult.RevisionConflict;
        }

        if (state is not null)
        {
            var roles = await userManager.GetRolesAsync(identityUser);
            if ((!canManageAdministrativeAccess && roles.Any(role => role is AdministrativeAccess.Administrator or AdministrativeAccess.Superadmin))
                || (state == "blocked" && await dbContext.BootstrapStates.AnyAsync(item => item.AdminUserId == userId, cancellationToken)))
                return new PatchInternalUserResult(PatchInternalUserStatus.ProtectedAccount);
        }

        var stateChanged = state is not null && !string.Equals(adminUser.State, state, StringComparison.Ordinal);
        if (stateChanged && adminUser.State is not ("active" or "blocked"))
        {
            return PatchInternalUserResult.InvalidStateTransition;
        }

        var now = timeProvider.GetUtcNow();
        try
        {
            adminUser.Revise(expectedRevision, name, state, now);

            if (stateChanged)
            {
                var stampResult = await userManager.UpdateSecurityStampAsync(identityUser).ConfigureAwait(false);
                if (!stampResult.Succeeded)
                {
                    return PatchInternalUserResult.RevisionConflict;
                }

                var lockedSessionIds = await dbContext.Database.SqlQuery<Guid>($"""
                        SELECT id AS "Value"
                        FROM justina.auth_sessions
                        WHERE user_id = {identityUser.Id}
                            AND revoked_at IS NULL
                        ORDER BY id
                        FOR UPDATE
                        """)
                    .ToArrayAsync(cancellationToken)
                    .ConfigureAwait(false);
                var activeSessions = await dbContext.AuthSessions
                    .Where(item => lockedSessionIds.Contains(item.Id) && item.RevokedAt == null)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                foreach (var session in activeSessions)
                {
                    session.Revoke(now);
                }

                var activeSubscriptions = await dbContext.PushSubscriptions
                    .Where(item => item.UserId == identityUser.Id && item.State == PushSubscriptionStates.Active)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                foreach (var subscription in activeSubscriptions)
                {
                    subscription.Revoke(now);
                }
            }

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return PatchInternalUserResult.Updated(new InternalUserSnapshot(
                adminUser.Id,
                adminUser.DisplayName ?? identityUser.Email ?? string.Empty,
                identityUser.Email ?? string.Empty,
                adminUser.State,
                adminUser.Revision));
        }
        catch (AccessRevisionConflictException)
        {
            return PatchInternalUserResult.RevisionConflict;
        }
        catch (DbUpdateConcurrencyException)
        {
            return PatchInternalUserResult.RevisionConflict;
        }
        catch (DbUpdateException)
        {
            return PatchInternalUserResult.RevisionConflict;
        }
    }
}

public sealed record InternalUserSnapshot(
    Guid Id,
    string Name,
    string Email,
    string State,
    long Revision);

public sealed record PatchInternalUserResult(PatchInternalUserStatus Status, InternalUserSnapshot? User = null)
{
    public static PatchInternalUserResult NotFound { get; } = new(PatchInternalUserStatus.NotFound);
    public static PatchInternalUserResult RevisionConflict { get; } = new(PatchInternalUserStatus.RevisionConflict);
    public static PatchInternalUserResult InvalidStateTransition { get; } = new(PatchInternalUserStatus.InvalidStateTransition);

    public static PatchInternalUserResult Updated(InternalUserSnapshot user) =>
        new(PatchInternalUserStatus.Updated, user);
}

public enum PatchInternalUserStatus
{
    Updated,
    NotFound,
    RevisionConflict,
    InvalidStateTransition,
    ProtectedAccount
}
