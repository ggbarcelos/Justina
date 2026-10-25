using Justina.Api.Infrastructure.Identity;
using Microsoft.Extensions.Options;

namespace Justina.UnitTests.Access;

public sealed class PartnerAccessCodeRateLimiterTests
{
    [Fact]
    public void Fixed_window_bucket_keys_are_stable_and_do_not_contain_the_subject()
    {
        var secret = Convert.ToBase64String(Enumerable.Range(0, 32).Select(value => (byte)value).ToArray());
        var options = Options.Create(new PartnerAccessCodeOptions { HmacKey = secret });
        var firstHasher = new PartnerAccessCodeHasher(options);
        var secondHasher = new PartnerAccessCodeHasher(options);
        const string email = "private-address@example.test";

        var window = TimeSpan.FromMinutes(15);
        var firstKey = firstHasher.ComputeRateLimitBucketKey("request", "email", email, window, 1234);
        var afterRestartKey = secondHasher.ComputeRateLimitBucketKey("request", "email", email, window, 1234);
        var nextWindowKey = firstHasher.ComputeRateLimitBucketKey("request", "email", email, window, 1235);
        var changedWindowKey = firstHasher.ComputeRateLimitBucketKey("request", "email", email, TimeSpan.FromMinutes(30), 1234);

        Assert.Equal(firstKey, afterRestartKey);
        Assert.NotEqual(firstKey, nextWindowKey);
        Assert.NotEqual(firstKey, changedWindowKey);
        Assert.Equal(64, firstKey.Length);
        Assert.DoesNotContain(email, firstKey, StringComparison.Ordinal);
    }
}
