using System.Text.RegularExpressions;
using Justina.Api.Infrastructure.Identity;

namespace Justina.Api.Features.Notifications;

public static class NotificationChannels
{
    public const string Push = "push";
    public const string Teams = "teams";
}

public static class PushSubscriptionStates
{
    public const string Active = "active";
    public const string Revoked = "revoked";
    public const string Expired = "expired";
}

public static class NotificationStates
{
    public const string Pending = "pending";
    public const string Processing = "processing";
    public const string Accepted = "accepted";
    public const string Unknown = "unknown";
    public const string Failed = "failed";
    public const string Expired = "expired";
}

public static class DeliveryAttemptStates
{
    public const string Started = "started";
    public const string Accepted = "accepted";
    public const string Unknown = "unknown";
    public const string Failed = "failed";
}

/// <summary>Pure notification policy shared by producers and the durable delivery worker.</summary>
public static class NotificationRules
{
    public const int DefaultTtlSeconds = NotificationDeliveryOptions.DefaultTimeToLiveSeconds;
    public const int MaximumAttempts = 8;
    // Exceeds the transport request ceiling (two minutes), including a recovery margin.
    public static readonly TimeSpan AttemptLease = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan TransportTimeout = TimeSpan.FromMinutes(2);
    public static bool IsSupportedEvent(string? eventType) => eventType is { Length: > 0 and <= 100 }
        && eventType.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');

    public static bool IsRequiredPush(string? audience, string? eventType, string? channel) =>
        audience == IdentityAudiences.Internal
        && channel == NotificationChannels.Push
        && eventType is "meeting.forwarded" or "meeting.participant.assigned";

    public static DateTimeOffset NextAttemptAt(DateTimeOffset now, int attempt, TimeSpan? retryAfter, double jitterFraction)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);
        if (jitterFraction is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(jitterFraction));
        var exponentialSeconds = Math.Min(3600, 5 * Math.Pow(2, Math.Min(attempt - 1, 10)));
        var jittered = TimeSpan.FromSeconds(exponentialSeconds * (1 + jitterFraction));
        var requested = retryAfter is { } serverDelay && serverDelay > jittered ? serverDelay : jittered;
        return now.ToUniversalTime() + (requested > TimeSpan.FromHours(24) ? TimeSpan.FromHours(24) : requested);
    }

    public static DateTimeOffset ExpiresAt(DateTimeOffset createdAt, TimeSpan? ttl = null)
    {
        var duration = ttl ?? TimeSpan.FromSeconds(DefaultTtlSeconds);
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromHours(24)) throw new ArgumentOutOfRangeException(nameof(ttl));
        return createdAt.ToUniversalTime() + duration;
    }
}

public sealed class NotificationDeliveryOptions
{
    public const string SectionName = "Notifications:Delivery";
    public const int DefaultTimeToLiveSeconds = 60 * 60;
    public const int MinimumTimeToLiveSeconds = 60;
    public const int MaximumTimeToLiveSeconds = 24 * 60 * 60;

    public int TimeToLiveSeconds { get; set; } = DefaultTimeToLiveSeconds;

    public static bool IsValid(NotificationDeliveryOptions? options) =>
        options is not null
        && options.TimeToLiveSeconds is >= MinimumTimeToLiveSeconds and <= MaximumTimeToLiveSeconds;
}

/// <summary>
/// A browser push capability. The endpoint and auth secret are represented only by their
/// protected ciphertexts; EndpointHash exists solely to detect an already-bound endpoint.
/// </summary>
public sealed class PushSubscription
{
    private PushSubscription()
    {
    }

