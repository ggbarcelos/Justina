using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Justina.Api.Features.Access;

/// <summary>
/// Limits failed internal logins by normalized email and remote address.
/// State is deliberately process-local and bounded; deployments with multiple API replicas
/// should add a shared limiter when distributed login throttling is required.
/// </summary>
public sealed class InternalLoginFailureLimiter
{
    private const int MaximumTrackedBuckets = 16_384;
    private const int RemoteAddressLimitMultiplier = 10;
    private const int MinimumRemoteAddressLimit = 20;
    private const int MaximumRemoteAddressLimit = 1_000;
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(30);

    private readonly object gate = new();
    private readonly Dictionary<string, FailureBucket> buckets = new(StringComparer.Ordinal);
    private readonly byte[] hashingKey = RandomNumberGenerator.GetBytes(32);
    private DateTimeOffset nextCleanupAt;

    /// <summary>
    /// Reserves one attempt so concurrent requests cannot all pass the same remaining slot.
    /// A returned attempt must be completed as a failure or success; disposing it cancels the
    /// reservation if request processing exits unexpectedly.
    /// </summary>
    public LoginAttempt? TryBegin(
        string normalizedEmail,
        IPAddress? remoteAddress,
        int maxFailedAttempts,
        TimeSpan failureWindow,
        TimeSpan lockoutDuration,
        DateTimeOffset now,
        out TimeSpan? retryAfter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedEmail);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFailedAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(failureWindow, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockoutDuration, TimeSpan.Zero);

        var emailKey = CreateBucketKey("email", normalizedEmail);
        var addressKey = CreateBucketKey("address", NormalizeAddress(remoteAddress));
        var addressLimit = (int)Math.Clamp((long)maxFailedAttempts * RemoteAddressLimitMultiplier,
            MinimumRemoteAddressLimit, MaximumRemoteAddressLimit);

