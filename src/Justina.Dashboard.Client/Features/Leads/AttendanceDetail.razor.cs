using Microsoft.AspNetCore.Components;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class AttendanceDetail : ComponentBase
{
    [Parameter] public Guid AttendanceId { get; set; }
    [Inject] private HttpClient Http { get; set; } = default!;

    private InternalLeadApiClient _api = default!;
    private AttendanceDetailResponse? _attendance;
    private IReadOnlyList<AttendanceDocument>? _documents;
    private string? _loadError;
    private string? _documentsError;
    private bool _isLoading = true;
    private bool _documentsLoading;

    protected override async Task OnParametersSetAsync()
    {
        _api = new InternalLeadApiClient(Http);
        await LoadAttendanceAsync();
    }

    private Task ReloadAsync() => LoadAttendanceAsync();

    private async Task LoadAttendanceAsync()
    {
        _isLoading = true;
        _loadError = null;
        _attendance = null;
        try
        {
            var response = await _api.GetAttendanceAsync(AttendanceId, CancellationToken.None);
            if (!response.IsSuccess || response.Value is null)
            {
                _loadError = response.UserMessage;
                return;
            }

            _attendance = response.Value;
            await LoadDocumentsAsync();
        }
        catch (HttpRequestException)
        {
            _loadError = "Não foi possível consultar o atendimento. Verifique a conexão e tente novamente.";
        }
        catch (TaskCanceledException)
        {
            _loadError = "A consulta do atendimento demorou mais que o esperado. Tente novamente.";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task LoadDocumentsAsync()
    {
        _documentsLoading = true;
        _documentsError = null;
        try
        {
            var response = await _api.GetDocumentsAsync(AttendanceId, CancellationToken.None);
            if (!response.IsSuccess || response.Value is null)
            {
                _documents = null;
                _documentsError = response.UserMessage;
                return;
            }

            _documents = response.Value;
        }
        catch (HttpRequestException)
        {
            _documents = null;
            _documentsError = "Não foi possível consultar os arquivos deste atendimento.";
        }
        catch (TaskCanceledException)
        {
            _documents = null;
            _documentsError = "A consulta dos arquivos demorou mais que o esperado.";
        }
        finally
        {
            _documentsLoading = false;
        }
    }

    private string DocumentContentUrl(Guid documentId) =>
        $"/api/v1/attendances/{AttendanceId:D}/documents/{documentId:D}/content";

    private static string FormatFileSize(long size) => size < 1024 * 1024
        ? $"{size / 1024d:N0} KB"
        : $"{size / 1024d / 1024d:N1} MB";
}
