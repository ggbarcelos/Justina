namespace Justina.AdminCore.Administration;

public sealed class AccessRevisionConflictException(long? expected, long? actual)
    : InvalidOperationException($"Access revision {expected?.ToString() ?? "missing"} is stale; current revision is {actual?.ToString() ?? "missing"}.")
{
    public long? ExpectedRevision { get; } = expected;

    public long? ActualRevision { get; } = actual;
}

internal static class DomainKey
{
    public static string Normalize(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim().ToLowerInvariant();
    }
}
