using System.Globalization;
using System.Net.Mail;
using System.Text;
using System.Text.Encodings.Web;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Justina.Api.Features.Leads;

public sealed record MeetingInvitee(string Email, string? Name);
public sealed record MeetingLinkRequest(string ExternalId, string Subject, DateTimeOffset StartAt,
    DateTimeOffset EndAt);
public sealed record MeetingLinkResult(string JoinUrl);

public interface IMeetingLinkProvider
{
    Task<MeetingLinkResult> CreateOrGetAsync(MeetingLinkRequest meeting, CancellationToken cancellationToken);
}

/// <summary>Encrypted, retryable SMTP outbox message for forwarded requests and calendar invitations.</summary>
public sealed class MeetingEmailDeliveryEntity
{
    private MeetingEmailDeliveryEntity() { }

    public MeetingEmailDeliveryEntity(Guid id, Guid attendanceEventId, string recipientEmail, string protectedEnvelope,
        DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        Id = PersistenceValue.RequiredId(id, nameof(id));
        AttendanceEventId = PersistenceValue.RequiredId(attendanceEventId, nameof(attendanceEventId));
        if (!MailAddress.TryCreate(recipientEmail?.Trim(), out var address)
            || !string.Equals(address.Address, recipientEmail?.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A valid recipient email address is required.", nameof(recipientEmail));
        if (address.Address.Length > 320) throw new ArgumentException("Recipient email is too long.", nameof(recipientEmail));
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedEnvelope);
        var createdUtc = createdAt.ToUniversalTime();
        var expiresUtc = expiresAt.ToUniversalTime();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(expiresUtc, createdUtc);
        RecipientEmail = address.Address;
        NormalizedRecipient = address.Address.ToLowerInvariant();
        ProtectedEnvelope = protectedEnvelope;
        CreatedAt = createdUtc;
        ExpiresAt = expiresUtc;
        Version = 1;
    }

    public Guid Id { get; private set; }
    public Guid AttendanceEventId { get; private set; }
    public string RecipientEmail { get; private set; } = string.Empty;
    public string NormalizedRecipient { get; private set; } = string.Empty;
    public string? ProtectedEnvelope { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public DateTimeOffset? ExpiredAt { get; private set; }
    public long Version { get; private set; }

    public void RecordAttempt(DateTimeOffset attemptedAt)
    {
        if (ProtectedEnvelope is null || AcceptedAt is not null || ExpiredAt is not null
            || attemptedAt < CreatedAt || attemptedAt >= ExpiresAt)
            throw new InvalidOperationException("The meeting email is not available for delivery.");
        AttemptCount = checked(AttemptCount + 1);
        LastAttemptAt = attemptedAt.ToUniversalTime();
        Version = checked(Version + 1);
    }

    public void MarkAccepted(DateTimeOffset acceptedAt)
    {
        if (ProtectedEnvelope is null || AcceptedAt is not null || ExpiredAt is not null
            || acceptedAt < CreatedAt || acceptedAt >= ExpiresAt)
            throw new InvalidOperationException("The meeting email is not available for acceptance.");
        AcceptedAt = acceptedAt.ToUniversalTime();
        ProtectedEnvelope = null;
        Version = checked(Version + 1);
    }

    public void MarkExpired(DateTimeOffset expiredAt)
    {
        if (ProtectedEnvelope is null || AcceptedAt is not null || ExpiredAt is not null
            || expiredAt < ExpiresAt)
            throw new InvalidOperationException("The meeting email is not available for expiry.");
        ExpiredAt = expiredAt.ToUniversalTime();
        ProtectedEnvelope = null;
        Version = checked(Version + 1);
    }
}

internal sealed class MeetingEmailDeliveryEntityConfiguration : IEntityTypeConfiguration<MeetingEmailDeliveryEntity>
{
    public void Configure(EntityTypeBuilder<MeetingEmailDeliveryEntity> builder)
    {
        builder.ToTable("meeting_email_deliveries", JustinaDbContext.SchemaName, table =>
        {
            table.HasCheckConstraint("ck_meeting_email_deliveries_expiry", "expires_at > created_at");
            table.HasCheckConstraint("ck_meeting_email_deliveries_attempts", "attempt_count >= 0 AND version > 0");
        });
        builder.HasKey(item => item.Id).HasName("pk_meeting_email_deliveries");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.AttendanceEventId).HasColumnName("attendance_event_id").IsRequired();
        builder.Property(item => item.RecipientEmail).HasColumnName("recipient_email").HasMaxLength(320).IsRequired();
        builder.Property(item => item.NormalizedRecipient).HasColumnName("normalized_recipient").HasMaxLength(320).IsRequired();
        builder.Property(item => item.ProtectedEnvelope).HasColumnName("protected_envelope");
        builder.Property(item => item.AttemptCount).HasColumnName("attempt_count").IsRequired();
        builder.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(item => item.ExpiresAt).HasColumnName("expires_at").IsRequired();
        builder.Property(item => item.LastAttemptAt).HasColumnName("last_attempt_at");
        builder.Property(item => item.AcceptedAt).HasColumnName("accepted_at");
        builder.Property(item => item.ExpiredAt).HasColumnName("expired_at");
        builder.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken().ValueGeneratedNever();
        builder.HasIndex(item => new { item.AttendanceEventId, item.NormalizedRecipient }).IsUnique()
            .HasDatabaseName("ux_meeting_email_deliveries_event_recipient");
        builder.HasIndex(item => new { item.AcceptedAt, item.ExpiredAt, item.ExpiresAt, item.LastAttemptAt })
            .HasDatabaseName("ix_meeting_email_deliveries_pending");
        builder.HasOne<AttendanceEvent>().WithMany().HasForeignKey(item => item.AttendanceEventId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_meeting_email_deliveries_attendance_events_event_id");
    }
}

public sealed record MeetingEmailEnvelope(string Recipient, string Subject, string TextBody, string HtmlBody,
    string? CalendarContent = null);

public static class MeetingInvitationComposer
{
    public static MeetingEmailEnvelope CreateForwardNotice(string recipient, string commercialName, string leadName,
        string partnerName, IReadOnlyList<(DateTimeOffset At, string TimeZoneId)> suggestions, Uri dashboardUri)
    {
        var times = suggestions.Select(item => FormatLocal(item.At, item.TimeZoneId)).ToArray();
        var subject = $"Reunião encaminhada para você — {leadName}";
        var text = $"Olá, {commercialName}.\n\nVocê foi selecionado(a) para participar de uma reunião solicitada pelo parceiro {partnerName} para o cliente {leadName}.\n\n" +
            "Horários sugeridos:\n" + string.Join("\n", times.Select((time, index) => $"Opção {index + 1}: {time}")) +
            $"\n\nAcesse o Justina para escolher uma opção: {dashboardUri.AbsoluteUri}";
        var options = string.Join("", times.Select((time, index) => $"<li>Opção {index + 1}: {HtmlEncoder.Default.Encode(time)}</li>"));
        var html = $"<p>Olá, {HtmlEncoder.Default.Encode(commercialName)}.</p>" +
            $"<p>Você foi selecionado(a) para participar de uma reunião solicitada pelo parceiro <strong>{HtmlEncoder.Default.Encode(partnerName)}</strong> para o cliente <strong>{HtmlEncoder.Default.Encode(leadName)}</strong>.</p>" +
            $"<p>Horários sugeridos:</p><ul>{options}</ul><p><a href=\"{HtmlEncoder.Default.Encode(dashboardUri.AbsoluteUri)}\">Acessar o Justina e escolher uma opção</a></p>";
        return new MeetingEmailEnvelope(recipient, subject, text, html);
    }

    public static MeetingEmailEnvelope CreateInvite(string recipient, string leadName, string partnerName,
        DateTimeOffset startAt, DateTimeOffset endAt, string timeZoneId, string joinUrl,
        IReadOnlyList<MeetingInvitee> attendees, string organizerEmail, DateTimeOffset createdAt,
        Guid attendanceId, Guid optionId)
    {
        var localTime = FormatLocal(startAt, timeZoneId);
        var subject = $"Convite de reunião Justina — {leadName}";
        var text = $"Reunião com {leadName}, encaminhada por {partnerName}.\nData e horário: {localTime}.\n\nEntrar na reunião: {joinUrl}\n\nO arquivo de calendário inclui todos os participantes.";
        var html = $"<p>Reunião com <strong>{HtmlEncoder.Default.Encode(leadName)}</strong>, encaminhada por {HtmlEncoder.Default.Encode(partnerName)}.</p>" +
            $"<p>Data e horário: {HtmlEncoder.Default.Encode(localTime)}</p><p><a href=\"{HtmlEncoder.Default.Encode(joinUrl)}\">Entrar na reunião no Teams</a></p>";
        var calendar = CreateCalendarContent(subject, startAt, endAt, timeZoneId, joinUrl, attendees,
            organizerEmail, createdAt, attendanceId, optionId);
        return new MeetingEmailEnvelope(recipient, subject, text, html, calendar);
    }

    public static string CreateCalendarContent(string subject, DateTimeOffset startAt, DateTimeOffset endAt,
        string timeZoneId, string joinUrl, IReadOnlyList<MeetingInvitee> attendees, string organizerEmail,
        DateTimeOffset createdAt, Guid attendanceId, Guid optionId)
    {
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR", "PRODID:-//Justina//Meeting Invitation//PT-BR", "VERSION:2.0", "CALSCALE:GREGORIAN",
            "METHOD:REQUEST", "BEGIN:VEVENT", $"UID:{attendanceId:N}-{optionId:N}@justina", $"DTSTAMP:{Utc(createdAt)}",
            $"DTSTART:{Utc(startAt)}", $"DTEND:{Utc(endAt)}", "SEQUENCE:0", "STATUS:CONFIRMED",
            $"SUMMARY:{EscapeText(subject)}", $"LOCATION:{EscapeText(joinUrl)}",
            $"DESCRIPTION:{EscapeText($"Entrar no Teams: {joinUrl}\\nFuso horário: {timeZoneId}")}",
            $"ORGANIZER;CN=Justina:mailto:{organizerEmail.Trim()}"
        };
        foreach (var attendee in attendees)
        {
            var name = string.IsNullOrWhiteSpace(attendee.Name) ? attendee.Email : attendee.Name.Trim();
            lines.Add($"ATTENDEE;CN=\"{EscapeText(name)}\";ROLE=REQ-PARTICIPANT;RSVP=TRUE:mailto:{attendee.Email.Trim()}");
        }
        lines.Add("END:VEVENT");
        lines.Add("END:VCALENDAR");
        return string.Join("\r\n", lines.SelectMany(FoldLine)) + "\r\n";
    }

    private static string FormatLocal(DateTimeOffset at, string timeZoneId)
    {
        try
        {
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            var localTime = TimeZoneInfo.ConvertTime(at, timeZone)
                .ToString("dd/MM/yyyy 'às' HH:mm zzz", CultureInfo.GetCultureInfo("pt-BR"));
            return $"{localTime} ({timeZoneId})";
        }
        catch (TimeZoneNotFoundException)
        {
            return at.ToString("dd/MM/yyyy 'às' HH:mm 'UTC'", CultureInfo.GetCultureInfo("pt-BR"));
        }
        catch (InvalidTimeZoneException)
        {
            return at.ToString("dd/MM/yyyy 'às' HH:mm 'UTC'", CultureInfo.GetCultureInfo("pt-BR"));
        }
    }

    private static string Utc(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string EscapeText(string? value) => (value ?? string.Empty)
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\r\n", "\\n", StringComparison.Ordinal)
        .Replace("\r", "\\n", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal)
        .Replace(";", "\\;", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal);

    private static IEnumerable<string> FoldLine(string line)
    {
        var chunk = new StringBuilder();
        var bytes = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (bytes + runeBytes > 73)
            {
                yield return chunk.ToString();
                chunk.Clear();
                chunk.Append(' ');
                bytes = 1;
            }
            chunk.Append(rune.ToString());
            bytes += runeBytes;
        }
        yield return chunk.ToString();
    }
}
