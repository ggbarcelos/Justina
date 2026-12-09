using System.Globalization;
using System.Data;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Justina.Api.Infrastructure.Identity;

public sealed class PartnerAccessCodeOptions
{
    public const string SectionName = "Identity:PartnerAccessCode";

    /// <summary>Base64 encoded secret with at least 256 bits of entropy.</summary>
    public string HmacKey { get; set; } = string.Empty;
    public int Digits { get; set; } = 6;
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(10);
    public int MaxFailedAttempts { get; set; } = 5;
    public TimeSpan RequestLimitWindow { get; set; } = TimeSpan.FromMinutes(15);
    public int MaxRequestsPerIp { get; set; } = 10;
    public int MaxRequestsPerEmail { get; set; } = 5;
    public TimeSpan AttemptLimitWindow { get; set; } = TimeSpan.FromMinutes(15);
    public int MaxAttemptsPerIp { get; set; } = 30;
    public int MaxAttemptsPerEmail { get; set; } = 5;

    internal static bool IsValid(PartnerAccessCodeOptions options)
    {
        if (options.Digits is < 6 or > 9
            || options.Lifetime <= TimeSpan.Zero
            || options.MaxFailedAttempts < 1
            || options.RequestLimitWindow <= TimeSpan.Zero
            || options.MaxRequestsPerIp < 1
            || options.MaxRequestsPerEmail < 1
            || options.AttemptLimitWindow <= TimeSpan.Zero
            || options.MaxAttemptsPerIp < 1
            || options.MaxAttemptsPerEmail < 1)
        {
            return false;
        }

        try
        {
            return Convert.FromBase64String(options.HmacKey).Length >= 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

public sealed class PartnerAccessCodeHasher
{
    private readonly byte[] key;

    public PartnerAccessCodeHasher(IOptions<PartnerAccessCodeOptions> options)
    {
        var settings = options.Value;
        if (!PartnerAccessCodeOptions.IsValid(settings))
        {
            throw new InvalidOperationException("Partner access code security settings are invalid.");
        }

        key = Convert.FromBase64String(settings.HmacKey);
    }

    public static string GenerateCode(int digits)
    {
        if (digits is < 6 or > 9)
        {
            throw new ArgumentOutOfRangeException(nameof(digits), "Partner access codes must have at least six digits.");
        }

        var exclusiveMaximum = (int)Math.Pow(10, digits);
        var code = RandomNumberGenerator.GetInt32(0, exclusiveMaximum);
        return code.ToString($"D{digits}", CultureInfo.InvariantCulture);
    }

    public string ComputeDigest(
        Guid userId,
        Guid? partnerId,
        Guid? contactId,
        string normalizedEmail,
        string code)
    {
        if (userId == Guid.Empty || ((partnerId is null) != (contactId is null)) || partnerId == Guid.Empty || contactId == Guid.Empty)
        {
            throw new ArgumentException("Partner access code identity references are required.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var subject = string.Join('\n',
            $"justina:{IdentityPartnerAccessCodePurposes.PartnerLogin}:v1",
            partnerId is null ? IdentityAudiences.Internal : IdentityAudiences.Partner,
            userId.ToString("N"),
            partnerId?.ToString("N"),
            contactId?.ToString("N"),
            normalizedEmail,
            code);
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(subject))).ToLowerInvariant();
    }

    public bool Verify(PartnerAccessCode accessCode, string candidateCode)
    {
        ArgumentNullException.ThrowIfNull(accessCode);
        if (string.IsNullOrEmpty(candidateCode))
        {
            return false;
        }

        var candidateDigest = ComputeDigest(
            accessCode.UserId,
            accessCode.PartnerId,
            accessCode.ContactId,
            accessCode.NormalizedEmail,
            candidateCode);
        return CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(accessCode.HmacDigest),
            Convert.FromHexString(candidateDigest));
    }

    /// <summary>Creates a replica-stable HMAC key for one subject's fixed-window bucket.</summary>
    public string ComputeRateLimitBucketKey(
        string operation,
        string scope,
        string subject,
        TimeSpan window,
        long windowNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var input = Encoding.UTF8.GetBytes(string.Join('\n',
            "justina:partner-access-rate-limit:v1",
            operation,
            scope,
            subject,
            window.Ticks.ToString(CultureInfo.InvariantCulture),
            windowNumber.ToString(CultureInfo.InvariantCulture)));
        return Convert.ToHexString(HMACSHA256.HashData(key, input)).ToLowerInvariant();
    }
}

public readonly record struct PartnerAccessRateLimitResult(bool Allowed, TimeSpan RetryAfter);

/// <summary>Serializes fixed-window limits for unauthenticated identity workflows.</summary>
public static class PartnerAccessCodeConcurrencyLock
{
    private const long HashSeed = 0x4A555354494E4132L;

