namespace Justina.Api.Features.Minutes;

/// <summary>Pure fail-closed rules for content authorization and automatic minute generation.</summary>
public static class MinuteRules
{
    public static bool IsContentUseAuthorized(
        ContentUseAuthorization? authorization,
        Guid meetingId,
        Guid sourceId,
        string purpose,
        bool rolePolicyApproved,
        bool purposePolicyApproved,
        DateTimeOffset now)
    {
        if (authorization is null
            || !rolePolicyApproved
            || !purposePolicyApproved
            || meetingId == Guid.Empty
            || sourceId == Guid.Empty
            || string.IsNullOrWhiteSpace(purpose)
            || !authorization.MatchesScope(meetingId, sourceId, purpose)
            || authorization.ActorUserId == Guid.Empty
            || string.IsNullOrWhiteSpace(authorization.ActorRole)
            || !authorization.ActorRoleVerified
            || string.IsNullOrWhiteSpace(authorization.EvidenceReference))
        {
            return false;
        }

        now = now.ToUniversalTime();
        return authorization.AuthorizedAt <= now
            && (authorization.RevokedAt is null || now < authorization.RevokedAt.Value);
    }

    public static bool CanGenerateAutomatically(
        ContentUseAuthorization? authorization,
        Guid meetingId,
        Guid sourceId,
        string purpose,
        bool rolePolicyApproved,
        bool purposePolicyApproved,
        bool hasGenerateMinutesPermission,
        string sourceOrigin,
        bool sourceAvailable,
        DateTimeOffset now) =>
        hasGenerateMinutesPermission
        && sourceAvailable
        && IsUsableSourceOrigin(sourceOrigin)
        && IsContentUseAuthorized(
            authorization,
            meetingId,
            sourceId,
            purpose,
            rolePolicyApproved,
            purposePolicyApproved,
            now);

    public static bool IsUsableSourceOrigin(string? sourceOrigin) =>
        string.Equals(sourceOrigin, "transcript", StringComparison.Ordinal);

    public static bool IsUsableTranscriptSource(string? sourceOrigin, string? contentType, string? privateReference) =>
        IsUsableSourceOrigin(sourceOrigin)
        && string.Equals(contentType, "transcript", StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(privateReference);

    public static bool IsFieldConfirmed(MinuteField? field) =>
        field?.State == MinuteFieldStates.Confirmed;
}
