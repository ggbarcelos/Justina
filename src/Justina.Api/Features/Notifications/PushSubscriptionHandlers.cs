using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Messaging;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Justina.Api.Features.Notifications;

public sealed record PushVapidConfigurationResponse(string? PublicKey, string? VapidKeyId, bool Available);

public sealed record PushSubscriptionRegistrationResponse(Guid SubscriptionId, string State);

public sealed record PushSubscriptionMetadataResponse(
    Guid Id,
    string Audience,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpirationTime,
    DateTimeOffset? RevokedAt);

public sealed record PushSubscriptionRegistrationRequest(
    string? Endpoint,
    JsonElement ExpirationTime,
    PushSubscriptionKeysRequest? Keys,
    string? VapidKeyId);

public sealed record PushSubscriptionKeysRequest(string? P256dh, string? Auth);

/// <summary>Limits subscription registration attempts per authenticated identity across API replicas.</summary>
public sealed class PushSubscriptionRateLimiter(
    JustinaDbContext dbContext,
    PartnerAccessCodeHasher hasher)
{
    private static readonly TimeSpan WindowLength = TimeSpan.FromMinutes(1);
    private const int MaximumAttempts = 20;
    private const long MaximumStoredBuckets = 16_384;
    private const long CapacityAdmissionLockKey = 0x4A555354494E4131L;
    private const int CleanupBatchSize = 4_096;
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(30);
    private static long nextCleanupUtcTicks;

    public async Task<PushSubscriptionRateLimitDecision> TryAcquireAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A push subscription identity is required.", nameof(userId));
        }

        var nowUtc = now.ToUniversalTime();
        var nextWindowEnd = nowUtc + WindowLength;
        // A stable HMAC bucket preserves the existing first-attempt-anchored window while
        // keeping raw account IDs out of the shared rate-limit table.
        var bucketKey = hasher.ComputeRateLimitBucketKey(
            "push-subscription-registration",
            "user",
            userId.ToString("N"),
            WindowLength,
            windowNumber: 0);

        await CleanupExpiredIfDueAsync(nowUtc, cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var bucketExists = await LockBucketIfExistsAsync(bucketKey, cancellationToken).ConfigureAwait(false);
        if (!bucketExists)
        {
            await AcquireCapacityAdmissionLockAsync(cancellationToken).ConfigureAwait(false);
            bucketExists = await LockBucketIfExistsAsync(bucketKey, cancellationToken).ConfigureAwait(false);
            if (!bucketExists)
            {
                var storedBucketCount = await CountStoredBucketsAsync(cancellationToken).ConfigureAwait(false);
                if (storedBucketCount >= MaximumStoredBuckets)
                {
                    await DeleteExpiredBucketsBatchAsync(nowUtc, cancellationToken).ConfigureAwait(false);
                    storedBucketCount = await CountStoredBucketsAsync(cancellationToken).ConfigureAwait(false);
                }

                if (storedBucketCount >= MaximumStoredBuckets)
                {
                    var firstExpiry = await ReadFirstActiveBucketExpiryAsync(nowUtc, cancellationToken)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    var retryAfter = firstExpiry is null ? TimeSpan.FromSeconds(1) : firstExpiry.Value - nowUtc;
                    return new PushSubscriptionRateLimitDecision(
                        Allowed: false,
                        RetryAfter: retryAfter > TimeSpan.Zero ? retryAfter : TimeSpan.FromSeconds(1));
                }
            }
        }

        var bucket = await IncrementAndReadBucketAsync(bucketKey, nowUtc, nextWindowEnd, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var retry = bucket.Count > MaximumAttempts ? bucket.WindowEndsAt - nowUtc : TimeSpan.Zero;
        return new PushSubscriptionRateLimitDecision(retry == TimeSpan.Zero, retry);
    }

    private async Task<bool> LockBucketIfExistsAsync(string bucketKey, CancellationToken cancellationToken) =>
        await dbContext.Database.SqlQuery<string>($"""
            SELECT bucket_key AS "Value"
            FROM justina.identity_rate_limit_buckets
            WHERE bucket_key = {bucketKey}
            FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) is not null;

    private async Task AcquireCapacityAdmissionLockAsync(CancellationToken cancellationToken)
    {
        _ = await dbContext.Database.SqlQuery<long>($"""
            SELECT 1::bigint AS "Value"
            FROM (SELECT pg_advisory_xact_lock({CapacityAdmissionLockKey})) AS rate_limit_admission_lock
            """)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<long> CountStoredBucketsAsync(CancellationToken cancellationToken) =>
        dbContext.Database.SqlQuery<long>($"""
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

    private async Task<PushSubscriptionRateLimitBucket> IncrementAndReadBucketAsync(
        string bucketKey,
        DateTimeOffset now,
        DateTimeOffset nextWindowEnd,
        CancellationToken cancellationToken)
    {
        await using var command = dbContext.Database.GetDbConnection().CreateCommand();
        command.Transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            INSERT INTO justina.identity_rate_limit_buckets (bucket_key, count, window_ends_at)
            VALUES (@bucket_key, 1, @window_ends_at)
            ON CONFLICT (bucket_key) DO UPDATE
            SET count = CASE
                    WHEN justina.identity_rate_limit_buckets.window_ends_at <= @now THEN 1
                    ELSE justina.identity_rate_limit_buckets.count + 1
                END,
                window_ends_at = CASE
                    WHEN justina.identity_rate_limit_buckets.window_ends_at <= @now THEN @window_ends_at
                    ELSE justina.identity_rate_limit_buckets.window_ends_at
                END
            RETURNING count, window_ends_at
            """;
        AddParameter(command, "bucket_key", DbType.String, bucketKey);
        AddParameter(command, "now", DbType.DateTimeOffset, now);
        AddParameter(command, "window_ends_at", DbType.DateTimeOffset, nextWindowEnd);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The push subscription rate-limit bucket was not returned.");
        }

        return new PushSubscriptionRateLimitBucket(
            reader.GetInt64(0),
            reader.GetFieldValue<DateTimeOffset>(1));
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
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

    private Task<int> DeleteExpiredBucketsBatchAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync($"""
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
                AND buckets.window_ends_at <= {now}
            """, cancellationToken);

    private sealed record PushSubscriptionRateLimitBucket(long Count, DateTimeOffset WindowEndsAt);
}

public readonly record struct PushSubscriptionRateLimitDecision(bool Allowed, TimeSpan RetryAfter);

public sealed class PushSubscriptionHandler(
    JustinaDbContext dbContext,
    IConfiguration configuration,
    IDataProtectionProvider dataProtectionProvider,
    PushSubscriptionRateLimiter rateLimiter,
    TimeProvider timeProvider)
{
    private const string ProtectorPurpose = "Justina.PushSubscription.v1";
    private const int MaximumP256dhLength = PushEndpointPolicy.MaximumP256dhLength;
    private const int MaximumAuthLength = PushEndpointPolicy.MaximumAuthLength;
    private readonly IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);

    public IResult GetConfiguration(HttpContext context)
    {
        if (!TryGetActor(context, out var actor, out var failure))
        {
            return failure!;
        }

        var vapid = ReadVapidConfiguration(actor!.PublicAudience);
        return Results.Ok(new PushVapidConfigurationResponse(
            vapid.Available ? vapid.PublicKey : null,
            vapid.Available ? vapid.KeyId : null,
            vapid.Available));
    }

    public async Task<IResult> RegisterAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor, out var failure))
        {
            return failure!;
        }

        var currentActor = actor!;
        var rateLimit = await rateLimiter.TryAcquireAsync(
            currentActor.UserId,
            timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (!rateLimit.Allowed)
        {
            context.Response.Headers["Retry-After"] = Math.Max(1, (long)Math.Ceiling(rateLimit.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
            return Results.Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                title: "Push subscription registration is temporarily unavailable.");
        }

        PushSubscriptionRegistrationRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<PushSubscriptionRegistrationRequest>(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return InvalidField("body", "A valid JSON request is required.");
        }
        catch (InvalidOperationException)
        {
            return InvalidField("body", "A valid JSON request is required.");
        }

        if (request is null)
        {
            return InvalidField("body", "A valid JSON request is required.");
        }

        var now = timeProvider.GetUtcNow();
        if (!TryParseExpiration(request.ExpirationTime, out var expirationTime)
            || (expirationTime is not null && expirationTime <= now))
        {
            return InvalidField("expirationTime", "Expiration time must be null or a future UTC timestamp.");
        }

        if (!TryValidateEndpoint(request.Endpoint, request.Keys, out var endpointUri, out var invalidField))
        {
            return InvalidField(invalidField!, invalidField == "endpoint"
                ? "A supported HTTPS push endpoint is required."
                : "Valid P-256 and authentication keys are required.");
        }

        var vapid = ReadVapidConfiguration(currentActor.PublicAudience);
        if (!vapid.Available
            || string.IsNullOrWhiteSpace(request.VapidKeyId)
            || !string.Equals(request.VapidKeyId, vapid.KeyId, StringComparison.Ordinal))
        {
            return InvalidField("vapidKeyId", "The active VAPID key for this origin is required.");
        }

        var endpoint = endpointUri!.AbsoluteUri;
        var p256dh = request.Keys!.P256dh!;
        var auth = request.Keys.Auth!;
        var endpointHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint))).ToLowerInvariant();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var lockedSessionId = await dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value"
                FROM justina.auth_sessions
                WHERE id = {currentActor.SessionId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var persistedSession = lockedSessionId == Guid.Empty
            ? null
            : await dbContext.AuthSessions.SingleOrDefaultAsync(
                item => item.Id == lockedSessionId,
                cancellationToken).ConfigureAwait(false);
        var registrationStartedAt = timeProvider.GetUtcNow();
        if (persistedSession is null
            || persistedSession.UserId != currentActor.UserId
            || persistedSession.Audience != currentActor.Audience
            || persistedSession.RevokedAt is not null
            || persistedSession.ExpiresAt <= registrationStartedAt)
        {
            return Results.Unauthorized();
        }

        var active = await dbContext.PushSubscriptions
            .SingleOrDefaultAsync(item => item.EndpointHash == endpointHash
                && item.State == PushSubscriptionStates.Active,
                cancellationToken)
            .ConfigureAwait(false);
        if (active is not null)
        {
            if (active.UserId != currentActor.UserId
                || active.Audience != currentActor.Audience
                || active.Origin != currentActor.Origin)
            {
                return Results.Conflict();
            }

            if (active.ExpirationTime is not null && active.ExpirationTime <= now)
            {
                active.MarkExpired(now);
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (IsSameRegistration(active, currentActor, endpoint, p256dh, auth, request.VapidKeyId!, expirationTime))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return Results.Ok(new PushSubscriptionRegistrationResponse(active.Id, active.State));
            }
            else
            {
                active.Revoke(now);
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var subscription = new PushSubscription(
            Guid.NewGuid(),
            currentActor.UserId,
            currentActor.Audience,
            currentActor.Origin,
            endpointHash,
            protector.Protect(endpoint),
            p256dh,
            protector.Protect(auth),
            request.VapidKeyId!,
            currentActor.SessionId,
            expirationTime,
            now);
        dbContext.PushSubscriptions.Add(subscription);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Results.Ok(new PushSubscriptionRegistrationResponse(subscription.Id, subscription.State));
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Results.Conflict();
        }
    }

    public async Task<IResult> ListAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor, out var failure))
        {
            return failure!;
        }

        var currentActor = actor!;

        var subscriptions = await dbContext.PushSubscriptions.AsNoTracking()
            .Where(item => item.UserId == currentActor.UserId
                && item.Audience == currentActor.Audience
                && item.Origin == currentActor.Origin)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new PushSubscriptionMetadataResponse(
                item.Id,
                item.Audience,
                item.State,
                item.CreatedAt,
                item.UpdatedAt,
                item.ExpirationTime,
                item.RevokedAt))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(subscriptions);
    }

    public async Task<IResult> RevokeAsync(
        Guid subscriptionId,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(context, out var actor, out var failure))
        {
            return failure!;
        }

        var currentActor = actor!;

        var subscription = await dbContext.PushSubscriptions.SingleOrDefaultAsync(
            item => item.Id == subscriptionId
                && item.UserId == currentActor.UserId
                && item.Audience == currentActor.Audience
                && item.Origin == currentActor.Origin,
            cancellationToken).ConfigureAwait(false);
        if (subscription is null)
        {
            return Results.NotFound();
        }

        if (subscription.State == PushSubscriptionStates.Active)
        {
            subscription.Revoke(timeProvider.GetUtcNow());
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return Results.NoContent();
    }

    private PushVapidSettings ReadVapidConfiguration(PublicAudience audience)
    {
        var section = audience == PublicAudience.Internal ? "Internal" : "Partner";
        var prefix = $"Notifications:Push:{section}:Vapid:";
        var keyId = configuration[$"{prefix}KeyId"];
        var publicKey = configuration[$"{prefix}PublicKey"];
        var privateKey = configuration[$"{prefix}PrivateKey"];
        var subject = configuration[$"{prefix}Subject"];

        var available = IsValidTechnicalCode(keyId, 128)
            && TryReadVapidPublicKey(publicKey)
            && PushEndpointPolicy.TryDecodeBase64Url(privateKey, 128, out var decodedPrivateKey)
            && decodedPrivateKey.Length == 32
            && IsVapidSubject(subject);

        return new PushVapidSettings(available ? publicKey : null, available ? keyId : null, available);
    }

    private static bool TryReadVapidPublicKey(string? value) =>
        PushEndpointPolicy.TryDecodeBase64Url(value, 128, out var publicKey)
        && publicKey.Length == 65
        && publicKey[0] == 0x04
        && IsValidP256PublicKey(publicKey);

    private static bool IsValidP256PublicKey(byte[] publicKey)
    {
        try
        {
            using var key = ECDiffieHellman.Create();
            key.ImportParameters(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] }
            });
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsVapidSubject(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 256
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, "mailto", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidTechnicalCode(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximumLength
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(static character =>
            char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-');

    private static bool TryValidateEndpoint(
        string? endpoint,
        PushSubscriptionKeysRequest? keys,
        out Uri? endpointUri,
        out string? invalidField)
    {
        endpointUri = null;
        invalidField = null;
        if (string.IsNullOrWhiteSpace(endpoint)
            || endpoint.Length > PushEndpointPolicy.MaximumEndpointLength
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Port != 443
            || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0
            || uri.HostNameType != UriHostNameType.Dns
            || uri.IdnHost.EndsWith('.', StringComparison.Ordinal)
            || !PushEndpointPolicy.AllowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            invalidField = "endpoint";
            return false;
        }

        if (keys is null
            || !PushEndpointPolicy.TryDecodeBase64Url(keys.P256dh, MaximumP256dhLength, out var publicKey)
            || publicKey.Length != 65
            || publicKey[0] != 0x04
            || !IsValidP256PublicKey(publicKey)
            || !PushEndpointPolicy.TryDecodeBase64Url(keys.Auth, MaximumAuthLength, out var auth)
            || auth.Length != 16)
        {
            invalidField = "keys";
            return false;
        }

        endpointUri = uri;
        return true;
    }

    private static bool TryParseExpiration(JsonElement value, out DateTimeOffset? expirationTime)
    {
        expirationTime = null;
        switch (value.ValueKind)
        {
            case JsonValueKind.Undefined:
            case JsonValueKind.Null:
                return true;
            case JsonValueKind.Number:
                if (!value.TryGetInt64(out var milliseconds))
                {
                    return false;
                }

                try
                {
                    expirationTime = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
                    return true;
                }
                catch (ArgumentOutOfRangeException)
                {
                    return false;
                }
            case JsonValueKind.String:
                if (!DateTimeOffset.TryParse(
                    value.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
                {
                    return false;
                }

                expirationTime = parsed.ToUniversalTime();
                return true;
            default:
                return false;
        }
    }

    private bool IsSameRegistration(
        PushSubscription existing,
        PushActor actor,
        string endpoint,
        string p256dh,
        string auth,
        string vapidKeyId,
        DateTimeOffset? expirationTime)
    {
        if (existing.AuthSessionId != actor.SessionId
            || existing.P256dh != p256dh
            || existing.VapidKeyId != vapidKeyId
            || existing.ExpirationTime != expirationTime)
        {
            return false;
        }

        try
        {
            if (!string.Equals(protector.Unprotect(existing.ProtectedEndpoint), endpoint, StringComparison.Ordinal))
            {
                return false;
            }

            var existingAuth = Encoding.UTF8.GetBytes(protector.Unprotect(existing.ProtectedAuth));
            var requestedAuth = Encoding.UTF8.GetBytes(auth);
            return CryptographicOperations.FixedTimeEquals(existingAuth, requestedAuth);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static bool TryGetActor(HttpContext context, out PushActor? actor, out IResult? failure)
    {
        actor = null;
        failure = null;
        if (context.Features.Get<PublicRequestContext>() is not { } publicRequest
            || context.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession validated)
        {
            failure = Results.Unauthorized();
            return false;
        }

        var expectedAudience = publicRequest.Audience switch
        {
            PublicAudience.Internal => IdentityAudiences.Internal,
            PublicAudience.Partner => IdentityAudiences.Partner,
            _ => null
        };
        if (expectedAudience is null
            || validated.Session.UserId != validated.User.Id
            || validated.Session.Audience != expectedAudience
            || validated.User.AdminUserId == Guid.Empty
            || (publicRequest.Audience == PublicAudience.Partner && validated.PartnerIdentity is null))
        {
            failure = Results.Forbid();
            return false;
        }

        var origin = publicRequest.Origin.GetLeftPart(UriPartial.Authority);
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            || originUri.Scheme != Uri.UriSchemeHttps
            || origin.Length > 255)
        {
            failure = Results.Forbid();
            return false;
        }

        actor = new PushActor(
            validated.User.Id,
            validated.Session.Id,
            expectedAudience,
            publicRequest.Audience,
            origin);
        return true;
    }

    private static IResult InvalidField(string field, string message) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = [message] });

    private sealed record PushActor(
        Guid UserId,
        Guid SessionId,
        string Audience,
        PublicAudience PublicAudience,
        string Origin);

    private sealed record PushVapidSettings(string? PublicKey, string? KeyId, bool Available);
}