    public PushSubscription(
        Guid id,
        Guid userId,
        string audience,
        string origin,
        string endpointHash,
        string protectedEndpoint,
        string p256dh,
        string protectedAuth,
        string vapidKeyId,
        Guid authSessionId,
        DateTimeOffset? expirationTime,
        DateTimeOffset createdAt)
    {
        Id = NotificationValue.RequiredId(id, nameof(id));
        UserId = NotificationValue.RequiredId(userId, nameof(userId));
        Audience = NotificationValue.Audience(audience, nameof(audience));
        Origin = NotificationValue.Origin(origin, nameof(origin));
        EndpointHash = NotificationValue.Sha256Digest(endpointHash, nameof(endpointHash));
        ProtectedEndpoint = NotificationValue.RequiredMaterial(protectedEndpoint, nameof(protectedEndpoint));
        P256dh = NotificationValue.RequiredText(p256dh, 256, nameof(p256dh));
        ProtectedAuth = NotificationValue.RequiredMaterial(protectedAuth, nameof(protectedAuth));
        VapidKeyId = NotificationValue.TechnicalCode(vapidKeyId, 128, nameof(vapidKeyId));
        AuthSessionId = NotificationValue.RequiredId(authSessionId, nameof(authSessionId));
        CreatedAt = NotificationValue.Utc(createdAt);
        if (expirationTime is not null && expirationTime <= CreatedAt)
        {
            throw new ArgumentException("A push subscription expiration must be after it was created.", nameof(expirationTime));
        }

        ExpirationTime = expirationTime?.ToUniversalTime();
        State = PushSubscriptionStates.Active;
        UpdatedAt = CreatedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Audience { get; private set; } = IdentityAudiences.Internal;
    public string Origin { get; private set; } = string.Empty;
    public string EndpointHash { get; private set; } = string.Empty;
    public string ProtectedEndpoint { get; private set; } = string.Empty;
    public string P256dh { get; private set; } = string.Empty;
    public string ProtectedAuth { get; private set; } = string.Empty;
    public string VapidKeyId { get; private set; } = string.Empty;
    public Guid AuthSessionId { get; private set; }
    public DateTimeOffset? ExpirationTime { get; private set; }
    public string State { get; private set; } = PushSubscriptionStates.Active;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public long Version { get; private set; }

    public void Revoke(DateTimeOffset revokedAt)
    {
        revokedAt = NotificationValue.Utc(revokedAt);
        if (revokedAt < CreatedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(revokedAt));
        }

        if (State != PushSubscriptionStates.Active)
        {
            return;
        }

        State = PushSubscriptionStates.Revoked;
        RevokedAt = revokedAt;
        UpdatedAt = revokedAt;
        Version = checked(Version + 1);
    }

    public void MarkExpired(DateTimeOffset expiredAt)
    {
        expiredAt = NotificationValue.Utc(expiredAt);
        if (State != PushSubscriptionStates.Active || ExpirationTime is null || ExpirationTime > expiredAt)
        {
            throw new InvalidOperationException("The push subscription is not expired.");
        }

        State = PushSubscriptionStates.Expired;
        UpdatedAt = expiredAt;
        Version = checked(Version + 1);
    }
}

/// <summary>One user and origin's choice for a notification event and channel.</summary>
public sealed class NotificationPreference
{
    private NotificationPreference()
    {
    }

    public NotificationPreference(
        Guid userId,
        string audience,
        string origin,
        string eventType,
        string channel,
        bool isEnabled,
        DateTimeOffset updatedAt)
    {
        UserId = NotificationValue.RequiredId(userId, nameof(userId));
        Audience = NotificationValue.Audience(audience, nameof(audience));
        Origin = NotificationValue.Origin(origin, nameof(origin));
        EventType = NotificationValue.TechnicalCode(eventType, 100, nameof(eventType));
        Channel = NotificationValue.Channel(channel, audience, nameof(channel));
        IsEnabled = isEnabled;
        CreatedAt = NotificationValue.Utc(updatedAt);
        UpdatedAt = CreatedAt;
        Version = 1;
    }

    public Guid UserId { get; private set; }
    public string Audience { get; private set; } = IdentityAudiences.Internal;
    public string Origin { get; private set; } = string.Empty;
    public string EventType { get; private set; } = string.Empty;
    public string Channel { get; private set; } = string.Empty;
    public bool IsEnabled { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public long Version { get; private set; }

    public void Update(bool isEnabled, long expectedVersion, DateTimeOffset updatedAt)
    {
        if (expectedVersion != Version)
        {
            throw new InvalidOperationException("The notification preference has changed.");
        }

        updatedAt = NotificationValue.Utc(updatedAt);
        if (updatedAt < UpdatedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(updatedAt));
        }

        IsEnabled = isEnabled;
        UpdatedAt = updatedAt;
        Version = checked(Version + 1);
    }
}

/// <summary>
/// Durable channel-specific notification intent. A provider accepting a request records
/// Accepted; this model deliberately has no Delivered state.
/// </summary>
public sealed class Notification
{
    private Notification()
    {
    }

