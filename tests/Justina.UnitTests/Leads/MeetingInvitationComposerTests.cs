using Justina.Api.Features.Leads;

namespace Justina.UnitTests.Leads;

public sealed class MeetingInvitationComposerTests
{
    [Fact]
    public void Calendar_invitation_contains_the_selected_time_zone_link_and_every_participant()
    {
        var startAt = DateTimeOffset.Parse("2027-01-10T13:00:00-03:00");
        var attendees = new[]
        {
            new MeetingInvitee("partner@example.test", "Parceiro"),
            new MeetingInvitee("client@example.test", "Cliente"),
            new MeetingInvitee("commercial@example.test", "Comercial")
        };

        var invite = MeetingInvitationComposer.CreateInvite(
            "partner@example.test", "Cliente", "Parceiro", startAt, startAt.AddHours(1), "America/Sao_Paulo",
            "https://teams.microsoft.com/l/meetup-join/test", attendees, "justina@example.test",
            DateTimeOffset.Parse("2026-11-21T12:00:00Z"), Guid.NewGuid(), Guid.NewGuid());

        Assert.Contains("America/Sao_Paulo", invite.TextBody, StringComparison.Ordinal);
        Assert.NotNull(invite.CalendarContent);
        var unfoldedCalendar = invite.CalendarContent!.Replace("\r\n ", string.Empty, StringComparison.Ordinal);
        Assert.Contains("METHOD:REQUEST", unfoldedCalendar, StringComparison.Ordinal);
        Assert.Contains("DTSTART:20270110T160000Z", unfoldedCalendar, StringComparison.Ordinal);
        Assert.Contains("DTEND:20270110T170000Z", unfoldedCalendar, StringComparison.Ordinal);
        Assert.Contains("LOCATION:https://teams.microsoft.com/l/meetup-join/test", unfoldedCalendar, StringComparison.Ordinal);
        Assert.Contains("mailto:partner@example.test", unfoldedCalendar, StringComparison.Ordinal);
        Assert.Contains("mailto:client@example.test", unfoldedCalendar, StringComparison.Ordinal);
        Assert.Contains("mailto:commercial@example.test", unfoldedCalendar, StringComparison.Ordinal);
    }

    [Fact]
    public void Forward_notice_lists_the_suggestions_and_dashboard_action()
    {
        var dashboardUri = new Uri("https://dashboard.example/alerts/meetings");
        var notice = MeetingInvitationComposer.CreateForwardNotice("commercial@example.test", "Comercial",
            "Cliente", "Parceiro", [(DateTimeOffset.Parse("2027-01-10T13:00:00-03:00"), "America/Sao_Paulo")], dashboardUri);

        Assert.Equal("commercial@example.test", notice.Recipient);
        Assert.Contains("Opção 1", notice.TextBody, StringComparison.Ordinal);
        Assert.Contains("10/01/2027", notice.TextBody, StringComparison.Ordinal);
        Assert.Contains(dashboardUri.AbsoluteUri, notice.TextBody, StringComparison.Ordinal);
        Assert.Contains(dashboardUri.AbsoluteUri, notice.HtmlBody, StringComparison.Ordinal);
        Assert.Null(notice.CalendarContent);
    }
}
