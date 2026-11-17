namespace Justina.Api.Features.Scheduling;

/// <summary>Compares proposed meeting intervals with each required participant's calendar.</summary>
public static class CalendarAvailability
{
    public sealed record Interval(DateTimeOffset Start, DateTimeOffset End);
    public sealed record Calendar(Guid UserId, bool IsAvailable, IReadOnlyList<Interval> BusyIntervals);
    public sealed record Option(Interval Interval, string Status);

    public static IReadOnlyList<Option> Compare(
        IReadOnlyList<Interval> proposed,
        IReadOnlyList<Calendar> calendars)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentNullException.ThrowIfNull(calendars);
        if (calendars.Count == 0 || calendars.Any(c => c.UserId == Guid.Empty)
            || calendars.Select(c => c.UserId).Distinct().Count() != calendars.Count)
            throw new ArgumentException("At least one distinct participant is required.", nameof(calendars));
        if (proposed.Any(i => i.End <= i.Start)
            || calendars.Any(c => c.BusyIntervals is null || c.BusyIntervals.Any(i => i.End <= i.Start)))
            throw new ArgumentException("Calendar intervals must have a positive duration.");

        return proposed.Select(option => new Option(option,
            calendars.Any(calendar => !calendar.IsAvailable) ? "unverified" :
            calendars.Any(calendar => calendar.BusyIntervals.Any(busy =>
                busy.Start < option.End && option.Start < busy.End)) ? "busy" : "available"))
            .ToArray();
    }
}
