using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Justina.Api.Infrastructure.Identity;

/// <summary>Explicit one-shot creation and activation of the first internal administrator.</summary>
public sealed class BootstrapAdminJob(
    JustinaDbContext dbContext,
    UserManager<AppIdentityUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    IdentityMessageEnvelopeProtector envelopeProtector,
    IOptions<IdentitySecurityOptions> identityOptions)
{
    private const string AdministratorRole = "administrator";
    private const string SuperAdministratorRole = "superadmin";
    private const long BootstrapAdvisoryLock = 0x4A555354494E4101;

    /// <summary>
    /// Creates the first administrator, or explicitly reissues that same user's invitation.
    /// The transaction-scoped PostgreSQL lock serializes all bootstrap attempts, including
    /// attempts configured with different email addresses.
    /// </summary>
    public async Task ExecuteAsync(IConfiguration configuration, bool reissue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var email = configuration["BootstrapAdmin:Email"]?.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new InvalidOperationException("BootstrapAdmin:Email must contain the initial administrator email.");
        }

        var normalizedEmail = userManager.NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            throw new InvalidOperationException("BootstrapAdmin:Email could not be normalized.");
        }

        var activationOriginValue = configuration["TrustedProxy:DashboardOrigin"];
        if (!Uri.TryCreate(activationOriginValue, UriKind.Absolute, out var activationOrigin)
            || activationOrigin.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(activationOrigin.UserInfo)
            || !string.IsNullOrEmpty(activationOrigin.Query)
            || !string.IsNullOrEmpty(activationOrigin.Fragment))
        {
            throw new InvalidOperationException("TrustedProxy:DashboardOrigin must be a trusted HTTPS dashboard origin.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await AcquireBootstrapLockAsync(transaction, cancellationToken).ConfigureAwait(false);
        var marker = await dbContext.BootstrapStates.SingleOrDefaultAsync(
            item => item.Id == BootstrapState.SingletonId,
            cancellationToken).ConfigureAwait(false);

        if (marker is not null)
        {
            await HandleExistingBootstrapAsync(marker, normalizedEmail, reissue, activationOrigin, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (reissue)
        {
            throw new InvalidOperationException("No initial administrator exists to reissue an activation for.");
        }

        var now = DateTimeOffset.UtcNow;
        var adminUserId = Guid.NewGuid();
        var adminUser = new AdminUserEntity(
            adminUserId,
            AdministrativeAudiences.Internal,
            "invited",
            partnerContactId: null,
            revision: 1,
            now,
            now,
            email);
        dbContext.AdminUsers.Add(adminUser);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var identityUser = new AppIdentityUser
        {
            Id = Guid.NewGuid(),
            AdminUserId = adminUserId,
            UserName = email,
            Email = email,
            EmailConfirmed = false,
            LockoutEnabled = true
        };
        var createResult = await userManager.CreateAsync(identityUser).ConfigureAwait(false);
        EnsureSucceeded(createResult, "create the initial internal identity");

        var role = await roleManager.FindByNameAsync(AdministratorRole).ConfigureAwait(false);
        if (role is null)
        {
            var roleResult = await roleManager.CreateAsync(new IdentityRole<Guid>(AdministratorRole)).ConfigureAwait(false);
            EnsureSucceeded(roleResult, "create the administrator role");
        }

        var assignment = await userManager.AddToRoleAsync(identityUser, AdministratorRole).ConfigureAwait(false);
        EnsureSucceeded(assignment, "assign the administrator role to the initial identity");

        if (!await roleManager.RoleExistsAsync(SuperAdministratorRole).ConfigureAwait(false))
        {
            var superRole = await roleManager.CreateAsync(new IdentityRole<Guid>(SuperAdministratorRole)).ConfigureAwait(false);
            EnsureSucceeded(superRole, "create the superadmin role");
        }
        var superAssignment = await userManager.AddToRoleAsync(identityUser, SuperAdministratorRole).ConfigureAwait(false);
        EnsureSucceeded(superAssignment, "assign the superadmin role to the initial identity");

        await QueueActivationAsync(identityUser, now, activationOrigin, cancellationToken).ConfigureAwait(false);
        dbContext.BootstrapStates.Add(new BootstrapState(adminUserId, now));
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleExistingBootstrapAsync(
        BootstrapState marker,
        string normalizedEmail,
        bool reissue,
        Uri activationOrigin,
        CancellationToken cancellationToken)
    {
        var initialUser = await dbContext.Users.SingleOrDefaultAsync(
            item => item.AdminUserId == marker.AdminUserId,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The bootstrap marker points to a missing identity.");
        if (!string.Equals(initialUser.NormalizedEmail, normalizedEmail, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Bootstrap is already complete for a different configured email.");
        }

        if (!reissue)
        {
            return;
        }

        var adminUser = await dbContext.AdminUsers.SingleOrDefaultAsync(
            item => item.Id == marker.AdminUserId && item.Audience == AdministrativeAudiences.Internal,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The bootstrap marker does not point to an internal user.");
        var hasConsumedInvitation = await dbContext.AccountInvitations.AnyAsync(
            item => item.UserId == initialUser.Id
                && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation
                && item.ConsumedAt != null,
            cancellationToken).ConfigureAwait(false);
        if (adminUser.State != "invited" || initialUser.EmailConfirmed || hasConsumedInvitation)
        {
            throw new InvalidOperationException("Only the same invited initial identity can receive a new activation before first use.");
        }

        await QueueActivationAsync(initialUser, DateTimeOffset.UtcNow, activationOrigin, cancellationToken).ConfigureAwait(false);
    }

    private async Task QueueActivationAsync(
        AppIdentityUser identityUser,
        DateTimeOffset now,
        Uri activationOrigin,
        CancellationToken cancellationToken)
    {
        var invitationRevision = checked(1 + (await dbContext.AccountInvitations
            .Where(item => item.UserId == identityUser.Id
                && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation)
            .Select(item => (long?)item.Revision)
            .MaxAsync(cancellationToken)
            .ConfigureAwait(false) ?? 0));
        var openInvitations = await dbContext.AccountInvitations
            .Where(item => item.UserId == identityUser.Id
                && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation
                && item.ConsumedAt == null
                && item.RevokedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var invitation in openInvitations)
        {
            invitation.Revoke(now);
        }

        var pendingDeliveries = await dbContext.IdentityMessageDeliveries
            .Where(item => item.UserId == identityUser.Id
                && item.Purpose == IdentityMessagePurposes.InternalAccountInvitation
                && item.AcceptedAt == null
                && item.ExpiredAt == null
                && item.CancelledAt == null
                && item.ExpiresAt > now)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var delivery in pendingDeliveries)
        {
            if (delivery.ProtectedEnvelope is not null)
            {
                delivery.Cancel(now);
            }
        }

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
        var expiresAt = now + identityOptions.Value.InvitationLifetime;
        dbContext.AccountInvitations.Add(new InternalAccountInvitation(
            Guid.NewGuid(), identityUser.Id, invitationRevision, digest, now, expiresAt));
        var activationUri = new UriBuilder(new Uri(activationOrigin, "/activate"))
        {
            Query = $"token={Uri.EscapeDataString(token)}"
        }.Uri;
        var envelope = JsonSerializer.Serialize(new InternalActivationMessage(
            identityUser.Email ?? throw new InvalidOperationException("The initial identity has no email address."),
            "Ative sua conta Justina",
            activationUri.AbsoluteUri,
            expiresAt));
        dbContext.IdentityMessageDeliveries.Add(new IdentityMessageDelivery(
            Guid.NewGuid(),
            identityUser.Id,
            IdentityMessagePurposes.InternalAccountInvitation,
            identityUser.Email!,
            envelopeProtector.Protect(envelope),
            now,
            expiresAt));
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task AcquireBootstrapLockAsync(IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        var connection = transaction.GetDbTransaction().Connection
            ?? throw new InvalidOperationException("The bootstrap database connection is unavailable.");
        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "SELECT pg_advisory_xact_lock(@lock_key)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "lock_key";
        parameter.Value = BootstrapAdvisoryLock;
        command.Parameters.Add(parameter);
        await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureSucceeded(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not {operation}: {string.Join(", ", result.Errors.Select(error => error.Code))}.");
        }
    }

    private sealed record InternalActivationMessage(string Recipient, string Subject, string ActivationLink, DateTimeOffset ExpiresAt);
}
