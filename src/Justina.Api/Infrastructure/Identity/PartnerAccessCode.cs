namespace Justina.Api.Infrastructure.Identity;

/// <summary>
/// A short-lived, single-use partner login code. Only the HMAC digest is stored here; the
/// plaintext code is confined to a Data Protection protected identity-message envelope.
/// </summary>
public sealed class PartnerAccessCode
{
    private PartnerAccessCode()
    {
    }

    public PartnerAccessCode(
        Guid id,
        Guid userId,
        Guid? partnerId,
        Guid? contactId,
        string normalizedEmail,
        string hmacDigest,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        int maxFailedAttempts = 5,
        int failedAttempts = 0,
        DateTimeOffset? lastFailedAt = null)
    {
        if (id == Guid.Empty || userId == Guid.Empty || ((partnerId is null) != (contactId is null)) || partnerId == Guid.Empty || contactId == Guid.Empty)
        {
            throw new ArgumentException("Partner access code identity references are required.");
        }

        if (string.IsNullOrWhiteSpace(normalizedEmail) || normalizedEmail.Length > 320
            || !string.Equals(normalizedEmail, normalizedEmail.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("A normalized partner email is required.", nameof(normalizedEmail));
        }

        if (!IsSha256Digest(hmacDigest))
        {
            throw new ArgumentException("Partner access codes must be stored as an HMAC-SHA256 digest.", nameof(hmacDigest));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxFailedAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(failedAttempts);
        if (failedAttempts > maxFailedAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempts));
        }

        if ((failedAttempts == 0) != (lastFailedAt is null))
        {
            throw new ArgumentException("A partner access failure streak must include its last-failure time.", nameof(lastFailedAt));
        }

        if (expiresAt <= issuedAt)
        {
            throw new ArgumentException("A partner access code must expire after it is issued.", nameof(expiresAt));
        }

        Id = id;
        UserId = userId;
        PartnerId = partnerId;
        ContactId = contactId;
        NormalizedEmail = normalizedEmail;
        HmacDigest = hmacDigest.ToLowerInvariant();
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
        MaxFailedAttempts = maxFailedAttempts;
        FailedAttempts = failedAttempts;
        LastFailedAt = lastFailedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid? PartnerId { get; private set; }
    public Guid? ContactId { get; private set; }
    public string NormalizedEmail { get; private set; } = string.Empty;
    public string HmacDigest { get; private set; } = string.Empty;
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public int FailedAttempts { get; private set; }
    public int MaxFailedAttempts { get; private set; }
    public DateTimeOffset? LastFailedAt { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public long Version { get; private set; }

    public bool IsAvailable(DateTimeOffset now) =>
        now >= IssuedAt
        && now < ExpiresAt
        && ConsumedAt is null
        && RevokedAt is null;

    /// <returns>True when the failure count is at the configured limit after this failure.</returns>
    public bool TryRecordFailure(DateTimeOffset failedAt)
    {
        if (!IsAvailable(failedAt))
        {
            return false;
        }

        LastFailedAt = failedAt;
        if (FailedAttempts < MaxFailedAttempts)
        {
            FailedAttempts = checked(FailedAttempts + 1);
        }

        Version = checked(Version + 1);
        return FailedAttempts >= MaxFailedAttempts;
    }

    public bool TryConsume(DateTimeOffset consumedAt)
    {
        if (!IsAvailable(consumedAt))
        {
            return false;
        }

        ConsumedAt = consumedAt;
        FailedAttempts = 0;
        LastFailedAt = null;
        Version = checked(Version + 1);
        return true;
    }

    public bool TryRevoke(DateTimeOffset revokedAt)
    {
        if (RevokedAt is not null || ConsumedAt is not null || revokedAt < IssuedAt)
        {
            return false;
        }

        RevokedAt = revokedAt;
        Version = checked(Version + 1);
        return true;
    }

    /// <summary>Returns the consecutive failure count to carry into every replacement code.</summary>
    public int GetFailureCountForReissue(DateTimeOffset issuedAt, TimeSpan failureCooldown)
    {
        if (issuedAt < IssuedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(issuedAt));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(failureCooldown, TimeSpan.Zero);
        if (LastFailedAt is not DateTimeOffset lastFailedAt)
        {
            return 0;
        }

        return issuedAt < lastFailedAt || issuedAt - lastFailedAt < failureCooldown
            ? FailedAttempts
            : 0;
    }

    private static bool IsSha256Digest(string? value) =>
        value is { Length: 64 } && value.All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
}
