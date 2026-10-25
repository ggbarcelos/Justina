namespace Justina.Api.Features.Minutes;

/// <summary>Server-verified content metadata for one exact meeting, provider ID, and private reference.</summary>
public sealed record VerifiedMeetingContentSource(
    Guid MeetingId,
    string ContentId,
    string PrivateReference,
    string SourceOrigin,
    string ContentType,
    DateTimeOffset? CapturedAt);

/// <summary>Resolves only content whose origin can be verified against server-side source records.</summary>
public interface IMeetingContentSourceResolver
{
    ValueTask<VerifiedMeetingContentSource?> ResolveAsync(
        Guid meetingId,
        string contentId,
        string privateReference,
        CancellationToken cancellationToken);
}

/// <summary>No production provider is configured, so client claims cannot create associated content.</summary>
public sealed class FailClosedMeetingContentSourceResolver : IMeetingContentSourceResolver
{
    public ValueTask<VerifiedMeetingContentSource?> ResolveAsync(
        Guid meetingId,
        string contentId,
        string privateReference,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<VerifiedMeetingContentSource?>(null);
    }
}
