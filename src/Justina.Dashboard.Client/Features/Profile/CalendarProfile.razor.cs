using System.Net.Http.Json;
using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Profile;

public partial class CalendarProfile : IAsyncDisposable
{
    private ConnectionStatus? _status;
    private bool _loading = true, _busy;
    private string? _error;
    private string? _success;
    private DateTime _date = DateTime.Today;
    private string _dateInput = DateTime.Today.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("pt-BR"));
    private string? _dateError;
    private DateTime _checkedAt;
    private List<Slot>? _slots;
    private bool _availabilityBusy, _reconnectRequired;
    private CancellationTokenSource? _availabilityCancellation;
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private static readonly CultureInfo CalendarCulture = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] WeekDays = ["seg", "ter", "qua", "qui", "sex", "sáb", "dom"];
    private string MonthLabel => _month.ToString("MMMM 'de' yyyy", CalendarCulture);
    private string SelectedDateLabel => _date.ToString("dddd, d 'de' MMMM", CalendarCulture);
    private IReadOnlyList<DateTime> MonthDays
    {
        get
        {
            var first = _month.AddDays(-(((int)_month.DayOfWeek + 6) % 7));
            return Enumerable.Range(0, 42).Select(offset => first.AddDays(offset)).ToArray();
        }
    }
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
        if (_status?.Connected == true) await LoadAvailabilityAsync();
        if (_error is not null) _success = null;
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
        try { _availabilityCancellation?.Cancel(); using var response = await CommandAsync(HttpMethod.Delete, Api); response.EnsureSuccessStatusCode(); _slots = null; _reconnectRequired = false; await LoadAsync(); if (_error is null) _success = "Sua agenda foi desvinculada."; }
        catch (HttpRequestException) { _error = "Não foi possível desvincular a agenda. Tente novamente."; }
        finally { _busy = false; }
    }
    private async Task LoadAvailabilityAsync()
    {
        _availabilityCancellation?.Cancel();
        _availabilityCancellation?.Dispose();
        var cancellation = _availabilityCancellation = new CancellationTokenSource();
        _availabilityBusy = true; _error = null; _slots = null;
        try
        {
            var start = new DateTimeOffset(DateTime.SpecifyKind(_date.Date, DateTimeKind.Local));
            var end = start.AddDays(1);
            using var response = await Http.GetAsync($"{Api}/availability?start={Uri.EscapeDataString(start.ToString("O"))}&end={Uri.EscapeDataString(end.ToString("O"))}", cancellation.Token);
            if (!response.IsSuccessStatusCode)
            {
                var problem = await response.Content.ReadFromJsonAsync<CalendarProblem>(cancellation.Token);
                _reconnectRequired = problem?.ReconnectRequired == true;
                _error = _reconnectRequired
                    ? "A Microsoft precisa de uma nova autorização de leitura. Clique em Autorizar leitura da agenda para continuar. Nenhum horário foi considerado livre."
                    : "Não foi possível consultar a agenda. Nenhum horário foi considerado livre. Tente novamente.";
                return;
            }
            var result = await response.Content.ReadFromJsonAsync<Availability>(cancellation.Token);
            if (result is null) throw new HttpRequestException();
            cancellation.Token.ThrowIfCancellationRequested();
            _reconnectRequired = false;
            _slots = [];
            for (var time = start.AddHours(8); time < start.AddHours(18); time = time.AddMinutes(30))
                _slots.Add(new(time, time.AddMinutes(30), !result.Busy.Any(b => b.Start < time.AddMinutes(30) && time < b.End)));
            _checkedAt = DateTime.Now;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (HttpRequestException) { _error = "Não foi possível consultar a agenda. Nenhum horário foi considerado livre. Tente novamente ou reconecte o Outlook."; }
        catch (System.Text.Json.JsonException) { _error = "A resposta da agenda não pôde ser lida. Nenhum horário foi considerado livre. Tente novamente."; }
        finally { if (_availabilityCancellation == cancellation) _availabilityBusy = false; }
    }
    private void ChangeMonth(int offset) => _month = _month.AddMonths(offset);
    private async Task SelectDateAsync(DateTime date)
    {
        _date = date.Date;
        _dateInput = _date.ToString("dd/MM/yyyy", CalendarCulture);
        _dateError = null;
        _month = new DateTime(date.Year, date.Month, 1);
        await LoadAvailabilityAsync();
    }
    private async Task DateInputChangedAsync(ChangeEventArgs args)
    {
        var input = args.Value?.ToString()?.Trim() ?? string.Empty;
        _dateInput = input;
        _dateError = null;

        if (!DateTime.TryParseExact(input, "dd/MM/yyyy", CalendarCulture, DateTimeStyles.None, out var date))
        {
            _dateError = "Informe uma data válida no formato dd/mm/aaaa.";
            return;
        }

        _dateInput = date.ToString("dd/MM/yyyy", CalendarCulture);
        await SelectDateAsync(date);
    }
    public ValueTask DisposeAsync()
    {
        _availabilityCancellation?.Cancel();
        _availabilityCancellation?.Dispose();
        return ValueTask.CompletedTask;
    }
    private sealed record ConnectionStatus(bool Configured, bool Connected, string? Account);
    private sealed record ConnectResult(string Url);
    private sealed record Csrf(string Token);
    private sealed record BusyInterval(DateTimeOffset Start, DateTimeOffset End);
    private sealed record Availability(IReadOnlyList<BusyInterval> Busy);
    private sealed record CalendarProblem(bool ReconnectRequired);
    private sealed record Slot(DateTimeOffset Start, DateTimeOffset End, bool Free);
}
