using Microsoft.AspNetCore.Identity;

namespace Justina.Api.Infrastructure.Identity;

public static class IdentityAudiences
{
    public const string Internal = "internal";
    public const string Partner = "partner";
}

public static class IdentityInvitationPurposes
{
    public const string InternalAccountActivation = "internal-account-activation";
}

public static class IdentityMessagePurposes
{
    public const string InternalAccountInvitation = "internal-account-invitation";
    public const string InternalPasswordRecovery = "internal-password-recovery";
    public const string InternalAccessCode = "internal-access-code";
    public const string PartnerAccessCode = "partner-access-code";
}

public static class IdentityPartnerAccessCodePurposes
{
    public const string PartnerLogin = "partner-login";
}

public static class IdentityDataProtectionPurposes
{
    // Cookie middleware derives a separate protector from each authentication scheme.
    public const string DashboardCookieScheme = "Justina.Dashboard";
    public const string PartnerCookieScheme = "Justina.Partner";
    public const string MessageDeliveryEnvelope = "Justina.IdentityMessageDelivery.v1";
}

public sealed class AppIdentityUser : IdentityUser<Guid>
{
    public Guid AdminUserId { get; set; }
}

public sealed class InternalAccountInvitation
{
    private InternalAccountInvitation()
    {
    }

    public InternalAccountInvitation(
        Guid id,
        Guid userId,
        long revision,
        string tokenDigest,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("An invitation ID is required.", nameof(id));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("An internal user ID is required.", nameof(userId));
        }

        if (revision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(revision), "Invitation revisions start at one.");
        }

        if (!IsSha256Digest(tokenDigest))
        {
            throw new ArgumentException("The invitation token must be stored as a SHA-256 digest.", nameof(tokenDigest));
        }

        if (expiresAt <= createdAt)
        {
            throw new ArgumentException("An invitation must expire after it was created.", nameof(expiresAt));
        }

        Id = id;
        UserId = userId;
        Purpose = IdentityInvitationPurposes.InternalAccountActivation;
        Revision = revision;
        TokenDigest = tokenDigest.ToLowerInvariant();
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Purpose { get; private set; } = IdentityInvitationPurposes.InternalAccountActivation;
    public long Revision { get; private set; }
    public string TokenDigest { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public long Version { get; private set; }

    public void Consume(DateTimeOffset consumedAt)
    {
        if (ConsumedAt is not null || RevokedAt is not null || consumedAt >= ExpiresAt || consumedAt < CreatedAt)
        {
            throw new InvalidOperationException("The invitation is not available for consumption.");
        }

        ConsumedAt = consumedAt;
        Version = checked(Version + 1);
    }

    public void Revoke(DateTimeOffset revokedAt)
    {
        if (ConsumedAt is not null || RevokedAt is not null || revokedAt < CreatedAt)
        {
            throw new InvalidOperationException("The invitation is not available for revocation.");
        }

        RevokedAt = revokedAt;
        Version = checked(Version + 1);
    }

    private static bool IsSha256Digest(string? value) =>
        value is { Length: 64 } && value.All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
}

public sealed class AuthSession
{
    private AuthSession()
    {
    }

    public AuthSession(
        Guid id,
        Guid userId,
        string audience,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        Guid? partnerId = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A session ID is required.", nameof(id));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A user ID is required.", nameof(userId));
        }

        if (audience is not (IdentityAudiences.Internal or IdentityAudiences.Partner))
        {
            throw new ArgumentException("The session audience is invalid.", nameof(audience));
        }

        if ((audience == IdentityAudiences.Partner) != (partnerId is not null && partnerId != Guid.Empty))
        {
            throw new ArgumentException("Partner sessions require a partner ID and internal sessions cannot have one.", nameof(partnerId));
        }

        if (expiresAt <= createdAt)
        {
            throw new ArgumentException("A session must expire after it was created.", nameof(expiresAt));
        }

        Id = id;
        UserId = userId;
        Audience = audience;
        PartnerId = partnerId;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid? PartnerId { get; private set; }
    public string Audience { get; private set; } = IdentityAudiences.Internal;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public long Version { get; private set; }

    public void Revoke(DateTimeOffset revokedAt)
    {
        if (revokedAt < CreatedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(revokedAt), "A session cannot be revoked before it was created.");
        }

        if (RevokedAt is null)
        {
            RevokedAt = revokedAt;
            Version = checked(Version + 1);
        }
    }
}

