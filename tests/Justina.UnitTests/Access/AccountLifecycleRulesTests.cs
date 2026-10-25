using Justina.Api.Infrastructure.Identity;

namespace Justina.UnitTests.Access;

public sealed class AccountLifecycleRulesTests
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Consume_before_expiry_succeeds_once_and_increments_version()
    {
        var invitation = CreateInvitation();
        var consumedAt = CreatedAt.AddHours(1);
        Assert.Equal(1L, invitation.Version);

        invitation.Consume(consumedAt);

        Assert.Equal(consumedAt, invitation.ConsumedAt);
        Assert.Null(invitation.RevokedAt);
        Assert.Equal(2L, invitation.Version);
        Assert.Throws<InvalidOperationException>(() => invitation.Consume(consumedAt.AddSeconds(1)));
        Assert.Equal(consumedAt, invitation.ConsumedAt);
        Assert.Equal(2L, invitation.Version);
        Assert.Throws<InvalidOperationException>(() => invitation.Revoke(consumedAt.AddSeconds(1)));
        Assert.Equal(2L, invitation.Version);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Consume_at_or_after_expiry_is_rejected_without_mutating(long secondsAfterExpiry)
    {
        var invitation = CreateInvitation();
        var attemptedAt = invitation.ExpiresAt.AddSeconds(secondsAfterExpiry);

        Assert.Throws<InvalidOperationException>(() => invitation.Consume(attemptedAt));

        Assert.Null(invitation.ConsumedAt);
        Assert.Null(invitation.RevokedAt);
        Assert.Equal(1L, invitation.Version);
    }

    [Fact]
    public void Consume_before_creation_is_rejected_without_mutating()
    {
        var invitation = CreateInvitation();

        Assert.Throws<InvalidOperationException>(() => invitation.Consume(CreatedAt.AddTicks(-1)));

        Assert.Null(invitation.ConsumedAt);
        Assert.Null(invitation.RevokedAt);
        Assert.Equal(1L, invitation.Version);
    }

    [Fact]
    public void Revoke_blocks_consumption_and_repeated_revocation_without_incrementing_version_again()
    {
        var invitation = CreateInvitation();
        var revokedAt = CreatedAt.AddMinutes(2);
        Assert.Equal(1L, invitation.Version);

        invitation.Revoke(revokedAt);

        Assert.Equal(revokedAt, invitation.RevokedAt);
        Assert.Null(invitation.ConsumedAt);
        Assert.Equal(2L, invitation.Version);
        Assert.Throws<InvalidOperationException>(() => invitation.Consume(revokedAt.AddSeconds(1)));
        Assert.Throws<InvalidOperationException>(() => invitation.Revoke(revokedAt.AddSeconds(1)));
        Assert.Equal(revokedAt, invitation.RevokedAt);
        Assert.Equal(2L, invitation.Version);
    }

    [Fact]
    public void Revoke_before_creation_is_rejected_without_mutating()
    {
        var invitation = CreateInvitation();

        Assert.Throws<InvalidOperationException>(() => invitation.Revoke(CreatedAt.AddTicks(-1)));

        Assert.Null(invitation.ConsumedAt);
        Assert.Null(invitation.RevokedAt);
        Assert.Equal(1L, invitation.Version);
    }

    private static InternalAccountInvitation CreateInvitation() => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        revision: 1,
        tokenDigest: new string('a', 64),
        CreatedAt,
        CreatedAt.AddHours(24));
}
