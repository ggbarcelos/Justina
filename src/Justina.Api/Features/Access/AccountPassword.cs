using Justina.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Justina.Api.Infrastructure.Persistence;

namespace Justina.Api.Features.Access;

public sealed record AccountPasswordRequest(string? CurrentPassword, string? NewPassword, string? ConfirmPassword);

public sealed class AccountPasswordHandler(UserManager<AppIdentityUser> users, JustinaDbContext db)
{
    public async Task<IResult> GetAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session)
            return Results.Unauthorized();
        return Results.Ok(new { hasPassword = await users.HasPasswordAsync(session.User) });
    }

    public async Task<IResult> SetAsync(HttpContext context, AccountPasswordRequest request)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session)
            return Results.Unauthorized();
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length > 256
            || request.NewPassword != request.ConfirmPassword || request.CurrentPassword?.Length > 256)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["A nova senha e a confirmação devem coincidir."] });

        await using var transaction = await db.Database.BeginTransactionAsync(context.RequestAborted);
        var lockedId = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM justina.identity_users WHERE "Id" = {session.User.Id} FOR UPDATE
            """).SingleOrDefaultAsync(context.RequestAborted);
        if (lockedId == Guid.Empty) return Results.Unauthorized();
        var sessionStamp = session.User.SecurityStamp;
        var user = await users.FindByIdAsync(session.User.Id.ToString("D"));
        if (user is not null) await db.Entry(user).ReloadAsync(context.RequestAborted);
        if (user is null || user.SecurityStamp != sessionStamp)
            return Results.Unauthorized();
        var result = await users.HasPasswordAsync(user)
            ? await users.ChangePasswordAsync(user, request.CurrentPassword ?? string.Empty, request.NewPassword)
            : await users.AddPasswordAsync(user, request.NewPassword);
        if (!result.Succeeded)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["Não foi possível salvar a senha. Confira a senha atual e os requisitos da nova senha."] });
        await transaction.CommitAsync(context.RequestAborted);
        // Identity rotates the security stamp, invalidating all existing tickets including this one.
        return Results.NoContent();
    }
}