/// <summary>A single HMAC-keyed, expiring fixed-window counter for a login-code request/attempt.</summary>
public sealed class IdentityRateLimitBucket
{
    private IdentityRateLimitBucket()
    {
    }

    public string BucketKey { get; private set; } = string.Empty;
    public long Count { get; private set; }
    public DateTimeOffset WindowEndsAt { get; private set; }
}

public sealed class BootstrapState
{
    public const short SingletonId = 1;
    public const string BootstrapActorCode = "bootstrap-admin";

    private BootstrapState()
    {
    }

    public BootstrapState(Guid adminUserId, DateTimeOffset completedAt)
    {
        if (adminUserId == Guid.Empty)
        {
            throw new ArgumentException("The initial administrator ID is required.", nameof(adminUserId));
        }

        Id = SingletonId;
        AdminUserId = adminUserId;
        ActorCode = BootstrapActorCode;
        CompletedAt = completedAt;
        Version = 1;
    }

    public short Id { get; private set; } = SingletonId;
    public Guid AdminUserId { get; private set; }
    public string ActorCode { get; private set; } = BootstrapActorCode;
    public DateTimeOffset CompletedAt { get; private set; }
    public long Version { get; private set; }
}

public sealed class IdentityMessageDelivery
{
    private IdentityMessageDelivery()
    {
    }

    public IdentityMessageDelivery(
        Guid id,
        Guid userId,
        string purpose,
        string recipientEmail,
        string protectedEnvelope,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A delivery ID is required.", nameof(id));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A user ID is required.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(purpose) || purpose.Length > 64 || !purpose.All(IsPurposeCharacter))
        {
            throw new ArgumentException("A technical delivery purpose is required.", nameof(purpose));
        }

        if (string.IsNullOrWhiteSpace(recipientEmail) || recipientEmail.Length > 320)
        {
            throw new ArgumentException("A delivery email address is required.", nameof(recipientEmail));
        }

        if (string.IsNullOrWhiteSpace(protectedEnvelope))
        {
            throw new ArgumentException("The message envelope must be protected before persistence.", nameof(protectedEnvelope));
        }

        if (expiresAt <= createdAt)
        {
            throw new ArgumentException("A delivery must expire after it was created.", nameof(expiresAt));
        }

        Id = id;
        UserId = userId;
        Purpose = purpose;
        RecipientEmail = recipientEmail;
        ProtectedEnvelope = protectedEnvelope;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Purpose { get; private set; } = string.Empty;
    public string RecipientEmail { get; private set; } = string.Empty;
    public string? ProtectedEnvelope { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public DateTimeOffset? ExpiredAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public long Version { get; private set; }

    public void RecordAttempt(DateTimeOffset attemptedAt)
    {
        if (ProtectedEnvelope is null || AcceptedAt is not null || ExpiredAt is not null || CancelledAt is not null || attemptedAt < CreatedAt || attemptedAt >= ExpiresAt)
        {
            throw new InvalidOperationException("The identity message is not available for delivery.");
        }

        AttemptCount = checked(AttemptCount + 1);
        LastAttemptAt = attemptedAt;
        Version = checked(Version + 1);
    }

    public void MarkAccepted(DateTimeOffset acceptedAt)
    {
        if (ProtectedEnvelope is null || AcceptedAt is not null || ExpiredAt is not null || CancelledAt is not null || acceptedAt < CreatedAt || acceptedAt >= ExpiresAt)
        {
            throw new InvalidOperationException("The identity message is not available for acceptance.");
        }

        AcceptedAt = acceptedAt;
        ProtectedEnvelope = null;
        Version = checked(Version + 1);
    }

    public void MarkExpired(DateTimeOffset expiredAt)
    {
        if (ProtectedEnvelope is null || AcceptedAt is not null || ExpiredAt is not null || CancelledAt is not null || expiredAt < ExpiresAt)
        {
            throw new InvalidOperationException("The identity message is not available for expiry.");
        }

        ExpiredAt = expiredAt;
        ProtectedEnvelope = null;
        Version = checked(Version + 1);
    }

    public void Cancel(DateTimeOffset cancelledAt)
    {
        if (ProtectedEnvelope is null
            || AcceptedAt is not null
            || ExpiredAt is not null
            || CancelledAt is not null
            || cancelledAt < CreatedAt)
        {
            throw new InvalidOperationException("The identity message is not available for cancellation.");
        }

        CancelledAt = cancelledAt;
        ProtectedEnvelope = null;
        Version = checked(Version + 1);
    }

    private static bool IsPurposeCharacter(char value) =>
        value is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-' or '_';
}
