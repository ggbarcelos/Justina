using System.Text.Json;

namespace Justina.Dashboard.Client.Features.Leads;

public partial class ContractExtractionPage
{
    private static readonly Dictionary<string, string> Questions = new()
    {
        ["extension"] = "Contrato bancário com possibilidade de alongamento do prazo de pagamento",
        ["reduction"] = "Contrato bancário com possibilidade de redução da taxa de juros remuneratórios ou moratórios",
        ["high_risk"] = "Contrato bancário com risco alto de perda de bens",
        ["medium_risk"] = "Contrato bancário com risco médio de perda de bens",
        ["defense"] = "Possibilidade de defesa judicial do patrimônio do contratante em cenário de incapacidade de pagamento e cobrança dos contratos bancários"
    };

    private sealed class AnswerItem
    {
        public string Answer { get; set; } = "pending";
        public string Reason { get; set; } = "";
    }

    private static Dictionary<string, AnswerItem> EmptyOpinion() => Questions.Keys.ToDictionary(key => key, _ => new AnswerItem());
    private Dictionary<string, AnswerItem> _opinion = EmptyOpinion();
    private static Dictionary<string, AnswerItem> ReadOpinion(string json)
    {
        var items = JsonSerializer.Deserialize<Dictionary<string, AnswerItem>>(json) ?? EmptyOpinion();
        if (items.Remove("risk", out var risk))
        {
            items["high_risk"] = new() { Answer = risk.Answer == "pending" ? "pending" : risk.Answer == "high" ? "yes" : "no", Reason = risk.Reason };
            items["medium_risk"] = new() { Answer = risk.Answer == "pending" ? "pending" : risk.Answer == "medium" ? "yes" : "no", Reason = risk.Reason };
        }
        foreach (var key in Questions.Keys) items.TryAdd(key, new());
        return items;
    }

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
                    ReadOpinion(suggestion.Value) is not { } draft)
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
