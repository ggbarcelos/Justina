using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using System.Net.Http.Json;
using Justina.Ui.Shared.Leads;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class LeadQueue : ComponentBase, IAsyncDisposable
{
    [Inject] private HttpClient Http { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    private const int PageSize = 25;
    private InternalLeadApiClient _api = default!;
    private AttendanceQueueResponse? _queue;
    private bool _showFilters;
    private Guid? _deleteLead;
    private bool _deleting;
    private string? _deleteError;

    private async Task DeleteLeadAsync(AttendanceQueueItem item)
    {
        if (_deleting || _deleteLead != item.Id) return;
        _deleting = true;
        _deleteError = null;
        try
        {
            var response = await _api.DeleteLeadAsync(item.Id, item.Version, _hubLifetime.Token);
            if (!response.IsSuccess)
            {
                _deleteError = response.UserMessage;
                return;
            }
            _deleteLead = null;
            await LoadQueueAsync(_queue?.Items.Count == 1 ? Math.Max(1, _queue.Page - 1) : _queue?.Page ?? 1);
        }
        catch (HttpRequestException)
        {
            _deleteError = "Não foi possível excluir o lead. Tente novamente.";
        }
        catch (TaskCanceledException)
        {
            _deleteError = "A solicitação de exclusão foi interrompida. Atualize o quadro.";
        }
        finally { _deleting = false; }
    }

    private string _stageFilter = string.Empty;
    private string _statusFilter = string.Empty;
    private string _temperatureFilter = string.Empty;
    private string? _loadError;
    private bool _isLoading = true;
    private long _queueGeneration;
    private HubConnection? _hubConnection;
    private readonly CancellationTokenSource _hubLifetime = new();
    private Task? _hubConnectTask;
    private Task? _diagnosisRefreshTask;

    private int PageCount => _queue is null ? 1 : Math.Max(1, (int)Math.Ceiling(_queue.TotalCount / (double)PageSize));

    protected override async Task OnInitializedAsync()
    {
        _api = new InternalLeadApiClient(Http);
        await LoadQueueAsync(page: 1);
        _hubConnectTask = ConnectRealtimeAsync(_hubLifetime.Token);
        _diagnosisRefreshTask = RefreshProcessingLeadsAsync(_hubLifetime.Token);
    }

    private Task ReloadAsync() => LoadQueueAsync(_queue?.Page ?? 1);

    private Task ApplyFiltersAsync() => LoadQueueAsync(page: 1);

    private async Task ClearFiltersAsync()
    {
        _stageFilter = string.Empty;
        _statusFilter = string.Empty;
        _temperatureFilter = string.Empty;
        await LoadQueueAsync(page: 1);
    }

    private Task PreviousPageAsync() => LoadQueueAsync(Math.Max(1, (_queue?.Page ?? 1) - 1));

    private Task NextPageAsync() => LoadQueueAsync(Math.Min(PageCount, (_queue?.Page ?? 1) + 1));

    private async Task RefreshProcessingLeadsAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            if (!_isLoading && _queue?.Items.Any(item => DiagnosisBoard.LaneFor(item.DiagnosisStatus) == "pending") == true)
                await InvokeAsync(async () =>
                {
                    await LoadQueueAsync(_queue!.Page, showLoading: false);
                    StateHasChanged();
                });
        }
    }

    private async Task LoadQueueAsync(int page, bool showLoading = true)
    {
        var generation = ++_queueGeneration;
        _isLoading = showLoading;
        _loadError = null;
        try
        {
            var response = await _api.GetQueueAsync(_stageFilter, _statusFilter, _temperatureFilter, page, PageSize, CancellationToken.None);
            if (generation != _queueGeneration) return;
            if (!response.IsSuccess || response.Value is null)
            {
                _queue = null;
                _loadError = response.UserMessage;
                return;
            }

            _queue = response.Value;
        }
        catch (HttpRequestException)
        {
            if (generation != _queueGeneration) return;
            _queue = null;
            _loadError = "Não foi possível consultar a fila. Verifique a conexão e tente novamente.";
        }
        catch (TaskCanceledException)
        {
            if (generation != _queueGeneration) return;
            _queue = null;
            _loadError = "A consulta da fila demorou mais que o esperado. Tente novamente.";
        }
        finally
        {
            if (generation == _queueGeneration) _isLoading = false;
        }
    }

    private async Task ConnectRealtimeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HubConnection? connection = null;
            try
            {
                connection = await CreateRealtimeConnectionAsync(cancellationToken);
                _hubConnection = connection;
                await connection.StartAsync(cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                if (connection is not null) await connection.DisposeAsync();
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
        }
    }

    private async Task<HubConnection> CreateRealtimeConnectionAsync(CancellationToken cancellationToken)
    {
        using var csrfResponse = await Http.GetAsync("api/v1/auth/csrf", cancellationToken);
        csrfResponse.EnsureSuccessStatusCode();
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<RealtimeCsrfResponse>(cancellationToken);
        if (string.IsNullOrWhiteSpace(csrf?.Token)) throw new InvalidOperationException("The CRM realtime CSRF token is unavailable.");
        var connection = new HubConnectionBuilder()
            .WithUrl(Navigation.ToAbsoluteUri("/api/v1/hubs/lead-crm"), options =>
            {
                options.Headers.Add("X-CSRF-Token", csrf.Token);
                options.Headers.Add("X-Justina-Client-Version", typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            })
            .WithAutomaticReconnect()
            .Build();
        connection.On("crmChanged", () => InvokeAsync(async () =>
        {
            await LoadQueueAsync(_queue?.Page ?? 1);
            StateHasChanged();
        }));
        connection.Reconnected += _ => InvokeAsync(async () =>
        {
            await LoadQueueAsync(_queue?.Page ?? 1);
            StateHasChanged();
        });
        connection.Closed += _ => ReconnectRealtimeAsync(connection, cancellationToken);
        return connection;
    }

    private async Task ReconnectRealtimeAsync(HubConnection connection, CancellationToken cancellationToken)
    {
        if (_hubConnection == connection) _hubConnection = null;
        await connection.DisposeAsync();
        while (!cancellationToken.IsCancellationRequested)
        {
            HubConnection? replacement = null;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                replacement = await CreateRealtimeConnectionAsync(cancellationToken);
                _hubConnection = replacement;
                await replacement.StartAsync(cancellationToken);
                await LoadQueueAsync(_queue?.Page ?? 1);
                StateHasChanged();
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (replacement is not null) await replacement.DisposeAsync();
                return;
            }
            catch (Exception)
            {
                if (replacement is not null) await replacement.DisposeAsync();
                if (_hubConnection == replacement) _hubConnection = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _hubLifetime.CancelAsync();
        if (_hubConnectTask is not null)
        {
            try { await _hubConnectTask; }
            catch (OperationCanceledException) { }
        }
        if (_diagnosisRefreshTask is not null)
        {
            try { await _diagnosisRefreshTask; }
            catch (OperationCanceledException) { }
        }
        if (_hubConnection is not null)
        {
            await _hubConnection.DisposeAsync();
        }
        _hubLifetime.Dispose();
    }

    private sealed record RealtimeCsrfResponse(string Token);
}
