using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Microsoft365;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.CalendarConnections;

public sealed class OutlookConnection
{
    public Guid UserId { get; set; }
    public string? ProtectedRefreshToken { get; set; }
    public string? Account { get; set; }
    public string? State { get; set; }
    public string? ProtectedVerifier { get; set; }
    public Guid SessionId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed record OutlookAvailabilityProposal(Guid OptionId, DateTimeOffset StartAt, DateTimeOffset EndAt);

public enum OutlookAvailabilityStatus
{
    Available,
    Busy,
    Unverified
}

public sealed record OutlookAvailabilityOption(Guid OptionId, OutlookAvailabilityStatus Status);

public sealed record OutlookMeetingAvailability(bool CalendarConnected, IReadOnlyList<OutlookAvailabilityOption> Options);
public sealed record OutlookMeetingAttendee(string EmailAddress, string? Name = null);
public sealed record OutlookMeetingInviteRequest(Guid AttendanceId, string Subject, DateTimeOffset StartAt,
    DateTimeOffset EndAt, string TimeZoneId, IReadOnlyList<OutlookMeetingAttendee> Attendees);
public sealed record OutlookScheduledMeeting(string EventId, string JoinUrl);

public interface IOutlookMeetingAvailabilityProvider
{
    Task<IReadOnlySet<Guid>> GetConnectedUserIdsAsync(
        IReadOnlyCollection<Guid> participantUserIds,
        CancellationToken cancellationToken);

    Task<OutlookMeetingAvailability> CompareOptionsAsync(
        Guid participantUserId,
        IReadOnlyList<OutlookAvailabilityProposal> proposals,
        CancellationToken cancellationToken);