    public Notification(
        Guid id,
        Guid eventId,
        Guid recipientUserId,
        Guid? subscriptionId,
        Guid createdByUserId,
        string audience,
        string origin,
        string channel,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        Id = NotificationValue.RequiredId(id, nameof(id));
        EventId = NotificationValue.RequiredId(eventId, nameof(eventId));
        RecipientUserId = NotificationValue.RequiredId(recipientUserId, nameof(recipientUserId));
        SubscriptionId = subscriptionId is null ? null : NotificationValue.RequiredId(subscriptionId.Value, nameof(subscriptionId));
        CreatedByUserId = NotificationValue.RequiredId(createdByUserId, nameof(createdByUserId));
        Audience = NotificationValue.Audience(audience, nameof(audience));
        Origin = NotificationValue.Origin(origin, nameof(origin));
        Channel = NotificationValue.Channel(channel, audience, nameof(channel));
        if ((Channel == NotificationChannels.Push) != (SubscriptionId is not null))
        {
            throw new ArgumentException("Push intents require a subscription; Teams intents do not.", nameof(subscriptionId));
        }

        CreatedAt = NotificationValue.Utc(createdAt);
        ExpiresAt = NotificationValue.Utc(expiresAt);
        if (ExpiresAt <= CreatedAt)
        {
            throw new ArgumentException("A notification must expire after it was created.", nameof(expiresAt));
        }

        Status = NotificationStates.Pending;
        AttemptCount = 0;
        NextAttemptAt = CreatedAt;
        UpdatedAt = CreatedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public Guid RecipientUserId { get; private set; }
    public Guid? SubscriptionId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string Audience { get; private set; } = IdentityAudiences.Internal;
    public string Origin { get; private set; } = string.Empty;
    public string Channel { get; private set; } = string.Empty;
    public string Status { get; private set; } = NotificationStates.Pending;
    public int AttemptCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public string? LastFailureCode { get; private set; }
    public long Version { get; private set; }

    public DeliveryAttempt BeginAttempt(DateTimeOffset startedAt)
    {
        startedAt = NotificationValue.Utc(startedAt);
        if (Status is not (NotificationStates.Pending or NotificationStates.Unknown)
            || ExpiresAt <= startedAt
            || NextAttemptAt is null
            || NextAttemptAt > startedAt
            || startedAt < UpdatedAt)
        {
            throw new InvalidOperationException("The notification is not eligible for another attempt.");
        }

        AttemptCount = checked(AttemptCount + 1);
        LastAttemptAt = startedAt;
        NextAttemptAt = null;
        Status = NotificationStates.Processing;
        UpdatedAt = startedAt;
        Version = checked(Version + 1);
        return new DeliveryAttempt(Id, AttemptCount, startedAt);
    }

    public bool OwnsActiveAttempt(DeliveryAttempt attempt, DateTimeOffset now) =>
        Status == NotificationStates.Processing
        && attempt.NotificationId == Id
        && attempt.AttemptNumber == AttemptCount
        && attempt.Status == DeliveryAttemptStates.Started
        && UpdatedAt + NotificationRules.AttemptLease > now;

    public void RenewAttempt(DeliveryAttempt attempt, DateTimeOffset now)
    {
        now = NotificationValue.Utc(now);
        if (!OwnsActiveAttempt(attempt, now) || now < UpdatedAt)
            throw new InvalidOperationException("The delivery attempt no longer owns an active claim.");
        UpdatedAt = now;
        Version = checked(Version + 1);
    }

    public void CompleteAttempt(
        DeliveryAttempt attempt,
        string outcome,
        DateTimeOffset completedAt,
        DateTimeOffset? nextAttemptAt = null,
        string? failureCode = null)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        completedAt = NotificationValue.Utc(completedAt);
        if (Status != NotificationStates.Processing
            || attempt.NotificationId != Id
            || attempt.AttemptNumber != AttemptCount
            || attempt.Status != DeliveryAttemptStates.Started)
        {
            throw new InvalidOperationException("The delivery attempt does not match the current notification attempt.");
        }

        if (LastAttemptAt is null || completedAt < LastAttemptAt)
        {
            throw new ArgumentOutOfRangeException(nameof(completedAt));
        }

        nextAttemptAt = nextAttemptAt?.ToUniversalTime();
        if (nextAttemptAt is not null && nextAttemptAt < completedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(nextAttemptAt));
        }

        var validatedOutcome = NotificationValue.AttemptOutcome(outcome, nameof(outcome));
        var validatedFailure = failureCode is null
            ? null
            : NotificationValue.TechnicalCode(failureCode, 100, nameof(failureCode));
        if (validatedOutcome == DeliveryAttemptStates.Accepted && (nextAttemptAt is not null || validatedFailure is not null))
        {
            throw new ArgumentException("An accepted attempt cannot schedule another attempt or include a failure code.", nameof(nextAttemptAt));
        }

        attempt.Complete(validatedOutcome, completedAt, validatedFailure);
        LastFailureCode = validatedFailure;
        UpdatedAt = completedAt;
        switch (validatedOutcome)
        {
            case DeliveryAttemptStates.Accepted:
                Status = NotificationStates.Accepted;
                AcceptedAt = completedAt;
                NextAttemptAt = null;
                break;
            case DeliveryAttemptStates.Unknown:
                Status = NotificationStates.Unknown;
                NextAttemptAt = nextAttemptAt;
                break;
            case DeliveryAttemptStates.Failed when nextAttemptAt is not null:
                Status = NotificationStates.Pending;
                NextAttemptAt = nextAttemptAt;
                break;
            case DeliveryAttemptStates.Failed:
                Status = NotificationStates.Failed;
                NextAttemptAt = null;
                break;
        }

