using Justina.Api.Features.Leads;

namespace Justina.Api.IntegrationTests.Features.Leads;

internal sealed class DeterministicMeetingLinkProvider : IMeetingLinkProvider
{
    public List<MeetingLinkRequest> CreatedMeetings { get; } = [];

    public Task<MeetingLinkResult> CreateOrGetAsync(MeetingLinkRequest meeting, CancellationToken cancellationToken)
    {
        CreatedMeetings.Add(meeting);
        return Task.FromResult(new MeetingLinkResult("https://teams.microsoft.com/l/meetup-join/test"));
    }
}
