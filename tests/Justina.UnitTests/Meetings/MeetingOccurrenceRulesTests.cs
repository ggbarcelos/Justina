using Justina.Api.Features.Meetings;

namespace Justina.UnitTests.Meetings;

public sealed class MeetingOccurrenceRulesTests
{
    [Theory]
    [InlineData(1, 2, true, true, OccurrenceDecision.Conflict)]
    [InlineData(1, 1, false, true, OccurrenceDecision.Existing)]
    [InlineData(1, 1, true, true, OccurrenceDecision.Existing)]
    [InlineData(1, 1, false, false, OccurrenceDecision.NotOccurred)]
    [InlineData(1, 1, true, false, OccurrenceDecision.Create)]
    public void Revision_and_persisted_occurrence_determine_the_decision(long requested, long actual, bool occurred, bool exists, OccurrenceDecision expected) =>
        Assert.Equal(expected, MeetingOccurrenceRules.Decide(requested, actual, occurred, exists));

    [Fact]
    public void Request_rejects_missing_scope_invalid_revision_and_blank_or_oversized_evidence()
    {
        var id = Guid.NewGuid();
        Assert.True(MeetingOccurrenceRules.IsValid(id, 1, null));
        Assert.False(MeetingOccurrenceRules.IsValid(Guid.Empty, 1, null));
        Assert.False(MeetingOccurrenceRules.IsValid(id, 0, null));
        Assert.False(MeetingOccurrenceRules.IsValid(id, 1, "  "));
        Assert.False(MeetingOccurrenceRules.IsValid(id, 1, new string('a', 2049)));
    }
}
