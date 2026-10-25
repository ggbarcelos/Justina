using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

public sealed record ActivateInternalAccountRequest(string? Token, string? NewPassword);

public sealed class ActivateInternalAccountEndpoint
{
    public static async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.GetPublicRequestContext().Audience != PublicAudience.Internal)
        {
            return Results.Unauthorized();
        }

        ActivateInternalAccountRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<ActivateInternalAccountRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return InvalidRequest();
        }
        catch (InvalidOperationException)
        {
            return InvalidRequest();
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.Token)
            || request.Token.Length > 512
            || string.IsNullOrWhiteSpace(request.NewPassword)
            || request.NewPassword.Length > 256)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["token"] = ["A valid invitation token and new password are required."]
            });
        }

        var handler = context.RequestServices.GetRequiredService<ActivateInternalAccountHandler>();
        return await handler.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static IResult InvalidRequest() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });
}

public sealed class ActivateInternalAccountHandler(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    TimeProvider timeProvider)
{
    public async Task<IResult> ExecuteAsync(
        ActivateInternalAccountRequest request,
        CancellationToken cancellationToken)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Token!))).ToLowerInvariant();
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var invitation = await dbContext.AccountInvitations
            .SingleOrDefaultAsync(item => item.Purpose == IdentityInvitationPurposes.InternalAccountActivation
                && item.TokenDigest == digest,
                cancellationToken)
            .ConfigureAwait(false);
        if (invitation is null
            || invitation.ConsumedAt is not null
            || invitation.RevokedAt is not null
            || now < invitation.CreatedAt
            || now >= invitation.ExpiresAt)
        {
            return InvalidInvitation();
        }

        var user = await userManager.FindByIdAsync(invitation.UserId.ToString("D")).ConfigureAwait(false);
        if (user is null || user.AdminUserId == Guid.Empty || user.EmailConfirmed)
        {
            return InvalidInvitation();
        }

        var adminUser = await dbContext.AdminUsers
            .SingleOrDefaultAsync(item => item.Id == user.AdminUserId, cancellationToken)
            .ConfigureAwait(false);
        if (adminUser is null
            || adminUser.Audience != AdministrativeAudiences.Internal
            || adminUser.State != "invited"
            || adminUser.PartnerContactId is not null)
        {
            return InvalidInvitation();
        }

        var passwordResult = await userManager.AddPasswordAsync(user, request.NewPassword!).ConfigureAwait(false);
        if (!passwordResult.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.ValidationProblem(passwordResult.Errors
                .GroupBy(error => error.Code, StringComparer.Ordinal)
                .ToDictionary(
                    group => string.IsNullOrWhiteSpace(group.Key) ? "password" : group.Key,
                    group => group.Select(error => error.Description).ToArray(),
                    StringComparer.Ordinal));
        }

        user.EmailConfirmed = true;
        var confirmationResult = await userManager.UpdateAsync(user).ConfigureAwait(false);
        if (!confirmationResult.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return InvalidInvitation();
        }

        invitation.Consume(now);
        var adminEntry = dbContext.Entry(adminUser);
        adminEntry.Property(item => item.Revision).OriginalValue = adminUser.Revision;
        adminEntry.Property(item => item.Revision).CurrentValue = checked(adminUser.Revision + 1);
        adminEntry.Property(item => item.State).CurrentValue = "active";
        adminEntry.Property(item => item.UpdatedAt).CurrentValue = now;

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return InvalidInvitation();
        }

        return Results.NoContent();
    }

    private static IResult InvalidInvitation() => Results.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "Invitation is invalid or expired.");
}

\n