    public static async Task AcquireAsync(
        JustinaDbContext dbContext,
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A partner identity is required.", nameof(userId));
        }

        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The partner-code concurrency lock requires an active transaction.");
        }

        var subject = userId.ToString("N");
        _ = await dbContext.Database.SqlQuery<long>($"""
            SELECT 1::bigint AS "Value"
            FROM (SELECT pg_advisory_xact_lock(hashtextextended({subject}, {HashSeed}))) AS partner_code_lock
            """)
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>
/// PostgreSQL fixed-window limiter shared by API replicas. Only stable HMAC bucket keys are
/// persisted; raw email addresses and network addresses never enter the rate-limit table.
/// </summary>
public sealed class PartnerAccessCodeRateLimiter(
    JustinaDbContext dbContext,
    PartnerAccessCodeHasher hasher)
{
    private const long MaximumStoredBuckets = 16_384;
    private const long CapacityAdmissionLockKey = 0x4A555354494E4131L;
    private const int CleanupBatchSize = 4_096;
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(30);
    private static long nextCleanupUtcTicks;

    public Task<PartnerAccessRateLimitResult> TryBeginRequestAsync(
        IPAddress? remoteAddress,
        string normalizedEmail,
        PartnerAccessCodeOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken) => TryAcquireAsync(
            "request",
            remoteAddress,
            normalizedEmail,
            options.MaxRequestsPerIp,
            options.MaxRequestsPerEmail,
            options.RequestLimitWindow,
            now,
            cancellationToken);

    public Task<PartnerAccessRateLimitResult> TryBeginInternalPasswordRecoveryAsync(
        IPAddress? remoteAddress,
        string normalizedEmail,
        PartnerAccessCodeOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken) => TryAcquireAsync(
            "internal-password-recovery",
            remoteAddress,
            normalizedEmail,
            options.MaxRequestsPerIp,
            options.MaxRequestsPerEmail,
            options.RequestLimitWindow,
            now,
            cancellationToken);

    public Task<PartnerAccessRateLimitResult> TryBeginInternalPasswordResetAsync(
        IPAddress? remoteAddress,
        string normalizedEmail,
        PartnerAccessCodeOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken) => TryAcquireAsync(
            "internal-password-reset",
            remoteAddress,
            normalizedEmail,
            options.MaxAttemptsPerIp,
            options.MaxAttemptsPerEmail,
            options.AttemptLimitWindow,
            now,
            cancellationToken);

    public Task<PartnerAccessRateLimitResult> TryBeginAttemptAsync(
        IPAddress? remoteAddress,
        string normalizedEmail,
        PartnerAccessCodeOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken) => TryAcquireAsync(
            "attempt",
            remoteAddress,
            normalizedEmail,
            options.MaxAttemptsPerIp,
            options.MaxAttemptsPerEmail,
            options.AttemptLimitWindow,
            now,
            cancellationToken);

    private async Task<PartnerAccessRateLimitResult> TryAcquireAsync(
        string operation,
        IPAddress? remoteAddress,
        string normalizedEmail,
        int ipLimit,
        int emailLimit,
        TimeSpan window,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedEmail);
        if (window <= TimeSpan.Zero || ipLimit < 1 || emailLimit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(window), "Rate-limit windows and limits must be positive.");
        }

        var windowNumber = now.UtcDateTime.Ticks / window.Ticks;
        var windowEndsAt = new DateTimeOffset(checked((windowNumber + 1) * window.Ticks), TimeSpan.Zero);
        var ipBucketKey = hasher.ComputeRateLimitBucketKey(
            operation, "ip", NormalizeAddress(remoteAddress), window, windowNumber);
        var emailBucketKey = hasher.ComputeRateLimitBucketKey(
            operation, "email", normalizedEmail, window, windowNumber);

        await CleanupExpiredIfDueAsync(now, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var matchingBucketCount = await CountMatchingActiveBucketsAsync(
            ipBucketKey,
            emailBucketKey,
            now,
            cancellationToken).ConfigureAwait(false);
        if (matchingBucketCount < 2)
        {
            await AcquireCapacityAdmissionLockAsync(cancellationToken).ConfigureAwait(false);
            matchingBucketCount = await CountMatchingActiveBucketsAsync(
                ipBucketKey,
                emailBucketKey,
                now,
                cancellationToken).ConfigureAwait(false);
            if (matchingBucketCount < 2)
            {
                var storedBucketCount = await CountStoredBucketsAsync(cancellationToken).ConfigureAwait(false);
                var newBuckets = 2 - matchingBucketCount;
                if (storedBucketCount + newBuckets > MaximumStoredBuckets)
                {
                    // The table is bounded even if uniquely-keyed requests create expired
                    // buckets faster than the periodic cleanup can remove them.
                    await DeleteExpiredBucketsBatchAsync(now, cancellationToken).ConfigureAwait(false);
                    storedBucketCount = await CountStoredBucketsAsync(cancellationToken).ConfigureAwait(false);
                }

                if (storedBucketCount + newBuckets > MaximumStoredBuckets)
                {
                    var firstExpiry = await ReadFirstActiveBucketExpiryAsync(now, cancellationToken)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    var wait = firstExpiry is null ? TimeSpan.FromSeconds(1) : firstExpiry.Value - now;
                    return new PartnerAccessRateLimitResult(
                        Allowed: false,
                        RetryAfter: wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1));
                }
            }
        }

