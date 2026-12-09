using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

public sealed record AdministrativeAccessRequest(long ExpectedRevision, string? Level);

public sealed class AdministrativeAccess(JustinaDbContext db, UserManager<AppIdentityUser> users, TimeProvider clock)
{
    public const string Administrator = "administrator";
    public const string Superadmin = "superadmin";
    public const string Member = "member";

    public static bool IsLevel(string? level) => level is Member or Administrator or Superadmin;
    public static string[] Roles(string level) => level switch
    {
        Superadmin => [Administrator, Superadmin],
        Administrator => [Administrator],
        _ => []
    };

    public Task<bool> CanManageAsync(HttpContext context) =>
        context.Items[SessionValidator.ValidatedSessionItemKey] is ValidatedSession { Session.Audience: IdentityAudiences.Internal } actor
            ? users.IsInRoleAsync(actor.User, Superadmin)
            : Task.FromResult(false);

    public async Task<IResult> SetAsync(HttpContext context, Guid userId, AdministrativeAccessRequest request, CancellationToken ct)
    {
        if (!await CanManageAsync(context)) return Results.Forbid();
        if (!IsLevel(request.Level) || request.ExpectedRevision < 1)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["level"] = ["Informe um nível de acesso e uma revisão válidos."] });

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(824206735109)", ct);
        if (!await CanManageAsync(context)) return Results.Forbid();

        var user = await db.Users.SingleOrDefaultAsync(item => item.AdminUserId == userId, ct);
        var account = await db.AdminUsers.SingleOrDefaultAsync(item => item.Id == userId &&
            item.Audience == IdentityAudiences.Internal && item.PartnerContactId == null, ct);
        if (user is null || account is null) return Results.NotFound();
        if (account.Revision != request.ExpectedRevision) return Results.Conflict();
        if (request.Level != Superadmin && await IsBootstrapAsync(userId, ct))
            return Results.Problem(statusCode: 409, title: "O superadmin inicial deve manter seu nível de acesso.");

        var current = await users.GetRolesAsync(user);
        var desired = Roles(request.Level!);
        foreach (var role in current.Where(role => role is Administrator or Superadmin).Except(desired))
            if (!(await users.RemoveFromRoleAsync(user, role)).Succeeded) return Results.Conflict();
        foreach (var role in desired.Except(current))
            if (!(await users.AddToRoleAsync(user, role)).Succeeded) return Results.Conflict();

        account.Revise(request.ExpectedRevision, null, null, clock.GetUtcNow());
        try
        {
            if (!(await users.UpdateSecurityStampAsync(user)).Succeeded) return Results.Conflict();
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        return Results.Ok(new { revision = account.Revision });
    }

    public Task<bool> IsBootstrapAsync(Guid id, CancellationToken ct) =>
        db.BootstrapStates.AnyAsync(item => item.AdminUserId == id, ct);
}
