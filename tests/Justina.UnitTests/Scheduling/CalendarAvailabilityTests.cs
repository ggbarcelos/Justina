using Justina.Api.Features.Scheduling;

namespace Justina.UnitTests.Scheduling;

public sealed class CalendarAvailabilityTests
{
    [Fact]
    public void Compares_all_participants_and_treats_adjacent_meetings_as_available()
    {
        var start = new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);
        var proposals = new[] { new CalendarAvailability.Interval(start, start.AddHours(1)),
            new CalendarAvailability.Interval(start.AddHours(1), start.AddHours(2)) };
        var calendars = new[] { new CalendarAvailability.Calendar(Guid.NewGuid(), true,
            [new CalendarAvailability.Interval(start.AddHours(1), start.AddHours(2))]) };

        var result = CalendarAvailability.Compare(proposals, calendars);

        Assert.Equal("available", result[0].Status);
        Assert.Equal("busy", result[1].Status);
    }

    [Fact]
    public void Unavailable_calendar_is_never_reported_as_free()
    {
        var start = new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);
        var result = CalendarAvailability.Compare(
            [new CalendarAvailability.Interval(start, start.AddHours(1))],
            [new CalendarAvailability.Calendar(Guid.NewGuid(), false, [])]);

        Assert.Equal("unverified", Assert.Single(result).Status);
    }
}
