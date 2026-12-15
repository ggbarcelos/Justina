using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class CommercialOpinionTests
{
    [Fact]
    public void UsesOnlySourcedCorrectionsAndValidatedEvidence()
    {
        ContractPageText[] pages = [new("Multa por atraso de 2%")];
        var data = AiEvidenceValidator.Merge(new ContractFields([], ["late_penalty", "security_value"]), pages,
            [new("late_penalty", "2%", 1, pages[0].Text), new("security_value", "inventado", 1, "inventado")]);
        Assert.Equal("late_penalty", Assert.Single(data.Extracted).Key);
        var input = CommercialOpinion.Evidence(data, [new("late_penalty", "3%", "p. 2"), new("notes", "privado", "p. 1")]);
        Assert.Contains("3%", input);
        Assert.DoesNotContain("2%", input);
        Assert.DoesNotContain("privado", input);
        Assert.DoesNotContain("inventado", input);
    }

    [Fact]
    public void UncertainRiskBlocksPublication()
    {
        const string json = """
            {"extension":{"Answer":"yes","Reason":"a"},"reduction":{"Answer":"no","Reason":"b"},
             "risk":{"Answer":"pending","Reason":"c"},"defense":{"Answer":"yes","Reason":"d"}}
            """;
        Assert.NotNull(CommercialOpinion.Parse(json, false));
        Assert.Null(CommercialOpinion.Parse(json, true));
        Assert.Null(CommercialOpinion.Parse(json.Replace("pending", "yes"), false));
        var report = CommercialOpinion.Publish(new(2, null,
            [new("opinion_approved", json.Replace("pending", "high"), null)], Completed: true));
        Assert.Equal("Sim, existe probabilidade de viabilidade", report!["Contrato bancário com risco alto de perda de bens"]);
        Assert.Equal("Não, contrato sem viabilidade", report["Contrato bancário com risco médio de perda de bens"]);
        Assert.Equal("Sim, existe probabilidade de viabilidade", report["Contrato bancário com risco alto de perda de bens"]);
    }
}
