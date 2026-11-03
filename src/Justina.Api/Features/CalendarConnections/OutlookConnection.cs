using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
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

public sealed class OutlookConnectionHandler(JustinaDbContext db, IConfiguration config,
    IDataProtectionProvider protection, IHttpClientFactory clients, TimeProvider clock,
    ILogger<OutlookConnectionHandler>? logger = null)
{
    private const string Authority = "common";
    private const string Scope = "offline_access User.Read Calendars.Read";
    private IDataProtector Protector => protection.CreateProtector("Justina.OutlookConnection.v1");
    private string? Setting(string name) => config[$"OutlookConnection:{name}"];
    private bool Configured => Guid.TryParse(Setting("ClientId"), out _)
        && !string.IsNullOrWhiteSpace(Setting("ClientSecret"))
        && Uri.TryCreate(Setting("RedirectUri"), UriKind.Absolute, out var uri) && uri.Scheme == "https";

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
                ["response_type"] = "code", ["response_mode"] = "query", ["scope"] = Scope, ["state"] = row.State,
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
            var token = await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = verifier }, ct);
            var scopes = token.GetProperty("scope").GetString()?.Split(' ') ?? [];
            if (!scopes.Any(x => x.Equals("Calendars.Read", StringComparison.OrdinalIgnoreCase)))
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
            var token = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = Protector.Unprotect(row.ProtectedRefreshToken) }, ct);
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

    private static DateTimeOffset ParseTime(JsonElement element) => DateTimeOffset.Parse(
        element.GetProperty("dateTime").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
    private static string? GetText(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    private async Task<JsonElement> TokenAsync(Dictionary<string, string> body, CancellationToken ct)
    {
        body["client_id"] = Setting("ClientId")!; body["client_secret"] = Setting("ClientSecret")!;
        body["redirect_uri"] = Setting("RedirectUri")!; body["scope"] = Scope;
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
