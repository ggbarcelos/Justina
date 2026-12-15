using System.Text.Json;

namespace Justina.Api.Features.ContractExtraction;

public sealed record OpinionAnswer(string Answer, string Reason);

public static class CommercialOpinion
{
    public const string Draft = "opinion_draft";
    public const string Approved = "opinion_approved";

    public static Dictionary<string, OpinionAnswer>? Parse(string? json, bool final)
    {
        if (json is not { Length: > 0 and <= 24000 }) return null;
        try
        {
            var answers = JsonSerializer.Deserialize<Dictionary<string, OpinionAnswer>>(json);
            if (answers?.Count != 4) return null;
            foreach (var key in new[] { "extension", "reduction", "risk", "defense" })
            {
                if (!answers.TryGetValue(key, out var item) || item is null ||
                    item.Reason is null or { Length: > 750 } || item.Reason.Contains('\0') ||
                    (final && string.IsNullOrWhiteSpace(item.Reason))) return null;
                if (!final && item.Answer == "pending") continue;
                if (key == "risk" ? item.Answer is not ("high" or "medium" or "neither")
                    : item.Answer is not ("yes" or "no")) return null;
            }
            return answers;
        }
        catch (JsonException) { return null; }
    }

    public static string Evidence(ContractFields data, ContractReviewField[] corrections)
    {
        var values = data.Extracted.Where(f => !data.Pending.Contains(f.Key) && f.Page > 0 &&
            !string.IsNullOrWhiteSpace(f.Evidence)).ToDictionary(f => f.Key, f => new { f.Value, Source = $"p. {f.Page}" });
        foreach (var correction in corrections)
        {
            values.Remove(correction.Key);
            if (!string.IsNullOrWhiteSpace(correction.Source) && !string.IsNullOrWhiteSpace(correction.Value))
                values[correction.Key] = new { Value = correction.Value, Source = correction.Source };
        }
        return JsonSerializer.Serialize(values.Where(pair => (ContractFieldExtractor.IsExtractionField(pair.Key) ||
            pair.Key == "interest_regime") && pair.Key is not ("borrower" or "contract_number" or "guarantor"))
            .ToDictionary());
    }

    public static Dictionary<string, string>? Publish(ContractReviewView review)
    {
        var items = Parse(review.Fields.FirstOrDefault(f => f.Key == Approved)?.Value, true);
        if (items is null || !review.Completed) return null;
        string Result(string key) => items[key].Answer == "yes"
            ? "Sim, existe probabilidade de viabilidade" : "Não, contrato sem viabilidade";
        return new()
        {
            ["Alongamento do prazo de pagamento"] = Result("extension"),
            ["Redução dos juros remuneratórios ou moratórios"] = Result("reduction"),
            ["Risco alto de perda de bens"] = items["risk"].Answer == "high" ? "Sim" : "Não",
            ["Risco médio de perda de bens"] = items["risk"].Answer == "medium" ? "Sim" : "Não",
            ["Defesa judicial do patrimônio em caso de incapacidade de pagamento e cobrança"] = Result("defense")
        };
    }
}
