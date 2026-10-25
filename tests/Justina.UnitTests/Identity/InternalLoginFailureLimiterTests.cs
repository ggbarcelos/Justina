using System.Net;
using Justina.Api.Features.Access;

namespace Justina.UnitTests.Identity;

public sealed class InternalLoginFailureLimiterTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    [Fact]
    public void Normalized_email_is_blocked_after_five_failures_for_five_minutes()
    {
        var limiter = new InternalLoginFailureLimiter();
        var remoteAddress = IPAddress.Parse("192.0.2.15");

        for (var failure = 1; failure <= 5; failure++)
        {
            using var attempt = limiter.TryBegin(
                "STAFF@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now, out var retryAfter);
            Assert.NotNull(attempt);
            Assert.Null(retryAfter);

            var blockedFor = attempt.RecordFailure(Now);
            if (failure < 5)
            {
                Assert.Null(blockedFor);
            }
            else
            {
                Assert.Equal(Window, blockedFor);
            }
        }

        using var blockedAttempt = limiter.TryBegin(
            "STAFF@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now.AddSeconds(1), out var remaining);
        Assert.Null(blockedAttempt);
        Assert.Equal(Window - TimeSpan.FromSeconds(1), remaining);

        using var afterLockout = limiter.TryBegin(
            "STAFF@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now + Window, out var afterLockoutRetry);
        Assert.NotNull(afterLockout);
        Assert.Null(afterLockoutRetry);
    }

    [Fact]
    public void Remote_address_limit_catches_password_sprays_across_different_emails()
    {
        var limiter = new InternalLoginFailureLimiter();
        var remoteAddress = IPAddress.Parse("192.0.2.25");

        for (var failure = 0; failure < 50; failure++)
        {
            using var attempt = limiter.TryBegin(
                $"USER-{failure}@EXAMPLE.TEST",
                remoteAddress,
                5,
                Window,
                Window,
                Now.AddSeconds(failure),
                out var retryAfter);
            Assert.NotNull(attempt);
            Assert.Null(retryAfter);
            var blockedFor = attempt.RecordFailure(Now.AddSeconds(failure));
            if (failure < 49)
            {
                Assert.Null(blockedFor);
            }
            else
            {
                Assert.Equal(Window, blockedFor);
            }
        }

        using var sprayAttempt = limiter.TryBegin(
            "ANOTHER-USER@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now.AddMinutes(1), out var ipRetryAfter);
        Assert.Null(sprayAttempt);
        Assert.NotNull(ipRetryAfter);
        Assert.True(ipRetryAfter > TimeSpan.Zero);
        Assert.True(ipRetryAfter <= Window);
    }

    [Fact]
    public void In_flight_reservations_prevent_parallel_attempts_from_exceeding_the_limit()
    {
        var limiter = new InternalLoginFailureLimiter();
        var remoteAddress = IPAddress.Parse("192.0.2.35");
        var activeAttempts = new List<InternalLoginFailureLimiter.LoginAttempt>();

        for (var attemptIndex = 0; attemptIndex < 5; attemptIndex++)
        {
            var attempt = limiter.TryBegin(
                "PARALLEL@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now, out var retryAfter);
            Assert.NotNull(attempt);
            Assert.Null(retryAfter);
            activeAttempts.Add(attempt);
        }

        using var excessAttempt = limiter.TryBegin(
            "PARALLEL@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now, out var excessRetryAfter);
        Assert.Null(excessAttempt);
        Assert.Equal(Window, excessRetryAfter);

        foreach (var attempt in activeAttempts)
        {
            attempt.Dispose();
        }

        using var availableAttempt = limiter.TryBegin(
            "PARALLEL@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now, out var availableRetryAfter);
        Assert.NotNull(availableAttempt);
        Assert.Null(availableRetryAfter);
    }

    [Fact]
    public void Full_limiter_does_not_evict_buckets_that_have_recorded_failures()
    {
        var limiter = new InternalLoginFailureLimiter();
        for (var index = 0; index < 8_192; index++)
        {
            var remoteAddress = new IPAddress(new byte[]
            {
                10,
                (byte)(index >> 16),
                (byte)(index >> 8),
                (byte)index
            });
            using var attempt = limiter.TryBegin(
                $"SPRAY-{index}@EXAMPLE.TEST", remoteAddress, 5, Window, Window, Now, out var retryAfter);
            Assert.NotNull(attempt);
            Assert.Null(retryAfter);
            Assert.Null(attempt.RecordFailure(Now));
        }

        using var excessAttempt = limiter.TryBegin(
            "NEW-ADDRESS@EXAMPLE.TEST",
            IPAddress.Parse("198.51.100.10"),
            5,
            Window,
            Window,
            Now,
            out var excessRetryAfter);

        Assert.Null(excessAttempt);
        Assert.Equal(TimeSpan.FromSeconds(1), excessRetryAfter);
    }
}
