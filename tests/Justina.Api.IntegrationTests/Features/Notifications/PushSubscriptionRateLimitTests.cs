using System.Security.Cryptography;
using Justina.Api.Features.Notifications;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.IntegrationTests.Features.Notifications;

[Collection(AuthApiTestCollection.Name)]
public sealed class PushSubscriptionRateLimitTests
{
    [Fact]
    public async Task PostgreSql_registration_limit_is_shared_across_limiter_instances()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString),
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to verify the shared push registration limit.");

        var contextOptions = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using (var migrationContext = new JustinaDbContext(contextOptions))
        {
            await migrationContext.Database.MigrateAsync(cancellationToken);
        }

        var hmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var hasherA = new PartnerAccessCodeHasher(Options.Create(new PartnerAccessCodeOptions { HmacKey = hmacKey }));
        var hasherB = new PartnerAccessCodeHasher(Options.Create(new PartnerAccessCodeOptions { HmacKey = hmacKey }));
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var bucketKey = hasherA.ComputeRateLimitBucketKey(
            "push-subscription-registration",
            "user",
            userId.ToString("N"),
            TimeSpan.FromMinutes(1),
            windowNumber: 0);

        try
        {
            var attempts = Enumerable.Range(0, 40).Select(async index =>
            {
                await using var dbContext = new JustinaDbContext(contextOptions);
                var limiter = new PushSubscriptionRateLimiter(dbContext, index % 2 == 0 ? hasherA : hasherB);
                return await limiter.TryAcquireAsync(userId, now, cancellationToken);
            });
            var results = await Task.WhenAll(attempts);

            Assert.Equal(20, results.Count(result => result.Allowed));
            Assert.All(results.Where(result => !result.Allowed), result => Assert.True(result.RetryAfter > TimeSpan.Zero));

            await using var verifyContext = new JustinaDbContext(contextOptions);
            Assert.Equal(40L, await verifyContext.IdentityRateLimitBuckets
                .Where(bucket => bucket.BucketKey == bucketKey)
                .Select(bucket => bucket.Count)
                .SingleAsync(cancellationToken));
        }
        finally
        {
            await using var cleanupContext = new JustinaDbContext(contextOptions);
            await cleanupContext.IdentityRateLimitBuckets
                .Where(bucket => bucket.BucketKey == bucketKey)
                .ExecuteDeleteAsync(cancellationToken);
        }
    }
}
