using System.Data;
using Justina.AdminCore.Administration;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

public sealed record InternalUserListItem(Guid Id, string Name, string Email, string State, long Revision,
    IReadOnlyList<string> Profiles, bool IsAdministrator, bool IsSuperadmin = false, bool IsBootstrap = false);

public sealed record InternalUserListPage(IReadOnlyList<InternalUserListItem> Items, int TotalCount, int Page, int PageSize);

public sealed class ListInternalUsersHandler(JustinaDbContext db)
{
    public async Task<InternalUserListPage> ExecuteAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var query = from admin in db.AdminUsers.AsNoTracking()
                    join identity in db.Users.AsNoTracking() on admin.Id equals identity.AdminUserId
                    where admin.Audience == AdministrativeAudiences.Internal && admin.PartnerContactId == null
                    select new { admin.Id, admin.DisplayName, identity.Email, admin.State, admin.Revision, IdentityId = identity.Id };
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(item => item.DisplayName ?? item.Email).ThenBy(item => item.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        var identityIds = rows.Select(item => item.IdentityId).ToArray();
        var roles = await (from assignment in db.UserRoles.AsNoTracking()
                           join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
                           where identityIds.Contains(assignment.UserId)
                           select new { assignment.UserId, role.Name }).ToArrayAsync(cancellationToken);
        var bootstrap = await db.BootstrapStates.Select(item => item.AdminUserId).SingleOrDefaultAsync(cancellationToken);
        var items = rows.Select(item => new InternalUserListItem(item.Id, item.DisplayName ?? item.Email ?? "",
            item.Email ?? "", item.State, item.Revision,
            roles.Where(role => role.UserId == item.IdentityId && role.Name is InternalProfileRoles.Lawyer or InternalProfileRoles.Commercial)
                .Select(role => role.Name!).Order(StringComparer.Ordinal).ToArray(),
            roles.Any(role => role.UserId == item.IdentityId && role.Name == "administrator"),
            roles.Any(role => role.UserId == item.IdentityId && role.Name == AdministrativeAccess.Superadmin),
            item.Id == bootstrap)).ToArray();
        await transaction.CommitAsync(cancellationToken);
        return new InternalUserListPage(items, total, page, pageSize);
    }
}
