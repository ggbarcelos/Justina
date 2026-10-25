using System.Net;
using System.Security.Cryptography;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class PartnerAccessCodeRateLimitTests
{
    [Fact]
    public async Task PostgreSql_fixed_window_limit_is_atomic_across_contexts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString),
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL test database; no cross-replica rate-limit result is verified without it.");

        var contextOptions = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var migrationContext = new JustinaDbContext(contextOptions))
        {
            await migrationContext.Database.MigrateAsync(cancellationToken);
        }

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var partnerOptions = new PartnerAccessCodeOptions
        {
            HmacKey = secret,
            RequestLimitWindow = TimeSpan.FromMinutes(15),
            MaxRequestsPerIp = 100,
            MaxRequestsPerEmail = 5
        };
        var hasher = new PartnerAccessCodeHasher(Options.Create(partnerOptions));
        var limiterTime = DateTimeOffset.UtcNow;
        var windowNumber = limiterTime.UtcDateTime.Ticks / partnerOptions.RequestLimitWindow.Ticks;
        var email = $"rate-limit-{Guid.NewGuid():N}@example.test";
        var ipBucket = hasher.ComputeRateLimitBucketKey(
            "request", "ip", IPAddress.Loopback.ToString(), partnerOptions.RequestLimitWindow, windowNumber);
        var emailBucket = hasher.ComputeRateLimitBucketKey(
            "request", "email", email, partnerOptions.RequestLimitWindow, windowNumber);

        try
        {
            var attempts = Enumerable.Range(0, 32).Select(async _ =>
            {
                await using var dbContext = new JustinaDbContext(contextOptions);
                var limiter = new PartnerAccessCodeRateLimiter(dbContext, hasher);
                return await limiter.TryBeginRequestAsync(
                    IPAddress.Loopback,
                    email,
                    partnerOptions,
                    limiterTime,
                    cancellationToken);
            });
            var results = await Task.WhenAll(attempts);

            Assert.Equal(5, results.Count(result => result.Allowed));
            Assert.All(results.Where(result => !result.Allowed), result => Assert.True(result.RetryAfter > TimeSpan.Zero));
            await using var verifyContext = new JustinaDbContext(contextOptions);
            Assert.Equal(32L, await verifyContext.IdentityRateLimitBuckets
                .Where(bucket => bucket.BucketKey == emailBucket)
                .Select(bucket => bucket.Count)
                .SingleAsync(cancellationToken));
            Assert.Equal(32L, await verifyContext.IdentityRateLimitBuckets
                .Where(bucket => bucket.BucketKey == ipBucket)
                .Select(bucket => bucket.Count)
                .SingleAsync(cancellationToken));
        }
        finally
        {
            await using var cleanupContext = new JustinaDbContext(contextOptions);
            await cleanupContext.IdentityRateLimitBuckets
                .Where(bucket => bucket.BucketKey == emailBucket || bucket.BucketKey == ipBucket)
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task PostgreSql_rate_limit_table_fails_closed_at_total_bucket_capacity()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString),
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL test database to verify rate-limit capacity.");

        const int maximumStoredBuckets = 16_384;
        var contextOptions = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var migrationContext = new JustinaDbContext(contextOptions))
        {
            await migrationContext.Database.MigrateAsync(cancellationToken);
        }

        var prefix = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.AddHours(1);
        try
        {
            int syntheticBuckets;
            await using (var setupContext = new JustinaDbContext(contextOptions))
            {
                await setupContext.IdentityRateLimitBuckets
                    .Where(bucket => bucket.WindowEndsAt <= now)
                    .ExecuteDeleteAsync(cancellationToken);
                var existingBuckets = await setupContext.IdentityRateLimitBuckets.LongCountAsync(cancellationToken);
                Assert.True(existingBuckets <= maximumStoredBuckets);
                syntheticBuckets = checked(maximumStoredBuckets - (int)existingBuckets);
                if (syntheticBuckets > 0)
                {
                    await setupContext.Database.ExecuteSqlAsync($"""
                        INSERT INTO justina.identity_rate_limit_buckets (bucket_key, count, window_ends_at)
                        SELECT {prefix} || lpad(sequence.number::text, 32, '0'), 1, {expiresAt}
                        FROM generate_series(1, {syntheticBuckets}) AS sequence(number)
                        """, cancellationToken);
                }
            }

            var options = new PartnerAccessCodeOptions
            {
                HmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                RequestLimitWindow = TimeSpan.FromMinutes(15),
                MaxRequestsPerIp = maximumStoredBuckets,
                MaxRequestsPerEmail = maximumStoredBuckets
            };
            var hasher = new PartnerAccessCodeHasher(Options.Create(options));
            await using var dbContext = new JustinaDbContext(contextOptions);
            var limiter = new PartnerAccessCodeRateLimiter(dbContext, hasher);
            var result = await limiter.TryBeginRequestAsync(
                IPAddress.Loopback,
                $"capacity-{Guid.NewGuid():N}@example.test",
                options,
                now,
                cancellationToken);

            Assert.False(result.Allowed);
            Assert.True(result.RetryAfter > TimeSpan.Zero);
        }
        finally
        {
            await using var cleanupContext = new JustinaDbContext(contextOptions);
            await cleanupContext.IdentityRateLimitBuckets
                .Where(bucket => bucket.BucketKey.StartsWith(prefix))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }
}
