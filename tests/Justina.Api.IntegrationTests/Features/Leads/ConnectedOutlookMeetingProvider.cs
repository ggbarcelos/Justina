using Justina.Api.Features.CalendarConnections;

namespace Justina.Api.IntegrationTests.Features.Leads;

internal sealed class ConnectedOutlookMeetingProvider : IOutlookMeetingAvailabilityProvider
{
    public List<OutlookMeetingInviteRequest> CreatedMeetings { get; } = [];

    public Task<IReadOnlySet<Guid>> GetConnectedUserIdsAsync(
        IReadOnlyCollection<Guid> participantUserIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(participantUserIds.ToHashSet());

    public Task<OutlookMeetingAvailability> CompareOptionsAsync(
        Guid participantUserId,
        IReadOnlyList<OutlookAvailabilityProposal> proposals,
        CancellationToken cancellationToken) =>
        Task.FromResult(new OutlookMeetingAvailability(true, proposals.Select(proposal =>
            new OutlookAvailabilityOption(proposal.OptionId, OutlookAvailabilityStatus.Available)).ToArray()));

    public Task<OutlookScheduledMeeting> CreateTeamsMeetingAsync(
        Guid participantUserId,
        OutlookMeetingInviteRequest request,
        CancellationToken cancellationToken)
    {
        CreatedMeetings.Add(request);
        return Task.FromResult(new OutlookScheduledMeeting(
            $"event-{request.AttendanceId:N}",
            "https://teams.microsoft.com/l/meetup-join/test"));
    }
}