        lock (gate)
        {
            if (now >= nextCleanupAt)
            {
                RemoveExpiredBuckets(now);
                nextCleanupAt = now + CleanupInterval;
            }

            var emailBucket = GetCurrentBucket(emailKey, now, failureWindow);
            var addressBucket = GetCurrentBucket(addressKey, now, failureWindow);
            retryAfter = LongerRetryAfter(
                GetRetryAfter(emailBucket, maxFailedAttempts, now, lockoutDuration),
                GetRetryAfter(addressBucket, addressLimit, now, lockoutDuration));
            if (retryAfter is not null)
            {
                return null;
            }

            var newBuckets = (emailBucket is null ? 1 : 0) + (addressBucket is null ? 1 : 0);
            if (buckets.Count + newBuckets > MaximumTrackedBuckets)
            {
                RemoveExpiredBuckets(now);
                emailBucket = GetCurrentBucket(emailKey, now, failureWindow);
                addressBucket = GetCurrentBucket(addressKey, now, failureWindow);
                newBuckets = (emailBucket is null ? 1 : 0) + (addressBucket is null ? 1 : 0);
                if (buckets.Count + newBuckets > MaximumTrackedBuckets)
                {
                    EvictLeastRecentlyUsedBuckets(
                        buckets.Count + newBuckets - MaximumTrackedBuckets,
                        emailKey,
                        addressKey);
                    if (buckets.Count + newBuckets > MaximumTrackedBuckets)
                    {
                        // All existing buckets are tracking in-flight attempts. Defer only this
                        // request briefly instead of creating an app-wide lockout.
                        retryAfter = TimeSpan.FromSeconds(1);
                        return null;
                    }
                }
            }

            emailBucket ??= AddBucket(emailKey, now, failureWindow);
            addressBucket ??= AddBucket(addressKey, now, failureWindow);
            emailBucket.InFlight++;
            addressBucket.InFlight++;
            return new LoginAttempt(this, emailKey, emailBucket, addressKey, addressBucket,
                maxFailedAttempts, addressLimit, failureWindow, lockoutDuration);
        }
    }

    private FailureBucket? GetCurrentBucket(string key, DateTimeOffset now, TimeSpan failureWindow)
    {
        if (!buckets.TryGetValue(key, out var bucket))
        {
            return null;
        }

        if (!bucket.IsExpired(now))
        {
            bucket.LastTouchedAt = now;
            return bucket;
        }

        if (bucket.InFlight > 0)
        {
            bucket.FailedAttempts = 0;
            bucket.WindowEndsAt = now + failureWindow;
            bucket.BlockedUntil = DateTimeOffset.MinValue;
            bucket.LastTouchedAt = now;
            return bucket;
        }

        buckets.Remove(key);
        return null;
    }

    private FailureBucket AddBucket(string key, DateTimeOffset now, TimeSpan window)
    {
        var bucket = new FailureBucket(now, now + window);
        buckets.Add(key, bucket);
        return bucket;
    }

    private void RemoveExpiredBuckets(DateTimeOffset now)
    {
        foreach (var key in buckets
            .Where(pair => pair.Value.InFlight == 0 && pair.Value.IsExpired(now))
            .Select(pair => pair.Key)
            .ToArray())
        {
            buckets.Remove(key);
        }
    }

    private void EvictLeastRecentlyUsedBuckets(int needed, string incomingEmailKey, string incomingAddressKey)
    {
        var evictions = buckets
            .Where(pair => pair.Value.InFlight == 0
                && pair.Value.FailedAttempts == 0
                && pair.Key != incomingEmailKey
                && pair.Key != incomingAddressKey)
            .OrderBy(pair => pair.Key.StartsWith("email:", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(pair => pair.Value.LastTouchedAt)
            .Take(needed)
            .Select(pair => pair.Key)
            .ToArray();

        foreach (var key in evictions)
        {
            buckets.Remove(key);
        }
    }

    private TimeSpan? CompleteFailure(
        LoginAttempt attempt,
        DateTimeOffset now)
    {
        lock (gate)
        {
            attempt.ReleaseReservations();
            var emailRetry = RecordFailure(
                attempt.EmailKey, attempt.EmailBucket, attempt.EmailLimit, attempt.FailureWindow,
                attempt.LockoutDuration, now);
            var addressRetry = RecordFailure(
                attempt.AddressKey, attempt.AddressBucket, attempt.AddressLimit, attempt.FailureWindow,
                attempt.LockoutDuration, now);
            return LongerRetryAfter(emailRetry, addressRetry);
        }
    }

    private TimeSpan? RecordFailure(
        string key,
        FailureBucket bucket,
        int limit,
        TimeSpan failureWindow,
        TimeSpan lockoutDuration,
        DateTimeOffset now)
    {
        if (!buckets.TryGetValue(key, out var current) || !ReferenceEquals(current, bucket))
        {
            return null;
        }

        if (bucket.WindowEndsAt <= now && bucket.BlockedUntil <= now)
        {
            bucket.FailedAttempts = 0;
            bucket.WindowEndsAt = now + failureWindow;
            bucket.BlockedUntil = DateTimeOffset.MinValue;
        }

        bucket.FailedAttempts++;
        bucket.LastTouchedAt = now;
        if (bucket.FailedAttempts >= limit && bucket.BlockedUntil <= now)
        {
            bucket.BlockedUntil = now + lockoutDuration;
        }

        return GetRetryAfter(bucket, limit, now, lockoutDuration);
    }

    private void CompleteSuccess(LoginAttempt attempt, DateTimeOffset now)
    {
        lock (gate)
        {
            attempt.ReleaseReservations();
            attempt.AddressBucket.LastTouchedAt = now;
            if (buckets.TryGetValue(attempt.EmailKey, out var current)
                && ReferenceEquals(current, attempt.EmailBucket))
            {
                // A successful password resets the per-account failed-login window.
                buckets.Remove(attempt.EmailKey);
            }
        }
    }

    private void Cancel(LoginAttempt attempt)
    {
        lock (gate)
        {
            attempt.ReleaseReservations();
        }
    }

    private static TimeSpan? GetRetryAfter(
        FailureBucket? bucket,
        int limit,
        DateTimeOffset now,
        TimeSpan lockoutDuration)
    {
        if (bucket is null)
        {
            return null;
        }

        if (bucket.BlockedUntil > now)
        {
            return bucket.BlockedUntil - now;
        }

        if (bucket.FailedAttempts + bucket.InFlight >= limit)
        {
            return lockoutDuration;
        }

        return null;
    }

    private string CreateBucketKey(string scope, string value)
    {
        var input = Encoding.UTF8.GetBytes($"{scope}\0{value}");
        return $"{scope}:{Convert.ToHexString(HMACSHA256.HashData(hashingKey, input))}";
    }

    private static string NormalizeAddress(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    private static TimeSpan? LongerRetryAfter(TimeSpan? first, TimeSpan? second) =>
        first is null ? second : second is null ? first : first.Value >= second.Value ? first : second;

    public sealed class LoginAttempt : IDisposable
    {
        private readonly InternalLoginFailureLimiter owner;
        private bool completed;

        internal LoginAttempt(
            InternalLoginFailureLimiter owner,
            string emailKey,
            FailureBucket emailBucket,
            string addressKey,
            FailureBucket addressBucket,
            int emailLimit,
            int addressLimit,
            TimeSpan failureWindow,
            TimeSpan lockoutDuration)
        {
            this.owner = owner;
            EmailKey = emailKey;
            EmailBucket = emailBucket;
            AddressKey = addressKey;
            AddressBucket = addressBucket;
            EmailLimit = emailLimit;
            AddressLimit = addressLimit;
            FailureWindow = failureWindow;
            LockoutDuration = lockoutDuration;
        }

        internal string EmailKey { get; }
        internal FailureBucket EmailBucket { get; }
        internal string AddressKey { get; }
        internal FailureBucket AddressBucket { get; }
        internal int EmailLimit { get; }
        internal int AddressLimit { get; }
        internal TimeSpan FailureWindow { get; }
        internal TimeSpan LockoutDuration { get; }

        public TimeSpan? RecordFailure(DateTimeOffset now)
        {
            if (completed)
            {
                throw new InvalidOperationException("The login attempt has already been completed.");
            }

            completed = true;
            return owner.CompleteFailure(this, now);
        }

        public void RecordSuccess(DateTimeOffset now)
        {
            if (completed)
            {
                throw new InvalidOperationException("The login attempt has already been completed.");
            }

            completed = true;
            owner.CompleteSuccess(this, now);
        }

        public void Dispose()
        {
            if (completed)
            {
                return;
            }

            completed = true;
            owner.Cancel(this);
        }

        internal void ReleaseReservations()
        {
            if (EmailBucket.InFlight > 0)
            {
                EmailBucket.InFlight--;
            }

            if (AddressBucket.InFlight > 0)
            {
                AddressBucket.InFlight--;
            }
        }
    }

    internal sealed class FailureBucket(DateTimeOffset lastTouchedAt, DateTimeOffset windowEndsAt)
    {
        public int FailedAttempts { get; set; }
        public int InFlight { get; set; }
        public DateTimeOffset WindowEndsAt { get; set; } = windowEndsAt;
        public DateTimeOffset BlockedUntil { get; set; } = DateTimeOffset.MinValue;
        public DateTimeOffset LastTouchedAt { get; set; } = lastTouchedAt;

        public bool IsExpired(DateTimeOffset now) =>
            now >= (BlockedUntil > WindowEndsAt ? BlockedUntil : WindowEndsAt);
    }
}
