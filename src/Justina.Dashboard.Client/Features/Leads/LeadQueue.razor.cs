using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class LeadQueue : ComponentBase
{
    [Inject] private HttpClient Http { get; set; } = default!;

    private const int PageSize = 25;
    private InternalLeadApiClient _api = default!;
    private AttendanceQueueResponse? _queue;
    private string _stageFilter = string.Empty;
    private string _statusFilter = string.Empty;
    private string _temperatureFilter = string.Empty;
    private string? _loadError;
    private bool _isLoading = true;

    private int PageCount => _queue is null ? 1 : Math.Max(1, (int)Math.Ceiling(_queue.TotalCount / (double)PageSize));

    protected override async Task OnInitializedAsync()
    {
        _api = new InternalLeadApiClient(Http);
        await LoadQueueAsync(page: 1);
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

    private async Task LoadQueueAsync(int page)
    {
        _isLoading = true;
        _loadError = null;
        try
        {
            var response = await _api.GetQueueAsync(_stageFilter, _statusFilter, _temperatureFilter, page, PageSize, CancellationToken.None);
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
            _queue = null;
            _loadError = "Não foi possível consultar a fila. Verifique a conexão e tente novamente.";
        }
        catch (TaskCanceledException)
        {
            _queue = null;
            _loadError = "A consulta da fila demorou mais que o esperado. Tente novamente.";
        }
        finally
        {
            _isLoading = false;
        }
    }
}
