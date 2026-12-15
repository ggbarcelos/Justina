using System.Text.Json;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class ContractExtractionPage
{
    private static readonly Dictionary<string, string> Questions = new()
    {
        ["extension"] = "Alongamento do prazo de pagamento",
        ["reduction"] = "Redução dos juros remuneratórios ou moratórios",
        ["risk"] = "Risco de perda de bens",
        ["defense"] = "Defesa judicial do patrimônio em caso de incapacidade de pagamento e cobrança"
    };

    private sealed class AnswerItem
    {
        public string Answer { get; set; } = "pending";
        public string Reason { get; set; } = "";
    }

    private static Dictionary<string, AnswerItem> EmptyOpinion() => Questions.Keys.ToDictionary(key => key, _ => new AnswerItem());
    private Dictionary<string, AnswerItem> _opinion = EmptyOpinion();
    private bool _opinionBusy;
    private string? _opinionMessage;
    private bool Approved => _corrections.ContainsKey("opinion_approved");

    private async Task UpdateOpinionAsync(bool generate = false, bool approve = false)
    {
        if (_opinionBusy || Approved || _request is null || _document is not { } document ||
            _extraction is not { Review: { Completed: true } review } extraction) return;
        var token = _request.Token;
        _opinionBusy = true;
        _opinionMessage = generate ? "Gerando parecer com IA…" : "Salvando parecer…";
        try
        {
            if (generate)
            {
                var response = await _api.SuggestContractReviewFieldAsync(AttendanceId, document.DocumentId,
                    new(Guid.NewGuid(), review.Revision, "opinion_draft", []), token);
                if (token.IsCancellationRequested) return;
                if (response.Value?.Suggestion is not { } suggestion ||
                    JsonSerializer.Deserialize<Dictionary<string, AnswerItem>>(suggestion.Value) is not { } draft)
                {
                    _opinionMessage = response.ErrorCode == "opinion_not_configured"
                        ? "Configure a ação parecer-comercial no OpenRouter ou preencha o parecer manualmente."
                        : "IA indisponível. Tente novamente ou preencha o parecer manualmente.";
                    return;
                }
                _opinion = draft;
            }

            var result = await _api.SaveContractReviewFieldAsync(AttendanceId, document.DocumentId,
                new(review.Revision, approve ? "opinion_approved" : "opinion_draft", JsonSerializer.Serialize(_opinion), null), token);
            if (token.IsCancellationRequested) return;
            if (!result.IsSuccess || result.Value is null)
            {
                _opinionMessage = "Parecer não salvo. Confira as respostas e atualize a página se outra pessoa editou a revisão.";
                return;
            }
            _extraction = extraction with { Review = result.Value };
            ReadCorrections(result.Value);
            _opinionMessage = approve ? "Parecer publicado." : generate ? "Rascunho da IA salvo. Confira as respostas." : "Rascunho salvo.";
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested) _opinionMessage = "Não foi possível confirmar o parecer. Atualize a página.";
        }
        finally
        {
            if (!token.IsCancellationRequested) _opinionBusy = false;
        }
    }
}
