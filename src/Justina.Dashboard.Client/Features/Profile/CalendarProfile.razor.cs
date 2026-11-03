using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Profile;

public partial class CalendarProfile
{
    private ConnectionStatus? _status;
    private bool _loading = true, _busy;
    private string? _error;
    private string? _success;
    private DateTime _date = DateTime.Today;
    private DateTime _checkedAt;
    private List<Slot>? _slots;
    private const string Api = "/api/v1/me/outlook";
    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();
        var query = new Uri(Navigation.Uri).Query;
        if (query.Contains("result=connected", StringComparison.Ordinal) && _status?.Connected == true)
        {
            _error = null;
            _success = "Sua agenda foi conectada com sucesso.";
        }
        else if (query.Contains("result=", StringComparison.Ordinal)) _error = "A vinculação não foi concluída. Tente novamente e autorize a leitura da agenda na Microsoft.";
    }
    private async Task LoadAsync()
    {
        try { _status = await Http.GetFromJsonAsync<ConnectionStatus>(Api); }
        catch (HttpRequestException) { _error = "Não foi possível carregar sua conexão. Atualize a página para tentar novamente."; }
        finally { _loading = false; }
    }
    private async Task RetryAsync() { _error = null; _loading = true; await LoadAsync(); }
    private async Task<HttpResponseMessage> CommandAsync(HttpMethod method, string path)
    {
        var csrf = await Http.GetFromJsonAsync<Csrf>("/api/v1/auth/csrf");
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf?.Token);
        return await Http.SendAsync(request);
    }
    private async Task ConnectAsync()
    {
        _busy = true; _error = null; _success = null;
        try
        {
            using var response = await CommandAsync(HttpMethod.Post, Api + "/connect");
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<ConnectResult>();
            if (result is not null && Uri.TryCreate(result.Url, UriKind.Absolute, out var uri) && uri.Host == "login.microsoftonline.com" && uri.Scheme == "https")
                Navigation.NavigateTo(result.Url, forceLoad: true);
            else _error = "Não foi possível iniciar a autorização Microsoft.";
        }
        catch (HttpRequestException) { _error = "Não foi possível iniciar a conexão. Tente novamente."; }
        finally { _busy = false; }
    }
    private async Task DisconnectAsync()
    {
        _busy = true; _error = null; _success = null;
        try { using var response = await CommandAsync(HttpMethod.Delete, Api); response.EnsureSuccessStatusCode(); _slots = null; await LoadAsync(); if (_error is null) _success = "Sua agenda foi desvinculada."; }
        catch (HttpRequestException) { _error = "Não foi possível desvincular a agenda. Tente novamente."; }
        finally { _busy = false; }
    }
    private async Task LoadAvailabilityAsync()
    {
        _busy = true; _error = null; _slots = null;
        try
        {
            var start = new DateTimeOffset(DateTime.SpecifyKind(_date.Date, DateTimeKind.Local));
            var end = start.AddDays(1);
            var result = await Http.GetFromJsonAsync<Availability>($"{Api}/availability?start={Uri.EscapeDataString(start.ToString("O"))}&end={Uri.EscapeDataString(end.ToString("O"))}");
            if (result is null) throw new HttpRequestException();
            _slots = [];
            for (var time = start.AddHours(8); time < start.AddHours(18); time = time.AddMinutes(30))
                _slots.Add(new(time, time.AddMinutes(30), !result.Busy.Any(b => b.Start < time.AddMinutes(30) && time < b.End)));
            _checkedAt = DateTime.Now;
        }
        catch (HttpRequestException) { _error = "Não foi possível consultar a agenda. Nenhum horário foi considerado livre. Tente novamente ou reconecte o Outlook."; }
        finally { _busy = false; }
    }
    private sealed record ConnectionStatus(bool Configured, bool Connected, string? Account);
    private sealed record ConnectResult(string Url);
    private sealed record Csrf(string Token);
    private sealed record BusyInterval(DateTimeOffset Start, DateTimeOffset End);
    private sealed record Availability(IReadOnlyList<BusyInterval> Busy);
    private sealed record Slot(DateTimeOffset Start, DateTimeOffset End, bool Free);
}
