using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class AiEvidenceValidatorTests
{
    [Fact]
    public void KeepsTheLocallyExtractedAmountAsAReviewCandidateWhenAiIsUncertain()
    {
        var pages = new[] { new ContractPageText("Desembolso do valor total nominal\nR$ 300.000,00") };
        var local = new ContractFields(
            [new("contract_amount", "R$ 300.000,00", 1, pages[0].Text)], []);
        var result = AiEvidenceValidator.Merge(local, pages, [], [new("contract_amount", "ambiguous")]);
        Assert.Contains("contract_amount", result.Pending);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "contract_amount");
        Assert.Equal("R$ 300.000,00", Assert.Single(result.Candidates!).Value);
        Assert.Contains("contract_amount", ContractAnalysisReadiness.Evaluate(result, []).MissingFields);
    }

    [Fact]
    public void RejectsFieldsOutsideTheSpreadsheetWhileAcceptingInterestPeriodMetadata()
    {
        var pages = new[] { new ContractPageText("Juros: 12% ao ano. Vencimento final: 31/12/2030. Renegociação: sim.") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["contract_interest_period"]), pages,
        [
            new("annual_interest", "12%", 1, "Juros: 12% ao ano"),
            new("contract_interest_period", "ao ano", 1, "Juros: 12% ao ano"),
            new("final_due_date", "31/12/2030", 1, "Vencimento final: 31/12/2030"),
            new("renegotiation", "sim", 1, "renegociação: sim")
        ]);

        Assert.Single(result.Extracted);
        Assert.Contains(result.Extracted, field => field.Key == "contract_interest_period");
        Assert.DoesNotContain(result.Extracted, field => field.Key is "annual_interest" or "final_due_date");
        Assert.DoesNotContain(result.Extracted, field => field.Key == "renegotiation");
        Assert.Empty(result.Pending);
    }

    [Fact]
    public void AcceptsOnlyKnownFieldsWithEvidenceOnTheIndicatedPage()
    {
        var local = new ContractFields([], ["institution", "borrower"]);
        var pages = new[] { new ContractPageText("Credor: Banco Exemplo") };
        var proposals = new[]
        {
            new ExtractedContractField("institution", "Banco Exemplo", 1, "Credor: Banco Exemplo"),
            new ExtractedContractField("borrower", "Pessoa", 1, "Trecho inventado"),
            new ExtractedContractField("unknown", "Banco", 1, "Credor: Banco Exemplo")
        };

        var result = AiEvidenceValidator.Merge(local, pages, proposals);

        Assert.Equal("institution", Assert.Single(result.Extracted).Key);
        Assert.Contains("borrower", result.Pending);
    }

    [Fact]
    public void ConflictingLocalAndAiValuesStayPending()
    {
        var local = new ContractFields([new("institution", "Banco A", 1, "Banco A")], []);
        var pages = new[] { new ContractPageText("Banco A e Banco B") };
        var result = AiEvidenceValidator.Merge(local, pages,
            [new("institution", "Banco B", 1, "Banco B")]);

        Assert.Empty(result.Extracted);
        Assert.Contains("institution", result.Pending);
        Assert.Equal(2, result.Candidates!.Length);
        Assert.Contains(result.Candidates, field => field.Value == "Banco A" && field.Evidence == "Banco A");
        Assert.Contains(result.Candidates, field => field.Value == "Banco B" && field.Evidence == "Banco B");
    }

    [Fact]
    public void ConflictingAiProposalsRemoveTheLocalValue()
    {
        var local = new ContractFields([new("institution", "Banco A", 1, "Banco A")], []);
        var pages = new[] { new ContractPageText("Banco A e Banco B") };
        var result = AiEvidenceValidator.Merge(local, pages,
        [
            new("institution", "Banco A", 1, "Banco A"),
            new("institution", "Banco B", 1, "Banco B")
        ]);

        Assert.Empty(result.Extracted);
        Assert.Contains("institution", result.Pending);
    }

    [Fact]
    public void DoesNotAcceptValueMissingFromEvidence()
    {
        var local = new ContractFields([], ["institution"]);
        var pages = new[] { new ContractPageText("Credor: Banco A") };
        var result = AiEvidenceValidator.Merge(local, pages,
            [new("institution", "Banco B", 1, "Credor: Banco A")]);

        Assert.Empty(result.Extracted);
        Assert.Contains("institution", result.Pending);
        Assert.Equal("evidence_invalid", result.PendingReasons!["institution"]);
        Assert.Empty(result.Candidates!);
    }

    [Fact]
    public void InvalidAiEvidenceDoesNotDiscardAValidLocalValue()
    {
        var local = new ContractFields([new("institution", "Banco A", 1, "Credor: Banco A")], []);
        var result = AiEvidenceValidator.Merge(local, [new ContractPageText("Credor: Banco A")],
            [new("institution", "Banco B", 1, "Trecho inexistente")]);
        Assert.Equal("Banco A", Assert.Single(result.Extracted).Value);
        Assert.Empty(result.Pending);
        Assert.Empty(result.PendingReasons!);
    }

    [Fact]
    public void AcceptsEvidenceWhenOcrChangesWhitespace()
    {
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["institution"]),
            [new ContractPageText("Credor:\n  Banco    Exemplo")],
            [new("institution", "Banco Exemplo", 1, "Credor: Banco Exemplo")]);

        Assert.Equal("Banco Exemplo", Assert.Single(result.Extracted).Value);
    }

    [Fact]
    public void PrefersValidatedAiValueWhenOcrAndAiDifferOnlyInSpacing()
    {
        var local = new ContractFields([new("borrower", "Maria    Silva", 1, "Emitente: Maria    Silva")], []);
        var result = AiEvidenceValidator.Merge(local,
            [new ContractPageText("Emitente: Maria    Silva")],
            [new("borrower", "Maria Silva", 1, "Emitente: Maria Silva")]);

        Assert.Equal("Maria Silva", Assert.Single(result.Extracted).Value);
        Assert.Empty(result.Pending);
    }

    [Fact]
    public void DoesNotCreateConflictForEquivalentLegalAbbreviations()
    {
        var local = new ContractFields([new("institution", "Banco Exemplo S.A.", 1, "Banco Exemplo S.A.")], []);
        var result = AiEvidenceValidator.Merge(local, [new ContractPageText("Banco Exemplo S.A. e Banco Exemplo SA")],
            [new("institution", "Banco Exemplo SA", 1, "Banco Exemplo SA")]);
        Assert.Equal("Banco Exemplo SA", Assert.Single(result.Extracted).Value);
        Assert.Empty(result.Pending);
    }

    [Fact]
    public void AcceptsAProposalSupportedByTheAlternativeReadingOfTheSamePage()
    {
        var pages = new[] { new ContractPageText("", "Número: 7712345678", "Número: 12345678") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["contract_number"]), pages,
            [new("contract_number", "12345678", 1, "Número: 12345678")]);
        Assert.Equal("12345678", Assert.Single(result.Extracted).Value);
    }

    [Fact]
    public void RecoversAnIncorrectPageNumberOnlyWhenLiteralEvidenceIsUnique()
    {
        var pages = new[] { new ContractPageText("Página inicial"), new ContractPageText("Credor: Banco Sintético") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["institution"]), pages,
            [new("institution", "Banco Sintético", 1, "Credor: Banco Sintético")]);
        Assert.Equal(2, Assert.Single(result.Extracted).Page);
    }

    [Fact]
    public void DoesNotGuessPageWhenEvidenceIsRepeated()
    {
        var pages = new[] { new ContractPageText("Credor: Banco Sintético"), new ContractPageText("Credor: Banco Sintético") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["institution"]), pages,
            [new("institution", "Banco Sintético", 3, "Credor: Banco Sintético")]);
        Assert.Empty(result.Extracted);
        Assert.Equal("evidence_invalid", result.PendingReasons!["institution"]);
    }

    [Fact]
    public void MarksIdentifierPendingWhenOcrReadingsSupportAnExtraPrefix()
    {
        var pages = new[] { new ContractPageText("", "Documento: 7712345678\nCédula: 12345678", "Documento: 12345678") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["contract_number"]), pages,
            [new("contract_number", "7712345678", 1, "Documento: 7712345678")]);
        Assert.Empty(result.Extracted);
        Assert.Equal("conflicting", result.PendingReasons!["contract_number"]);
    }

    [Fact]
    public void DoesNotInferIdentifierConflictFromAnUncorroboratedSuffix()
    {
        var pages = new[] { new ContractPageText("", "Documento: 7712345678", "Outro número: 12345678") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["contract_number"]), pages,
            [new("contract_number", "7712345678", 1, "Documento: 7712345678")]);
        Assert.Equal("7712345678", Assert.Single(result.Extracted).Value);
    }

    [Fact]
    public void AcceptsEquivalentUnicodeCompositionInLiteralEvidence()
    {
        var pages = new[] { new ContractPageText("Credor: Banco Sa\u0303o Exemplo") };
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["institution"]), pages,
            [new("institution", "Banco São Exemplo", 1, "Credor: Banco São Exemplo")]);
        Assert.Equal("Banco São Exemplo", Assert.Single(result.Extracted).Value);
    }

    [Fact]
    public void DoesNotTreatExtraIdentifierDigitsAsEquivalent()
    {
        var pages = new[] { new ContractPageText("", "Número: 7712345678", "Número: 12345678") };
        var local = new ContractFields([new("contract_number", "7712345678", 1, "Número: 7712345678")], []);
        var result = AiEvidenceValidator.Merge(local, pages,
            [new("contract_number", "12345678", 1, "Número: 12345678")]);
        Assert.Empty(result.Extracted);
        Assert.Equal("conflicting", result.PendingReasons!["contract_number"]);
    }

    [Theory]
    [InlineData("R$ 650.000,00", "650.000,00", true)]
    [InlineData("R$ 650.000,00", "650.001,00", false)]
    [InlineData("R$ 650.000,00", "650.000,01", false)]
    public void ComparesMoneyFormattingWithoutIgnoringMaterialDifferences(string localValue, string aiValue, bool equivalent)
    {
        var pages = new[] { new ContractPageText($"Valor: {localValue}. Valor: {aiValue}.") };
        var local = new ContractFields([new("contract_amount", localValue, 1, $"Valor: {localValue}")], []);
        var result = AiEvidenceValidator.Merge(local, pages,
            [new("contract_amount", aiValue, 1, $"Valor: {aiValue}")]);
        if (equivalent) Assert.Equal(aiValue, Assert.Single(result.Extracted).Value);
        else Assert.Equal("conflicting", result.PendingReasons!["contract_amount"]);
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("ambiguous")]
    [InlineData("conflicting")]
    public void AiPendingReasonPreventsLocalFallbackFromMaskingUncertainty(string reason)
    {
        var local = new ContractFields([new("institution", "Banco A", 1, "Banco A")], []);
        var result = AiEvidenceValidator.Merge(local, [new ContractPageText("Banco A")], [], [new("institution", reason)]);
        Assert.Empty(result.Extracted);
        Assert.Equal(reason, result.PendingReasons!["institution"]);
        Assert.Contains("institution", result.Pending);
    }

    [Theory]
    [InlineData("Credor: Banco A", true)]
    [InlineData("Credor: Banco B", false)]
    public void UsesLocalEvidenceToResolveAnAiOmission(string page, bool verified)
    {
        var local = new ContractFields([new("institution", "Banco A", 1, "Credor: Banco A")], []);
        var result = AiEvidenceValidator.Merge(local, [new(page)], [], [new("institution", "absent")]);
        Assert.Equal(verified, result.Extracted.Length == 1);
        Assert.Equal(!verified, result.Pending.Contains("institution"));
    }

    [Theory]
    [InlineData("ao ano", true)]
    [InlineData("ao mês", false)]
    public void ComparesExplicitInterestPeriodsAcrossSources(string aiPeriod, bool equivalent)
    {
        var local = new ContractFields([new("contract_interest_period", "a.a.", 1, "Taxa: 9% a.a.")], []);
        var pages = new[] { new ContractPageText($"Taxa: 9% a.a.\nTaxa: 9% {aiPeriod}") };
        var result = AiEvidenceValidator.Merge(local, pages,
            [new("contract_interest_period", aiPeriod, 1, $"Taxa: 9% {aiPeriod}")]);
        Assert.Equal(equivalent, result.Extracted.Length == 1);
        Assert.Equal(!equivalent, result.Pending.Contains("contract_interest_period"));
    }

    [Fact]
    public void ContradictoryAiPendingAndValueStaysAmbiguous()
    {
        var result = AiEvidenceValidator.Merge(new ContractFields([], ["institution"]), [new ContractPageText("Banco A")],
            [new("institution", "Banco A", 1, "Banco A")], [new("institution", "absent")]);
        Assert.Empty(result.Extracted);
        Assert.Equal("ambiguous", result.PendingReasons!["institution"]);
    }
}
