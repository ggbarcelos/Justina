using Justina.Api.Features.Access;

namespace Justina.UnitTests.Access;

public sealed class PartnerAccessCodeResponseTimingTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Neutral_response_floor_only_waits_for_the_remaining_duration()
    {
        var minimum = PartnerAccessCodeResponseTiming.MinimumNeutralResponseDuration;

        Assert.Equal(minimum, PartnerAccessCodeResponseTiming.GetRemainingDelay(StartedAt, StartedAt, minimum));
        Assert.Equal(TimeSpan.FromMilliseconds(100), PartnerAccessCodeResponseTiming.GetRemainingDelay(
            StartedAt,
            StartedAt.AddMilliseconds(150),
            minimum));
        Assert.Equal(TimeSpan.Zero, PartnerAccessCodeResponseTiming.GetRemainingDelay(
            StartedAt,
            StartedAt.Add(minimum),
            minimum));
        Assert.Equal(minimum, PartnerAccessCodeResponseTiming.GetRemainingDelay(
            StartedAt,
            StartedAt.AddMilliseconds(-500),
            minimum));
    }
}
