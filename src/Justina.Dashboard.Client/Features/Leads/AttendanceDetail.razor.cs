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
    private string? _followUpMessage;
    private string? _followUpError;
    private string _temperature = "unclassified";
    private string _nextAction = "none";
    private DateTime _nextActionLocal = DateTime.Now.AddHours(1);
    private bool _isLoading = true;
    private bool _documentsLoading;
    private bool _isSavingFollowUp;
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
            _temperature = _attendance.Temperature;
            _nextAction = _attendance.NextAction == "schedule_meeting" ? "none" : _attendance.NextAction;
            _nextActionLocal = _attendance.NextActionAt?.ToLocalTime().DateTime ?? DateTime.Now.AddHours(1);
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

    private async Task SaveFollowUpAsync()
    {
        if (_attendance is null || _isSavingFollowUp)
        {
            return;
        }

        _followUpMessage = null;
        _followUpError = null;
        DateTimeOffset? nextActionAt = null;
        if (_nextAction != "none")
        {
            if (_nextActionLocal == default)
            {
                _followUpError = "Informe a data e o horário da próxima ação.";
                return;
            }

            nextActionAt = new DateTimeOffset(_nextActionLocal);
        }

        _isSavingFollowUp = true;
        try
        {
            var response = await _api.UpdateCommercialFollowUpAsync(
                AttendanceId,
                new CommercialFollowUpRequest(_temperature, _nextAction, nextActionAt, _attendance.Version),
                CancellationToken.None);
            if (!response.IsSuccess || response.Value is null)
            {
                _followUpError = response.UserMessage;
                return;
            }

            _attendance = _attendance with
            {
                Temperature = response.Value.Temperature,
                NextAction = response.Value.NextAction,
                NextActionAt = response.Value.NextActionAt,
                Version = response.Value.Version
            };
            _followUpMessage = "Acompanhamento salvo no histórico do atendimento.";
            await LoadAttendanceAsync();
        }
        catch (HttpRequestException)
        {
            _followUpError = "Não foi possível salvar o acompanhamento. Atualize o atendimento antes de tentar novamente.";
        }
        catch (TaskCanceledException)
        {
            _followUpError = "A resposta demorou mais que o esperado. Atualize o atendimento para confirmar a gravação.";
        }
        finally
        {
            _isSavingFollowUp = false;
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
