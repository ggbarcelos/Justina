using Justina.Api.Features.Leads;

namespace Justina.UnitTests.Leads;

public sealed class LeadWorkflowRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Meeting_request_requires_forwarding_before_schedule_and_locks_partner_edits()
    {
        var attendance = NewAttendance();
        Assert.Throws<InvalidOperationException>(() => attendance.ScheduleMeeting(Now.AddDays(1), "UTC", null, Now));
        var requesterContactId = Guid.NewGuid();
        attendance.RequestMeeting(Now, requesterContactId, " Partner contact ", " partner@example.test ");
        Assert.Equal(MeetingRequestStates.Requested, attendance.MeetingRequestStatus);
        Assert.Equal(requesterContactId, attendance.MeetingRequesterContactId);
        Assert.Equal("Partner contact", attendance.MeetingRequesterName);
        Assert.Equal("partner@example.test", attendance.MeetingRequesterEmail);
        Assert.Equal(2, attendance.Revision);
        Assert.Throws<InvalidOperationException>(() => attendance.RequestMeeting(
            Now, requesterContactId, "Partner contact", "partner@example.test"));
        Assert.Throws<InvalidOperationException>(() => attendance.DeleteByPartner(Now));
        Assert.Throws<InvalidOperationException>(() => attendance.RecordLeadUpdate(Now));

        attendance.ForwardMeetingRequest(Guid.NewGuid(), Now);
        Assert.Throws<ArgumentException>(() => attendance.ScheduleMeeting(Now, "UTC", null, Now));
        attendance.ScheduleMeeting(Now.AddHours(1), "UTC", "https://example.test/meeting", Now);
        Assert.Equal(MeetingRequestStates.Scheduled, attendance.MeetingRequestStatus);
        Assert.Equal(Now.AddHours(1), attendance.MeetingScheduledAt);
        Assert.Equal(4, attendance.Revision);
    }

    [Fact]
    public void Deleted_lead_cannot_be_edited_or_request_a_meeting()
    {
        var attendance = NewAttendance();
        attendance.DeleteByPartner(Now);
        Assert.True(attendance.IsDeleted);
        Assert.Equal(2, attendance.Revision);
        Assert.Throws<InvalidOperationException>(() => attendance.RecordLeadUpdate(Now));
        Assert.Throws<InvalidOperationException>(() => attendance.RequestMeeting(
            Now, Guid.NewGuid(), "Partner contact", "partner@example.test"));
        Assert.Throws<InvalidOperationException>(() => attendance.DeleteByPartner(Now));
    }

    [Fact]
    public void Commercial_follow_up_requires_consistent_action_and_date()
    {
        var attendance = NewAttendance();
        Assert.Throws<ArgumentException>(() => attendance.UpdateCommercialFollowUp("hot", "contact", null, Now));
        Assert.Throws<ArgumentException>(() => attendance.UpdateCommercialFollowUp("hot", "none", Now, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => attendance.UpdateCommercialFollowUp("invalid", "none", null, Now));
        Assert.Equal(1, attendance.Revision);
        attendance.UpdateCommercialFollowUp("hot", "contact", Now.AddDays(1), Now);
        Assert.Equal("hot", attendance.Temperature);
        Assert.Equal("contact", attendance.NextAction);
        Assert.Equal(Now.AddDays(1), attendance.NextActionAt);
        Assert.Equal(2, attendance.Revision);
    }

    [Fact]
    public void Fiscal_identification_is_normalized_and_source_is_distinct_from_origin()
    {
        var lead = new LeadEntity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Pessoa", "Contato", "a@example.test", "Motivo", "partner", Now,
            LeadSources.Referral, LeadPartyKinds.Individual, "529.982.247-25");
        Assert.Equal("52998224725", lead.TaxIdentifier);
        lead.UpdateContactDetails("Pessoa", "Contato", "a@example.test", "Motivo", LeadSources.Website);
        Assert.Equal("partner", lead.Origin);
        Assert.Equal(LeadSources.Website, lead.Source);
        Assert.Throws<ArgumentException>(() => new LeadEntity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Pessoa", "Contato", "a@example.test", "Motivo", "partner", Now,
            LeadSources.Referral, LeadPartyKinds.Individual, "111.111.111-11"));
    }

    [Fact]
    public void Company_requires_valid_cnpj_and_legal_name()
    {
        LeadEntity Company(string document, string? legalName) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "Representante", "Contato", "a@example.test", "Motivo", "internal", Now,
            LeadSources.Event, LeadPartyKinds.Company, document, legalName);
        var lead = Company("11.222.333/0001-81", " Empresa de teste ");
        Assert.Equal("11222333000181", lead.TaxIdentifier);
        Assert.Equal("Empresa de teste", lead.LegalName);
        Assert.Throws<ArgumentException>(() => Company("11.111.111/1111-11", "Empresa"));
        Assert.Throws<ArgumentException>(() => Company("11.222.333/0001-81", " "));
    }

    private static AttendanceEntity NewAttendance() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Now);
}