        var ipCount = await IncrementAndReadCountAsync(ipBucketKey, windowEndsAt, cancellationToken)
            .ConfigureAwait(false);
        var emailCount = await IncrementAndReadCountAsync(emailBucketKey, windowEndsAt, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var retryAfter = ipCount > ipLimit || emailCount > emailLimit
            ? windowEndsAt - now
            : TimeSpan.Zero;
        return new PartnerAccessRateLimitResult(retryAfter == TimeSpan.Zero, retryAfter);
    }

    private Task<long> CountMatchingActiveBucketsAsync(
        string ipBucketKey,
        string emailBucketKey,
        DateTimeOffset now,
        CancellationToken cancellationToken) => dbContext.Database.SqlQuery<long>($"""
            SELECT COUNT(*) AS "Value"
            FROM justina.identity_rate_limit_buckets
            WHERE bucket_key IN ({ipBucketKey}, {emailBucketKey}) AND window_ends_at > {now}
            """)
            .SingleAsync(cancellationToken);

    private async Task AcquireCapacityAdmissionLockAsync(CancellationToken cancellationToken)
    {
        _ = await dbContext.Database.SqlQuery<long>($"""
            SELECT 1::bigint AS "Value"
            FROM (SELECT pg_advisory_xact_lock({CapacityAdmissionLockKey})) AS rate_limit_admission_lock
            """)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<long> CountStoredBucketsAsync(
        CancellationToken cancellationToken) => dbContext.Database.SqlQuery<long>($"""
            SELECT COUNT(*) AS "Value"
            FROM justina.identity_rate_limit_buckets
            """)
            .SingleAsync(cancellationToken);

    private Task<DateTimeOffset?> ReadFirstActiveBucketExpiryAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken) => dbContext.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT MIN(window_ends_at) AS "Value"
            FROM justina.identity_rate_limit_buckets
            WHERE window_ends_at > {now}
            """)
            .SingleAsync(cancellationToken);

    private async Task<long> IncrementAndReadCountAsync(
        string bucketKey,
        DateTimeOffset windowEndsAt,
        CancellationToken cancellationToken)
    {
        await using var command = dbContext.Database.GetDbConnection().CreateCommand();
        command.Transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            INSERT INTO justina.identity_rate_limit_buckets (bucket_key, count, window_ends_at)
            VALUES (@bucket_key, 1, @window_ends_at)
            ON CONFLICT (bucket_key) DO UPDATE
            SET count = justina.identity_rate_limit_buckets.count + 1
            RETURNING count
            """;
        var keyParameter = command.CreateParameter();
        keyParameter.ParameterName = "bucket_key";
        keyParameter.DbType = DbType.String;
        keyParameter.Value = bucketKey;
        command.Parameters.Add(keyParameter);
        var endsAtParameter = command.CreateParameter();
        endsAtParameter.ParameterName = "window_ends_at";
        endsAtParameter.DbType = DbType.DateTimeOffset;
        endsAtParameter.Value = windowEndsAt;
        command.Parameters.Add(endsAtParameter);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private async Task CleanupExpiredIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var nowTicks = now.UtcDateTime.Ticks;
        while (true)
        {
            var nextCleanup = Interlocked.Read(ref nextCleanupUtcTicks);
            if (nextCleanup > nowTicks)
            {
                return;
            }

            var scheduled = checked(nowTicks + CleanupInterval.Ticks);
            if (Interlocked.CompareExchange(ref nextCleanupUtcTicks, scheduled, nextCleanup) == nextCleanup)
            {
                break;
            }
        }

        try
        {
            await DeleteExpiredBucketsBatchAsync(now, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Exchange(ref nextCleanupUtcTicks, 0);
            throw;
        }
    }

    private Task<int> DeleteExpiredBucketsBatchAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken) => dbContext.Database.ExecuteSqlAsync($"""
            WITH expired AS (
                SELECT bucket_key
                FROM justina.identity_rate_limit_buckets
                WHERE window_ends_at <= {now}
                ORDER BY window_ends_at
                LIMIT {CleanupBatchSize}
            )
            DELETE FROM justina.identity_rate_limit_buckets AS buckets
            USING expired
            WHERE buckets.bucket_key = expired.bucket_key
            """, cancellationToken);

    private static string NormalizeAddress(IPAddress? address) => address is null
        ? "unknown"
        : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
}