    Task<OutlookScheduledMeeting> CreateTeamsMeetingAsync(
        Guid participantUserId,
        OutlookMeetingInviteRequest request,
        CancellationToken cancellationToken);
}

public sealed class OutlookCalendarUnavailableException(Exception innerException)
    : Exception("The participant's Outlook calendar could not be read or updated.", innerException)
{
}

public sealed class OutlookCalendarConsentRequiredException()
    : Exception("The participant must reconnect Outlook and grant calendar write permission.")
{
}

public sealed class OutlookCalendarBusyException()
    : Exception("The participant's Outlook calendar has a conflicting event.")
{
}

public sealed class OutlookConnectionHandler(JustinaDbContext db, IConfiguration config,
    IDataProtectionProvider protection, IHttpClientFactory clients, TimeProvider clock,
    ILogger<OutlookConnectionHandler>? logger = null) : IOutlookMeetingAvailabilityProvider
{
    private const string Authority = "common";
    private const string ReadScope = "offline_access User.Read Calendars.Read";
    private const string WriteScope = "offline_access User.Read Calendars.ReadWrite";
    private IDataProtector Protector => protection.CreateProtector("Justina.OutlookConnection.v1");
    private string? Setting(string name) => config[$"OutlookConnection:{name}"];
    private bool Configured => Guid.TryParse(Setting("ClientId"), out _)
        && !string.IsNullOrWhiteSpace(Setting("ClientSecret"))
        && Uri.TryCreate(Setting("RedirectUri"), UriKind.Absolute, out var uri) && uri.Scheme == "https";

    public bool IsConfigured => Configured;

    public async Task<IReadOnlySet<Guid>> GetConnectedUserIdsAsync(
        IReadOnlyCollection<Guid> participantUserIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(participantUserIds);
        if (!Configured || participantUserIds.Count == 0) return new HashSet<Guid>();
        var ids = participantUserIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return new HashSet<Guid>();
        var connectedIds = await db.Set<OutlookConnection>().AsNoTracking()
            .Where(item => ids.Contains(item.UserId) && item.ProtectedRefreshToken != null)
            .Select(item => item.UserId)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return connectedIds.ToHashSet();
    }

    public async Task<IResult> StatusAsync(Guid userId, CancellationToken ct)
    {
        var row = await db.Set<OutlookConnection>().AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        return Results.Ok(new { configured = Configured, connected = row?.ProtectedRefreshToken is not null, account = row?.Account });
    }

    public async Task<IResult> ConnectAsync(Guid userId, Guid sessionId, CancellationToken ct)
    {
        if (!Configured) return Failure("A conexão com o Outlook precisa ser configurada pelo administrador.", 503);
        var row = await db.Set<OutlookConnection>().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (row is null) { row = new OutlookConnection { UserId = userId }; db.Add(row); }
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        row.State = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        row.ProtectedVerifier = Protector.Protect(verifier);
        row.SessionId = sessionId;
        row.ExpiresAt = clock.GetUtcNow().AddMinutes(10);
        await db.SaveChangesAsync(ct);
        var url = QueryHelpers.AddQueryString($"https://login.microsoftonline.com/{Authority}/oauth2/v2.0/authorize",
            new Dictionary<string, string?> { ["client_id"] = Setting("ClientId"), ["redirect_uri"] = Setting("RedirectUri"),
                ["response_type"] = "code", ["response_mode"] = "query", ["scope"] = WriteScope, ["state"] = row.State,
                ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
                ["code_challenge_method"] = "S256", ["prompt"] = "select_account" });
        return Results.Ok(new { url });
    }

    public async Task<IResult> CallbackAsync(Guid userId, Guid sessionId, string? state, string? code, CancellationToken ct)
    {
        var row = await db.Set<OutlookConnection>().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (!Configured || row is null || state is null || row.State != state || row.SessionId != sessionId
            || row.ExpiresAt <= clock.GetUtcNow() || row.ProtectedVerifier is null)
            return Results.Redirect("/profile/calendar?result=invalid");
        var verifier = Protector.Unprotect(row.ProtectedVerifier);
        // Consume the challenge atomically, including denied consent and replay attempts.
        var consumed = await db.Set<OutlookConnection>().Where(x => x.UserId == userId && x.State == state)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, (string?)null).SetProperty(x => x.ProtectedVerifier, (string?)null), ct);
        if (consumed != 1 || string.IsNullOrWhiteSpace(code)) return Results.Redirect("/profile/calendar?result=denied");
        db.Entry(row).State = EntityState.Detached;
        try
        {
            var token = await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = verifier }, ct, WriteScope);
            var scopes = token.GetProperty("scope").GetString()?.Split(' ') ?? [];
            if (!scopes.Any(x => x.Equals("Calendars.ReadWrite", StringComparison.OrdinalIgnoreCase)))
                return Results.Redirect("/profile/calendar?result=permission");
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("access_token").GetString());
            using var response = await clients.CreateClient().SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var account = GetText(profile.RootElement, "mail")
                ?? GetText(profile.RootElement, "userPrincipalName")
                ?? "Conta Microsoft";
            var refresh = Protector.Protect(token.GetProperty("refresh_token").GetString()!);
            await db.Set<OutlookConnection>().Where(x => x.UserId == userId).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.ProtectedRefreshToken, refresh).SetProperty(x => x.Account, account), ct);
            return Results.Redirect("/profile/calendar?result=connected");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException)
        { return Results.Redirect("/profile/calendar?result=failed"); }
    }

    public async Task<IResult> DisconnectAsync(Guid userId, CancellationToken ct)
    {
        await db.Set<OutlookConnection>().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    public async Task<IResult> AvailabilityAsync(Guid userId, DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        if (end <= start || end - start > TimeSpan.FromDays(7)) return Failure("Escolha um período de até sete dias.", 400);
        if (!Configured) return Failure("A conexão do Outlook não foi configurada.", 503);
        var row = await db.Set<OutlookConnection>().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (row?.ProtectedRefreshToken is null) return Failure("Vincule sua agenda do Outlook para consultar os horários.", 409);
        try
        {
            var token = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = Protector.Unprotect(row.ProtectedRefreshToken) }, ct, ReadScope);
            if (token.TryGetProperty("refresh_token", out var refresh))
            {
                row.ProtectedRefreshToken = Protector.Protect(refresh.GetString()!);
                await db.SaveChangesAsync(ct);
            }
            var busy = new List<BusyInterval>();
            string? next = QueryHelpers.AddQueryString("https://graph.microsoft.com/v1.0/me/calendar/calendarView", new Dictionary<string, string?> {
                ["startDateTime"] = start.ToUniversalTime().ToString("O"), ["endDateTime"] = end.ToUniversalTime().ToString("O"),
                ["$select"] = "start,end,showAs,isCancelled", ["$top"] = "100" });
            var pages = 0;
            while (next is not null)
            {
                var uri = new Uri(next);
                if (uri.Scheme != "https" || uri.Host != "graph.microsoft.com" || ++pages > 100) throw new HttpRequestException();
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("access_token").GetString());
                request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
                using var response = await clients.CreateClient().SendAsync(request, ct);
                await EnsureProviderSuccessAsync(response, "calendar", ct);
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                foreach (var item in document.RootElement.GetProperty("value").EnumerateArray())
                {
                    if (item.GetProperty("isCancelled").GetBoolean() || item.GetProperty("showAs").GetString() == "free") continue;
                    busy.Add(new(ParseTime(item.GetProperty("start")), ParseTime(item.GetProperty("end"))));
                }
                next = document.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
            }
            return Results.Ok(new { start, end, busy });
        }
        catch (OutlookProviderException e) when ((e.Operation == "calendar" && e.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            || e.Code is "invalid_grant" or "consent_required" or "interaction_required" or "invalid_scope")
        {
            logger?.LogWarning("Outlook availability authorization failed: {Operation}, HTTP {Status}, code {Code}", e.Operation, (int?)e.StatusCode, e.Code);
            return Results.Problem(title: "Autorize novamente a leitura da sua agenda na Microsoft. Sua conexão anterior não permite consultar os horários.",
                statusCode: 409, extensions: new Dictionary<string, object?> { ["reconnectRequired"] = true, ["code"] = "outlook_consent_required" });
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or CryptographicException or FormatException or InvalidOperationException)
        {
            if (e is OutlookProviderException provider)
                logger?.LogWarning("Outlook availability failed: {Operation}, HTTP {Status}, code {Code}", provider.Operation, (int?)provider.StatusCode, provider.Code);
            else logger?.LogWarning("Outlook availability failed: {FailureType}", e.GetType().Name);
            return Failure("Não foi possível consultar a agenda. Tente novamente. Nenhum horário foi considerado livre.", 502);
        }
    }

    public async Task<OutlookMeetingAvailability> CompareOptionsAsync(
        Guid participantUserId,
        IReadOnlyList<OutlookAvailabilityProposal> proposals,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposals);
        if (participantUserId == Guid.Empty || proposals.Count is < 1 or > 12
            || proposals.Any(item => item.OptionId == Guid.Empty || item.EndAt <= item.StartAt)
            || proposals.Select(item => item.OptionId).Distinct().Count() != proposals.Count)
        {
            throw new ArgumentException("Meeting availability requires one to twelve distinct, valid proposals.", nameof(proposals));
        }

        if (!Configured)
        {
            return Unverified(proposals);
        }

        var connection = await db.Set<OutlookConnection>()
            .SingleOrDefaultAsync(item => item.UserId == participantUserId, cancellationToken)
            .ConfigureAwait(false);
        if (connection?.ProtectedRefreshToken is null)
        {
            return Unverified(proposals);
        }

        try
        {
            var token = await TokenAsync(new()
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = Protector.Unprotect(connection.ProtectedRefreshToken)
            }, cancellationToken, ReadScope).ConfigureAwait(false);
            if (token.TryGetProperty("refresh_token", out var refresh))
            {
                connection.ProtectedRefreshToken = Protector.Protect(refresh.GetString()!);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            var accessToken = token.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(accessToken))
                throw new JsonException("Microsoft token response did not include an access token.");

            var options = new List<OutlookAvailabilityOption>(proposals.Count);
            foreach (var proposal in proposals)
            {
                var busy = await IsBusyAsync(accessToken, proposal, cancellationToken).ConfigureAwait(false);
                options.Add(new OutlookAvailabilityOption(proposal.OptionId,
                    busy ? OutlookAvailabilityStatus.Busy : OutlookAvailabilityStatus.Available));
            }

            return new OutlookMeetingAvailability(true, options);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            or CryptographicException or FormatException or InvalidOperationException)
        {
            if (exception is OutlookProviderException provider)
            {
                logger?.LogWarning("Outlook meeting availability failed: {Operation}, HTTP {Status}, code {Code}",
                    provider.Operation, (int?)provider.StatusCode, provider.Code);
            }
            else
            {
                logger?.LogWarning("Outlook meeting availability failed: {FailureType}", exception.GetType().Name);
            }

            throw new OutlookCalendarUnavailableException(exception);
        }
    }

    public async Task<OutlookScheduledMeeting> CreateTeamsMeetingAsync(
        Guid participantUserId,
        OutlookMeetingInviteRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (participantUserId == Guid.Empty || request.AttendanceId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Subject) || request.EndAt <= request.StartAt
            || string.IsNullOrWhiteSpace(request.TimeZoneId) || request.Attendees is null
            || request.Attendees.Count == 0
            || request.Attendees.Any(attendee => string.IsNullOrWhiteSpace(attendee.EmailAddress))
            || request.Attendees.Select(attendee => attendee.EmailAddress.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Attendees.Count)
        {
            throw new ArgumentException("A valid meeting request and at least one unique attendee are required.", nameof(request));
        }

        if (!Configured)
            throw new OutlookCalendarUnavailableException(new InvalidOperationException("Outlook calendar configuration is missing."));

        var connection = await db.Set<OutlookConnection>()
            .SingleOrDefaultAsync(item => item.UserId == participantUserId, cancellationToken)
            .ConfigureAwait(false);
        if (connection?.ProtectedRefreshToken is null)
            throw new OutlookCalendarConsentRequiredException();

        try
        {
            var token = await TokenAsync(new()
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = Protector.Unprotect(connection.ProtectedRefreshToken)
            }, cancellationToken, WriteScope).ConfigureAwait(false);

            if (token.TryGetProperty("refresh_token", out var refresh))
            {
                connection.ProtectedRefreshToken = Protector.Protect(refresh.GetString()!);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            var scopes = token.TryGetProperty("scope", out var scopeValue)
                ? scopeValue.GetString()?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []
                : [];
            if (!scopes.Any(scope => scope.Equals("Calendars.ReadWrite", StringComparison.OrdinalIgnoreCase)))
                throw new OutlookCalendarConsentRequiredException();

            var accessToken = token.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(accessToken))
                throw new JsonException("Microsoft token response did not include an access token.");

            var graph = new GraphCalendarAdapter(clients.CreateClient(), new DelegatedGraphTokenProvider(accessToken));
            var attendees = request.Attendees.Select(attendee => new GraphCalendarAttendeeDraft(
                attendee.EmailAddress.Trim(), attendee.Name?.Trim())).ToArray();
            var marker = $"meeting-request:{request.AttendanceId:N}";
            var matchingEvents = await graph.FindEventsByMarkerAsync("me", marker, cancellationToken).ConfigureAwait(false);
            if (matchingEvents.Count > 1)
                throw new GraphCalendarConsistencyException("Multiple Outlook events have the same Justina meeting marker.");

            GraphCalendarEvent scheduledEvent;
            if (matchingEvents.Count == 1)
            {
                var reconciled = await graph.RescheduleEventAsync("me", matchingEvents[0].Id,
                    request.StartAt, request.EndAt, request.TimeZoneId, attendees, cancellationToken).ConfigureAwait(false);
                if (reconciled.HasConflict)
                    throw new OutlookCalendarBusyException();
                scheduledEvent = reconciled.Event;
            }
            else
            {
                var events = await graph.ListCalendarViewAsync("me", request.StartAt, request.EndAt, cancellationToken)
                    .ConfigureAwait(false);
                if (events.Any(item => IsBlocking(item, request.StartAt, request.EndAt)))
                    throw new OutlookCalendarBusyException();

                var created = await graph.CreateTeamsEventAsync("me", new GraphCalendarEventDraft(
                    request.Subject,
                    request.StartAt,
                    request.EndAt,
                    request.TimeZoneId,
                    attendees,
                    "Reunião agendada pelo Justina."),
                    request.AttendanceId.ToString("N"), marker, cancellationToken).ConfigureAwait(false);
                scheduledEvent = await graph.GetEventAsync("me", created.Id, cancellationToken).ConfigureAwait(false);
            }

            VerifyScheduledEvent(scheduledEvent, request);
            return new OutlookScheduledMeeting(scheduledEvent.Id, scheduledEvent.OnlineMeeting!.JoinUrl!);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OutlookProviderException exception) when (exception.Operation == "token"
            && exception.Code is "invalid_grant" or "consent_required" or "interaction_required" or "invalid_scope")
        {
            logger?.LogWarning("Outlook meeting consent is missing: {Operation}, HTTP {Status}, code {Code}",
                exception.Operation, (int?)exception.StatusCode, exception.Code);
            throw new OutlookCalendarConsentRequiredException();
        }
        catch (GraphCalendarApiException exception) when (exception.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            logger?.LogWarning("Outlook meeting authorization failed: {Operation}, HTTP {Status}, code {Code}",
                exception.Operation, (int?)exception.StatusCode, exception.GraphErrorCode);
            throw new OutlookCalendarConsentRequiredException();
        }
        catch (HttpRequestException exception) when (exception.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            logger?.LogWarning("Outlook meeting authorization failed: HTTP {Status}", (int?)exception.StatusCode);
            throw new OutlookCalendarConsentRequiredException();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            or CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            if (exception is GraphCalendarApiException graph)
                logger?.LogWarning("Outlook meeting creation failed: {Operation}, HTTP {Status}, code {Code}",
                    graph.Operation, (int?)graph.StatusCode, graph.GraphErrorCode);
            else if (exception is OutlookProviderException provider)
                logger?.LogWarning("Outlook meeting creation failed: {Operation}, HTTP {Status}, code {Code}",
                    provider.Operation, (int?)provider.StatusCode, provider.Code);
            else if (exception is HttpRequestException http)
                logger?.LogWarning("Outlook meeting creation failed: {FailureType}, HTTP {Status}",
                    exception.GetType().Name, (int?)http.StatusCode);
            else
                logger?.LogWarning("Outlook meeting creation failed: {FailureType}", exception.GetType().Name);

            throw new OutlookCalendarUnavailableException(exception);
        }
    }

    private async Task<bool> IsBusyAsync(string accessToken, OutlookAvailabilityProposal proposal, CancellationToken cancellationToken)
    {
        string? next = QueryHelpers.AddQueryString("https://graph.microsoft.com/v1.0/me/calendar/calendarView",
            new Dictionary<string, string?>
            {
                ["startDateTime"] = proposal.StartAt.ToUniversalTime().ToString("O"),
                ["endDateTime"] = proposal.EndAt.ToUniversalTime().ToString("O"),
                ["$select"] = "start,end,showAs,isCancelled",
                ["$top"] = "100"
            });
        var pages = 0;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (next is not null)
        {
            var uri = new Uri(next);
            if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != "graph.microsoft.com"
                || ++pages > 100 || !visited.Add(uri.AbsoluteUri))
            {
                throw new HttpRequestException("Microsoft Graph returned an invalid calendar page.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
            using var response = await clients.CreateClient().SendAsync(request, cancellationToken).ConfigureAwait(false);
            await EnsureProviderSuccessAsync(response, "calendar", cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            foreach (var item in document.RootElement.GetProperty("value").EnumerateArray())
            {
                var isCancelled = item.TryGetProperty("isCancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True;
                var showAs = GetText(item, "showAs");
                if (isCancelled || string.Equals(showAs, "free", StringComparison.OrdinalIgnoreCase)) continue;

                var busyStart = ParseTime(item.GetProperty("start"));
                var busyEnd = ParseTime(item.GetProperty("end"));
                if (busyStart < proposal.EndAt && proposal.StartAt < busyEnd) return true;
            }

            next = document.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
        }

        return false;
    }

    private static OutlookMeetingAvailability Unverified(IReadOnlyList<OutlookAvailabilityProposal> proposals) =>
        new(false, proposals.Select(item => new OutlookAvailabilityOption(item.OptionId, OutlookAvailabilityStatus.Unverified)).ToArray());

    private static DateTimeOffset ParseTime(JsonElement element) => DateTimeOffset.Parse(
        element.GetProperty("dateTime").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
    private static string? GetText(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    private async Task<JsonElement> TokenAsync(Dictionary<string, string> body, CancellationToken ct, string scope)
    {
        body["client_id"] = Setting("ClientId")!; body["client_secret"] = Setting("ClientSecret")!;
        body["redirect_uri"] = Setting("RedirectUri")!; body["scope"] = scope;
        using var content = new FormUrlEncodedContent(body);
        using var response = await clients.CreateClient().PostAsync($"https://login.microsoftonline.com/{Authority}/oauth2/v2.0/token", content, ct);
        await EnsureProviderSuccessAsync(response, "token", ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.Clone();
    }
    private static IResult Failure(string title, int status) => Results.Problem(title: title, statusCode: status);
    private static async Task EnsureProviderSuccessAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var code = "unknown";
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (body.RootElement.TryGetProperty("error", out var error))
            {
                var value = error.ValueKind == JsonValueKind.String ? error.GetString()
                    : error.ValueKind == JsonValueKind.Object ? GetText(error, "code") : null;
                if (value is { Length: > 0 and <= 100 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) code = value;
            }
        }
        catch (JsonException) { }
        throw new OutlookProviderException(operation, response.StatusCode, code);
    }
    private sealed class OutlookProviderException(string operation, System.Net.HttpStatusCode status, string code)
        : HttpRequestException("Microsoft calendar request failed.", null, status)
    {
        public string Operation { get; } = operation;
        public string Code { get; } = code;
    }

    private static bool IsBlocking(GraphCalendarEvent item, DateTimeOffset startAt, DateTimeOffset endAt)
    {
        if (item.IsCancelled || string.Equals(item.ShowAs, "free", StringComparison.OrdinalIgnoreCase)) return false;
        var start = ParseGraphEventTime(item.Start);
        var end = ParseGraphEventTime(item.End);
        return start.HasValue && end.HasValue && start.Value < endAt.ToUniversalTime() && startAt.ToUniversalTime() < end.Value;
    }

    private static void VerifyScheduledEvent(GraphCalendarEvent item, OutlookMeetingInviteRequest request)
    {
        var start = ParseGraphEventTime(item.Start);
        var end = ParseGraphEventTime(item.End);
        var actualAttendees = item.Attendees?.Select(attendee => attendee.EmailAddress?.Address?.Trim())
            .Where(address => !string.IsNullOrWhiteSpace(address)).Select(address => address!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expectedAttendees = request.Attendees.Select(attendee => attendee.EmailAddress.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(item.Id)
            || start != request.StartAt.ToUniversalTime()
            || end != request.EndAt.ToUniversalTime()
            || !actualAttendees.SetEquals(expectedAttendees)
            || item.IsOnlineMeeting != true
            || !string.Equals(item.OnlineMeetingProvider, "teamsForBusiness", StringComparison.Ordinal)
            || !Uri.TryCreate(item.OnlineMeeting?.JoinUrl, UriKind.Absolute, out var joinUrl)
            || joinUrl.Scheme != Uri.UriSchemeHttps)
        {
            throw new GraphCalendarConsistencyException("The created Outlook event did not verify its interval, invitees, or Teams join link.");
        }
    }

    private static DateTimeOffset? ParseGraphEventTime(GraphDateTimeTimeZone? value) =>
        DateTimeOffset.TryParse(value?.DateTime, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed.ToUniversalTime()
            : null;

    private sealed class DelegatedGraphTokenProvider(string accessToken) : IGraphAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(accessToken);
    }

    private sealed record BusyInterval(DateTimeOffset Start, DateTimeOffset End);
}

public static class OutlookConnectionEndpoints
{
    public static void MapOutlookConnections(this IEndpointRouteBuilder endpoints)
    {
        // Calendar consent is per internal user; do not require the Dashboard administrator role here.
        var group = endpoints.MapGroup("/api/v1/me/outlook").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal
                || http.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session
                || session.Session.Audience != IdentityAudiences.Internal || session.Session.PartnerId is not null)
                return Results.Forbid();
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            return await next(context);
        });
        group.MapGet("", (HttpContext c, OutlookConnectionHandler h, CancellationToken ct) => h.StatusAsync(Session(c).User.AdminUserId, ct));
        group.MapPost("/connect", (HttpContext c, OutlookConnectionHandler h, CancellationToken ct) => h.ConnectAsync(Session(c).User.AdminUserId, Session(c).Session.Id, ct))
            .AddEndpointFilter<CsrfEndpointFilter>();
        group.MapGet("/callback", (HttpContext c, OutlookConnectionHandler h, string? state, string? code, CancellationToken ct) =>
            h.CallbackAsync(Session(c).User.AdminUserId, Session(c).Session.Id, state, code, ct));
        group.MapDelete("", (HttpContext c, OutlookConnectionHandler h, CancellationToken ct) => h.DisconnectAsync(Session(c).User.AdminUserId, ct))
            .AddEndpointFilter<CsrfEndpointFilter>();
        group.MapGet("/availability", (HttpContext c, OutlookConnectionHandler h, DateTimeOffset start, DateTimeOffset end, CancellationToken ct) =>
            h.AvailabilityAsync(Session(c).User.AdminUserId, start, end, ct));
    }
    private static ValidatedSession Session(HttpContext c) => (ValidatedSession)c.Items[SessionValidator.ValidatedSessionItemKey]!;
}
