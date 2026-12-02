namespace Justina.Ui.Shared.Leads;

public static class DiagnosisBoard
{
    public static IReadOnlyList<(string Status, string Title)> Lanes { get; } =
    [
        ("awaiting_contract", "Aguardando contrato"),
        ("pending", "Em extração"),
        ("failed", "Com pendência"),
        ("ready_for_review", "Em revisão"),
        ("review_completed", "Revisão concluída")
    ];

    public static string LaneFor(string? status) => status switch
    {
        "pending" or "processing" => "pending",
        "failed" => "failed",
        "ready_for_review" or "review_completed" => status,
        _ => "awaiting_contract"
    };

    public static string DocumentLabel(string category, bool isBankContract = false) =>
        isBankContract || category == "bank_contract" ? "Contrato bancário"
            : category == "statement" ? "Extrato bancário" : "Outro documento";
}
