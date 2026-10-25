namespace Justina.Api.Features.Scheduling;

/// <summary>Pure rules shared by scheduling admission and idempotency checks.</summary>
public static class SchedulingRules
{
    /// <summary>Returns whether an interval has positive duration.</summary>
    public static bool IsValidInterval(DateTimeOffset start, DateTimeOffset end) => start < end;

    /// <summary>Checks overlap for two valid half-open intervals.</summary>
    public static bool Overlaps(
        DateTimeOffset firstStart,
        DateTimeOffset firstEnd,
        DateTimeOffset secondStart,
        DateTimeOffset secondEnd) =>
        IsValidInterval(firstStart, firstEnd)
        && IsValidInterval(secondStart, secondEnd)
        && firstStart < secondEnd
        && secondStart < firstEnd;

    /// <summary>Matches only positive expected and current revisions.</summary>
    public static bool MatchesExpectedRevision(long expected, long current) =>
        expected > 0 && current > 0 && expected == current;

    /// <summary>Checks a permitted operation-state transition.</summary>
    public static bool CanTransition(string current, string next)
    {
        if (current is null || next is null)
        {
            return false;
        }

        return (current, next) switch
        {
            (SchedulingOperationStates.Pending, SchedulingOperationStates.Processing) => true,
            (SchedulingOperationStates.Processing, SchedulingOperationStates.Succeeded) => true,
            (SchedulingOperationStates.Processing, SchedulingOperationStates.Conflict) => true,
            (SchedulingOperationStates.Processing, SchedulingOperationStates.Failed) => true,
            (SchedulingOperationStates.Processing, SchedulingOperationStates.Reconciling) => true,
            (SchedulingOperationStates.Reconciling, SchedulingOperationStates.Succeeded) => true,
            (SchedulingOperationStates.Reconciling, SchedulingOperationStates.Conflict) => true,
            (SchedulingOperationStates.Reconciling, SchedulingOperationStates.Failed) => true,
            _ => false,
        };
    }

    /// <summary>Allows replay only when both payload hashes are present and identical.</summary>
    public static bool MatchesPayloadHash(string storedHash, string requestedHash) =>
        !string.IsNullOrEmpty(storedHash)
        && !string.IsNullOrEmpty(requestedHash)
        && string.Equals(storedHash, requestedHash, StringComparison.Ordinal);
}