        Version = checked(Version + 1);
    }

    public void MarkExpired(DateTimeOffset expiredAt)
    {
        expiredAt = NotificationValue.Utc(expiredAt);
        if (Status is not (NotificationStates.Pending or NotificationStates.Unknown) || ExpiresAt > expiredAt)
        {
            throw new InvalidOperationException("The notification is not eligible to expire.");
        }

        Status = NotificationStates.Expired;
        NextAttemptAt = null;
        UpdatedAt = expiredAt;
        Version = checked(Version + 1);
    }
}

/// <summary>One durable record of a transport attempt; outcome never claims device delivery.</summary>
public sealed class DeliveryAttempt
{
    private DeliveryAttempt()
    {
    }

    internal DeliveryAttempt(Guid notificationId, int attemptNumber, DateTimeOffset startedAt)
    {
        Id = Guid.NewGuid();
        NotificationId = NotificationValue.RequiredId(notificationId, nameof(notificationId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attemptNumber);
        AttemptNumber = attemptNumber;
        StartedAt = NotificationValue.Utc(startedAt);
        Status = DeliveryAttemptStates.Started;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid NotificationId { get; private set; }
    public int AttemptNumber { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string Status { get; private set; } = DeliveryAttemptStates.Started;
    public string? FailureCode { get; private set; }
    public long Version { get; private set; }

    internal void Complete(string outcome, DateTimeOffset completedAt, string? failureCode)
    {
        if (Status != DeliveryAttemptStates.Started)
        {
            throw new InvalidOperationException("A completed delivery attempt cannot be changed.");
        }

        completedAt = NotificationValue.Utc(completedAt);
        if (completedAt < StartedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(completedAt));
        }

        Status = NotificationValue.AttemptOutcome(outcome, nameof(outcome));
        CompletedAt = completedAt;
        FailureCode = failureCode;
        Version = checked(Version + 1);
    }
}

internal static class NotificationValue
{
    private static readonly Regex TechnicalCodePattern = new("^[A-Za-z0-9][A-Za-z0-9._:-]*$", RegexOptions.CultureInvariant);

    internal static Guid RequiredId(Guid value, string parameterName) => value != Guid.Empty
        ? value
        : throw new ArgumentException("An opaque, non-empty reference is required.", parameterName);

    internal static string Audience(string value, string parameterName) => value is IdentityAudiences.Internal or IdentityAudiences.Partner
        ? value
        : throw new ArgumentException("The public notification audience is invalid.", parameterName);

    internal static string Origin(string value, string parameterName)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var origin)
            || origin.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(origin.UserInfo)
            || origin.AbsolutePath != "/"
            || !string.IsNullOrEmpty(origin.Query)
            || !string.IsNullOrEmpty(origin.Fragment)
            || value.Length > 255)
        {
            throw new ArgumentException("A public HTTPS origin is required.", parameterName);
        }

        return origin.GetLeftPart(UriPartial.Authority);
    }

    internal static string Sha256Digest(string value, string parameterName)
    {
        if (value is not { Length: 64 } || value.Any(static character => !char.IsAsciiHexDigit(character)))
        {
            throw new ArgumentException("Supply a SHA-256 endpoint digest.", parameterName);
        }

        return value.ToLowerInvariant();
    }

    internal static string RequiredMaterial(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 16_384)
        {
            throw new ArgumentException("Protected notification material is required.", parameterName);
        }

        return value;
    }

    internal static string RequiredText(string value, int maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw new ArgumentException("A bounded non-empty value is required.", parameterName);
        }

        return value;
    }

    internal static string TechnicalCode(string value, int maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength || !TechnicalCodePattern.IsMatch(value))
        {
            throw new ArgumentException("Use a bounded technical code without free text.", parameterName);
        }

        return value;
    }

    internal static string Channel(string value, string audience, string parameterName)
    {
        if (value == NotificationChannels.Push || value == NotificationChannels.Teams && audience == IdentityAudiences.Internal)
        {
            return value;
        }

        throw new ArgumentException("The notification channel is not available for this audience.", parameterName);
    }

    internal static string AttemptOutcome(string value, string parameterName) => value is DeliveryAttemptStates.Accepted or DeliveryAttemptStates.Unknown or DeliveryAttemptStates.Failed
        ? value
        : throw new ArgumentException("The delivery outcome is invalid.", parameterName);

    internal static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();
}
