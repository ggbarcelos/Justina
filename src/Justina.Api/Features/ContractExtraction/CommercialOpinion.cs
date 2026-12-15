using System.Text.Json;

namespace Justina.Api.Features.ContractExtraction;

public sealed record OpinionAnswer(string Answer, string Reason);

public static class CommercialOpinion
{
    public const string Activity = "parecer-comercial";

    public const string PreviousPrompt = """
        Prepare uma triagem comercial de um único contrato bancário brasileiro para revisão da equipe jurídica.
        Receba os dados já conferidos. Não refaça a extração. Use linguagem clara, objetiva e sem promessa de resultado.
        Em cada justificativa, cite o campo e a fonte disponíveis, explique a relação com a resposta e identifique
        quais informações faltam para concluir. Diferencie previsão contratual de fato ocorrido.

        Alongamento do prazo: considere modalidade, finalidade, origem dos recursos, prazo, enquadramento rural,
        cláusulas de prorrogação e renegociações documentadas. Não presuma incapacidade de pagamento.
        Redução de juros: examine separadamente os remuneratórios e os moratórios, a periodicidade e o indexador.
        Distinga multa de juros. Indique qual encargo fundamenta a resposta. Não compare taxas incompatíveis.
        Perda de bens: avalie tipo de garantia, bens vinculados, valores e hipóteses de vencimento antecipado.
        Classifique o risco uma única vez. Sem elementos para distinguir alto, médio ou nenhum dos dois, deixe pendente.
        Defesa patrimonial: considere incapacidade de pagamento e cobrança apenas como cenário hipotético.
        Identifique fundamentos documentados e lacunas, sem presumir processo, atraso ou situação dos bens.
        Reserve a resposta negativa para impedimentos demonstrados, nunca para a simples falta de documentos.
        """;

    public const string InitialPrompt = """
        Analise um único contrato bancário brasileiro com os dados conferidos e suas fontes.
        Responda de forma objetiva às cinco questões do parecer comercial para revisão humana.

        extension: possibilidade de alongamento do prazo de pagamento. Considere prazo, finalidade,
        origem dos recursos, enquadramento rural e cláusulas de prorrogação.
        reduction: possibilidade de redução dos juros remuneratórios ou moratórios. Considere
        as taxas, periodicidade, indexador e encargos documentados.
        high_risk: risco alto de perda de bens. Considere garantias, bens vinculados e vencimento antecipado.
        medium_risk: risco médio de perda de bens. Avalie esta questão individualmente com as mesmas evidências.
        defense: possibilidade de defesa judicial do patrimônio do contratante em cenário hipotético
        de incapacidade de pagamento e cobrança dos contratos bancários.

        Para cada questão, escolha yes quando houver fundamento para a possibilidade indicada ou no
        quando houver impedimento demonstrado. A resposta comercial será “Sim, existe probabilidade de viabilidade”
        ou “Não, contrato sem viabilidade”. Use pending quando faltarem elementos para concluir.
        Justifique internamente com os campos e fontes disponíveis. Evite presumir fatos, processos ou resultados.
        """;

    public const string Draft = "opinion_draft";
    public const string Approved = "opinion_approved";

    public static readonly string[] QuestionKeys = ["extension", "reduction", "high_risk", "medium_risk", "defense"];

    public static Dictionary<string, OpinionAnswer>? Parse(string? json, bool final)
    {
        if (json is not { Length: > 0 and <= 24000 }) return null;
        try
        {
            var answers = JsonSerializer.Deserialize<Dictionary<string, OpinionAnswer>>(json);
            if (answers?.Count == 4 && answers.TryGetValue("risk", out var risk) && risk is not null)
            {
                // Preserve previously approved opinions when reading their original revisions.
                answers.Remove("risk");
                if (risk.Answer is not ("high" or "medium" or "neither" or "pending")) return null;
                answers["high_risk"] = risk with { Answer = risk.Answer == "pending" ? "pending" : risk.Answer == "high" ? "yes" : "no" };
                answers["medium_risk"] = risk with { Answer = risk.Answer == "pending" ? "pending" : risk.Answer == "medium" ? "yes" : "no" };
            }
            if (answers?.Count != 5) return null;
            foreach (var key in QuestionKeys)
            {
                if (!answers.TryGetValue(key, out var item) || item is null ||
                    item.Reason is null or { Length: > 750 } || item.Reason.Contains('\0') ||
                    (final && string.IsNullOrWhiteSpace(item.Reason))) return null;
                if (item.Answer is not ("yes" or "no") && (final || item.Answer != "pending")) return null;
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
            ["Contrato bancário com possibilidade de alongamento do prazo de pagamento"] = Result("extension"),
            ["Contrato bancário com possibilidade de redução na taxa de juros remuneratórios ou moratórios"] = Result("reduction"),
            ["Contrato bancário com risco alto de perda de bens"] = Result("high_risk"),
            ["Contrato bancário com risco médio de perda de bens"] = Result("medium_risk"),
            ["Possibilidade de defesa judicial do patrimônio do contratante em cenário de incapacidade de pagamento e cobrança dos contratos bancários"] = Result("defense")
        };
    }
}
