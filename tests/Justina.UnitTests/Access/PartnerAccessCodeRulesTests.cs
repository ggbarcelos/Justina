using Justina.Api.Infrastructure.Identity;

namespace Justina.UnitTests.Access;

public sealed class PartnerAccessCodeRulesTests
{
    private static readonly DateTimeOffset IssuedAt = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Code_is_available_only_before_expiry_and_while_unconsumed_and_unrevoked()
    {
        var code = NewCode();

        Assert.True(code.IsAvailable(IssuedAt));
        Assert.True(code.IsAvailable(IssuedAt.AddMinutes(9)));
        Assert.False(code.IsAvailable(IssuedAt.AddMinutes(10)));

        Assert.True(code.TryConsume(IssuedAt.AddMinutes(1)));
        Assert.False(code.IsAvailable(IssuedAt.AddMinutes(1)));
        Assert.False(code.TryConsume(IssuedAt.AddMinutes(2)));
        Assert.Equal(0, code.FailedAttempts);
    }

    [Fact]
    public void Reissue_carries_consecutive_failures_after_expiry_within_the_failure_cooldown()
    {
        var code = NewCode(maxFailedAttempts: 5);
        code.TryRecordFailure(IssuedAt.AddMinutes(1));
        code.TryRecordFailure(IssuedAt.AddMinutes(2));

        Assert.False(code.IsAvailable(IssuedAt.AddMinutes(10)));
        Assert.Equal(2, code.GetFailureCountForReissue(IssuedAt.AddMinutes(14), TimeSpan.FromMinutes(15)));
        Assert.Equal(IssuedAt.AddMinutes(2), code.LastFailedAt);
    }

    [Fact]
    public void Reissue_resets_failure_count_at_the_exact_cooldown_boundary()
    {
        var code = NewCode(maxFailedAttempts: 5);
        code.TryRecordFailure(IssuedAt.AddMinutes(1));
        code.TryRecordFailure(IssuedAt.AddMinutes(2));

        Assert.Equal(0, code.GetFailureCountForReissue(IssuedAt.AddMinutes(17), TimeSpan.FromMinutes(15)));
        Assert.Equal(0, code.GetFailureCountForReissue(IssuedAt.AddMinutes(18), TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public void Successful_consume_resets_the_failure_streak_for_the_next_issue()
    {
        var code = NewCode(maxFailedAttempts: 3);
        code.TryRecordFailure(IssuedAt.AddMinutes(1));
        code.TryRecordFailure(IssuedAt.AddMinutes(2));

        Assert.True(code.TryConsume(IssuedAt.AddMinutes(3)));
        Assert.Null(code.LastFailedAt);
        Assert.Equal(0, code.GetFailureCountForReissue(IssuedAt.AddMinutes(4), TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public void Failure_limit_blocks_more_failures_but_does_not_block_correct_consumption()
    {
        var code = NewCode(maxFailedAttempts: 2);

        Assert.False(code.TryRecordFailure(IssuedAt.AddMinutes(1)));
        Assert.True(code.TryRecordFailure(IssuedAt.AddMinutes(2)));
        Assert.Equal(2, code.FailedAttempts);
        Assert.True(code.TryRecordFailure(IssuedAt.AddMinutes(3)));
        Assert.Equal(2, code.FailedAttempts);
        Assert.Equal(IssuedAt.AddMinutes(3), code.LastFailedAt);
        Assert.True(code.IsAvailable(IssuedAt.AddMinutes(3)));
        Assert.True(code.TryConsume(IssuedAt.AddMinutes(4)));
        Assert.Equal(0, code.FailedAttempts);
    }

    [Fact]
    public void Reissue_revokes_previous_code_without_changing_failure_count()
    {
        var code = NewCode(maxFailedAttempts: 5);
        code.TryRecordFailure(IssuedAt.AddMinutes(1));

        Assert.True(code.TryRevoke(IssuedAt.AddMinutes(2)));
        Assert.False(code.IsAvailable(IssuedAt.AddMinutes(2)));
        Assert.Equal(1, code.GetFailureCountForReissue(IssuedAt.AddMinutes(3), TimeSpan.FromMinutes(15)));
        Assert.False(code.TryRevoke(IssuedAt.AddMinutes(4)));
    }

    private static PartnerAccessCode NewCode(int maxFailedAttempts = 5) => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        "PARTNER@EXAMPLE.TEST",
        new string('a', 64),
        IssuedAt,
        IssuedAt.AddMinutes(10),
        maxFailedAttempts);
}
