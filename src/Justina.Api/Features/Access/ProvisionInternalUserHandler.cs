using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.AdminCore.Administration;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Justina.Api.Features.Access;

public sealed class InternalEmailAlreadyInUseException() : Exception;

public sealed class ProvisionInternalUserHandler(
    JustinaDbContext dbContext,
    HostIdentityAdapter hostIdentityAdapter,
    IdentityMessageEnvelopeProtector envelopeProtector,
    IOptions<IdentitySecurityOptions> identityOptions,
    TimeProvider timeProvider,
    UserManager<AppIdentityUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager)
{
    /// <summary>
    /// Creates an invited internal account and queues a protected, single-use activation message.
    /// The returned identity reference deliberately does not include the plaintext token.
    /// </summary>
    public async Task<HostIdentityAccount> ExecuteAsync(
        string displayName,
        string email,
        Uri trustedPublicOrigin,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? profiles = null,
        string level = AdministrativeAccess.Member)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (displayName.Trim().Length > 256)
        {
            throw new ArgumentException("Name must be at most 256 characters.", nameof(displayName));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        if (profiles is not null && profiles.Any(profile => profile is not (InternalProfileRoles.Lawyer or InternalProfileRoles.Commercial)))
            throw new ArgumentException("Only lawyer and commercial profiles are supported.", nameof(profiles));
        ArgumentNullException.ThrowIfNull(trustedPublicOrigin);
        if (!trustedPublicOrigin.IsAbsoluteUri || trustedPublicOrigin.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Internal activation links require a trusted HTTPS origin.", nameof(trustedPublicOrigin));
        }

        ValidateTrustedOrigin(trustedPublicOrigin);
        var normalizedEmail = userManager.NormalizeEmail(email.Trim());
        var normalizedName = userManager.NormalizeName(email.Trim());
        if (await dbContext.Users.AsNoTracking().AnyAsync(
                user => user.NormalizedEmail == normalizedEmail || user.NormalizedUserName == normalizedName,
                cancellationToken).ConfigureAwait(false))
        {
            throw new InternalEmailAlreadyInUseException();
        }
        var now = timeProvider.GetUtcNow();
        var adminUser = new AdminUserEntity(
            Guid.NewGuid(),
            AdministrativeAudiences.Internal,
            "invited",
            partnerContactId: null,
            revision: 1,
            now,
            now,
            displayName.Trim());
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        dbContext.AdminUsers.Add(adminUser);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var account = await hostIdentityAdapter.EnsureInternalAccountAsync(
            adminUser.Id,
            email.Trim(),
            cancellationToken).ConfigureAwait(false);

        var identityUser = await userManager.FindByIdAsync(account.IdentityUserId.ToString("D")).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The internal identity could not be created.");
        foreach (var profile in (profiles ?? []).Concat(AdministrativeAccess.Roles(level)).Distinct(StringComparer.Ordinal))
        {
            if (!await roleManager.RoleExistsAsync(profile).ConfigureAwait(false))
            {
                var created = await roleManager.CreateAsync(new IdentityRole<Guid>(profile)).ConfigureAwait(false);
                if (!created.Succeeded && !await roleManager.RoleExistsAsync(profile).ConfigureAwait(false))
                    throw new InvalidOperationException("The internal profile could not be created.");
            }
            if (!(await userManager.AddToRoleAsync(identityUser, profile).ConfigureAwait(false)).Succeeded)
                throw new InvalidOperationException("The internal profile could not be assigned.");
        }

        await QueueActivationAsync(account, trustedPublicOrigin, now, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return account;
    }

    /// <summary>Rotates an invited user's activation message after an optimistic revision check.</summary>
    public async Task<long> ResendAsync(
        Guid adminUserId,
        long expectedRevision,
        Uri trustedPublicOrigin,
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

        ArgumentNullException.ThrowIfNull(trustedPublicOrigin);
        ValidateTrustedOrigin(trustedPublicOrigin);

        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var adminUser = await dbContext.AdminUsers.SingleOrDefaultAsync(
            item => item.Id == adminUserId && item.Audience == AdministrativeAudiences.Internal,
            cancellationToken).ConfigureAwait(false);
        if (adminUser is null)
        {
            throw new AdministrationEntityNotFoundException("InternalUser");
        }

        if (adminUser.Revision != expectedRevision)
        {
            throw new AccessRevisionConflictException(expectedRevision, adminUser.Revision);
        }

        if (!string.Equals(adminUser.State, "invited", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Only an invited internal user can receive an activation message.");
        }

        var identityUser = await dbContext.Users.SingleOrDefaultAsync(
            item => item.AdminUserId == adminUserId,
            cancellationToken).ConfigureAwait(false)
            ?? throw new AdministrationEntityNotFoundException("InternalUser");

        adminUser.Revise(expectedRevision, displayName: null, state: null, now);
        var account = new HostIdentityAccount(
            identityUser.Id,
            adminUser.Id,
            AdministrativeAudiences.Internal,
            identityUser.Email ?? throw new InvalidOperationException("The internal account has no email address."),
            identityUser.EmailConfirmed);
        await QueueActivationAsync(account, trustedPublicOrigin, now, cancellationToken).ConfigureAwait(false);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return adminUser.Revision;
    }

    private async Task QueueActivationAsync(
        HostIdentityAccount account,
        Uri trustedPublicOrigin,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {

        var invitationRevision = checked(1 + (await dbContext.AccountInvitations
            .Where(item => item.UserId == account.IdentityUserId
                && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation)
            .Select(item => (long?)item.Revision)
            .MaxAsync(cancellationToken)
            .ConfigureAwait(false) ?? 0));
        var existingInvitations = await dbContext.AccountInvitations
            .Where(item => item.UserId == account.IdentityUserId
                && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation
                && item.ConsumedAt == null
                && item.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var oldInvitation in existingInvitations)
        {
            oldInvitation.Revoke(now);
        }

        var pendingDeliveries = await dbContext.IdentityMessageDeliveries
            .Where(item => item.UserId == account.IdentityUserId
                && item.Purpose == IdentityMessagePurposes.InternalAccountInvitation
                && item.AcceptedAt == null
                && item.ExpiredAt == null
                && item.CancelledAt == null
                && item.ExpiresAt > now)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var pendingDelivery in pendingDeliveries)
        {
            if (pendingDelivery.ProtectedEnvelope is not null)
            {
                pendingDelivery.Cancel(now);
            }
        }

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
        var invitation = new InternalAccountInvitation(
            Guid.NewGuid(),
            account.IdentityUserId,
            invitationRevision,
            digest,
            now,
            now + identityOptions.Value.InvitationLifetime);
        dbContext.AccountInvitations.Add(invitation);

        var activationUri = new UriBuilder(new Uri(trustedPublicOrigin, "/activate"))
        {
            Query = $"token={Uri.EscapeDataString(token)}"
        }.Uri;
        var envelope = JsonSerializer.Serialize(new InternalActivationMessage(
            account.Email,
            "Ative sua conta Justina",
            activationUri.AbsoluteUri,
            invitation.ExpiresAt));
        dbContext.IdentityMessageDeliveries.Add(new IdentityMessageDelivery(
            Guid.NewGuid(),
            account.IdentityUserId,
            IdentityMessagePurposes.InternalAccountInvitation,
            account.Email,
            envelopeProtector.Protect(envelope),
            now,
            invitation.ExpiresAt));
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateTrustedOrigin(Uri trustedPublicOrigin)
    {
        if (!trustedPublicOrigin.IsAbsoluteUri || trustedPublicOrigin.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Internal activation links require a trusted HTTPS origin.", nameof(trustedPublicOrigin));
        }
    }

    private sealed record InternalActivationMessage(
        string Recipient,
        string Subject,
        string ActivationLink,
        DateTimeOffset ExpiresAt);
}
