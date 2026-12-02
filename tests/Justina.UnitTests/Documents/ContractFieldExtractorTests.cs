using Justina.Api.Features.ContractExtraction;

namespace Justina.UnitTests.Documents;

public sealed class ContractFieldExtractorTests
{
    [Fact]
    public void ReadsRuralCoverColumnsWithTraceableEvidence()
    {
        var pages = new[] { new ContractPageText("""
            CÉDULA RURAL PIGNORATÍCIA E HIPOTECÁRIA
            NÚMERO        DATA DA EMISSÃO        VENCIMENTO       VALOR (R$)
            123-45/2026-2     10/02/2026          10/02/2030      R$ 150.000, 00
            EMITENTE: Pessoa Exemplo, brasileira
            Pagaremos por esta Cédula Rural Pignoratícia e Hipotecária ao Banco Exemplo S/A.
            """) };
        var local = ContractFieldExtractor.ExtractDocument(pages, null);
        var result = AiEvidenceValidator.Merge(new ContractFields([], local.Pending), pages, local.Extracted);

        Assert.Contains(result.Extracted, field => field is { Key: "contract_number", Value: "123-45/2026-2" });
        Assert.Contains(result.Extracted, field => field is { Key: "issue_date", Value: "10/02/2026" });
        Assert.Contains(result.Extracted, field => field is { Key: "contract_amount", Value: "R$ 150.000, 00" });
        Assert.Contains(result.Extracted, field => field is { Key: "borrower", Value: "Pessoa Exemplo" });
        Assert.Contains(result.Extracted, field => field is { Key: "institution", Value: "Banco Exemplo S/A" });
    }

    [Fact]
    public void KeepsMismatchingOcrLoanIdentifiersPending()
    {
        const string heading = "Cédula de Crédito Bancário Empréstimo - Capital de Giro Aval - ";
        var result = ContractFieldExtractor.ExtractDocument(
            [new("", heading + "12345678", heading + "12345578")], null);

        Assert.Contains(result.Extracted, field => field.Key == "operation_title");
        Assert.DoesNotContain(result.Extracted, field => field.Key == "contract_number");
        Assert.Contains("contract_number", result.Pending);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("[X] ", "Produção Agropecuária")]
    public void RequiresAMarkBeforeChoosingAContractPurpose(string mark, string? expected)
    {
        var text = $"""
            {mark}Produção Agropecuária – Aplicação dos recursos na produção.
            Primeira Industrialização de Produtos Rurais – Crédito para insumos.
            Finalidade do Crédito     (matéria-prima) de produtores rurais.
            """;
        var pages = new[] { new ContractPageText(text) };
        var local = ContractFieldExtractor.ExtractDocument(pages, null);
        var result = AiEvidenceValidator.Merge(local, pages, []);
        var purpose = result.Extracted.SingleOrDefault(field => field.Key == "purpose");
        Assert.Equal(expected, purpose?.Value);
        if (expected is null) Assert.Equal("ambiguous", result.PendingReasons!["purpose"]);
    }

    [Fact]
    public void Finds_the_creditor_in_an_issuance_clause_and_preserves_the_evidence()
    {
        var text = "Cédula emitida nesta data por Empresa Exemplo Ltda,\nem favor do Banco Exemplo S.A., no valor de R$ 50.000,00.";
        var result = ContractFieldExtractor.ExtractDocument([new(text, "Cédula emitida em favor do Banco Exernplo S.A.")], null);
        var field = Assert.Single(result.Extracted, field => field.Key == "institution");
        Assert.Equal("Banco Exemplo S.A.", field.Value);
        Assert.Contains(field.Evidence, text);
        Assert.DoesNotContain("institution", result.Pending);
    }

    [Fact]
    public void Finds_creditor_from_ocr_when_the_pdf_text_has_no_issuance_clause()
    {
        var result = ContractFieldExtractor.ExtractDocument(
            [new("Texto ilegível", "Cédula emitida em favor do Banco Exemplo S.A., na presente data.")], null);
        Assert.Contains(result.Extracted, field => field is { Key: "institution", Value: "Banco Exemplo S.A.", Page: 1 });
    }

    [Theory]
    [InlineData("A garantia foi constituída em favor do Banco Exemplo S.A.")]
    [InlineData("Emitida uma carta. A garantia é em favor do Banco Exemplo S.A.")]
    [InlineData("Emitida em favor do Banco Central do Brasil para registro.")]
    [InlineData("Instituição financeira ou entidade a ela equiparada. O contrato será registrado.")]
    public void Does_not_treat_unrelated_bank_mentions_as_creditors(string text)
    {
        var result = ContractFieldExtractor.Extract([text]);
        Assert.Contains("institution", result.Pending);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "institution");
    }

    [Fact]
    public void Different_creditors_in_distinct_clauses_remain_pending()
    {
        var result = ContractFieldExtractor.Extract([
            "Cédula emitida em favor do Banco Alfa S.A.",
            "Cédula emitida em favor do Banco Beta S.A."
        ]);
        Assert.Contains("institution", result.Pending);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "institution");
    }

    [Fact]
    public void Generic_institution_clause_does_not_override_explicit_creditor()
    {
        var result = ContractFieldExtractor.Extract([
            "Cédula emitida em favor do Banco Exemplo S.A.",
            "Instituição financeira ou entidade a ela equiparada. O registro será mantido."
        ]);
        Assert.Contains(result.Extracted, field => field is { Key: "institution", Value: "Banco Exemplo S.A." });
        Assert.DoesNotContain("institution", result.Pending);
    }

    [Fact]
    public void Captures_evidence_without_substituting_original_amount_or_contracted_rate_for_reference_fields()
    {
        var result = ContractFieldExtractor.Extract(
        [
            """
            Nº do contrato: 00042-A
            Data de emissão: 01/02/2025
            Valor contratado: R$ 27.000,00
            """,
            """
            Taxa de juros contratada a.a.: 12,9%
            Indexador variável: CDI
            """
        ]);

        Assert.Contains(result.Extracted, field => field.Key == "contract_number" && field.Value == "00042-A" && field.Page == 1);
        Assert.Contains(result.Extracted, field => field.Key == "contract_amount" && field.Value == "R$ 27.000,00");
        Assert.Contains(result.Extracted, field => field.Key == "contract_interest" &&
            field is { Value: "12,9%", Page: 2, Evidence: "Taxa de juros contratada a.a.: 12,9%" });
        Assert.Contains(result.Extracted, field => field.Key == "contract_interest_period" && field.Value == "a.a.");
        Assert.Contains(result.Extracted, field => field.Key == "variable_index" && field.Value == "CDI");
        Assert.Contains("current_balance", result.Pending);
        Assert.Contains("bacen_interest", result.Pending);
        Assert.Contains("mcr_extension", result.Pending);
    }

    [Fact]
    public void Captures_explicit_bacen_rate_separately_from_contracted_interest()
    {
        var result = ContractFieldExtractor.Extract(
            ["Taxa de juros contratada: 12,9% a.a.", "Taxa de juros BACEN: 15,2% a.a."]);
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest", Value: "12,9%", Page: 1 });
        Assert.Contains(result.Extracted, field => field is { Key: "bacen_interest", Value: "15,2%", Page: 2 });
        Assert.DoesNotContain("bacen_interest", result.Pending);
    }

    [Fact]
    public void Conflicting_values_remain_pending_and_noisy_text_needs_ocr()
    {
        var result = ContractFieldExtractor.Extract(["Prazo de pagamento: 12 meses", "Prazo de pagamento: 36 meses"]);
        Assert.Contains("payment_term", result.Pending);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "payment_term");
        Assert.False(ContractFieldExtractor.HasUsefulText("XXXXX XXXXX XXXXX XXXXX XXXXX XXXXX XXXXX XXXXX"));
        Assert.True(ContractFieldExtractor.HasUsefulText("Cédula de crédito rural com garantia por aval de terceiros"));
    }

    [Fact]
    public void Reads_headers_values_and_clauses_across_text_sources_on_one_page()
    {
        var result = ContractFieldExtractor.ExtractDocument(
        [
            new("""
                CÉDULA DE CRÉDITO BANCÁRIO
                Credor: Banco Sintético S.A.
                Mutuário:
                Cooperativa de Teste Ltda.
                O presente é um instrumento particular emitido para teste do registro.
                """, """
                Numero da CCB     Valor do crédito      Data de emissao
                000571-A          R$ 39.500,00          14/03/2025
                Destinação dos recursos   Aquisição de implementos agrícolas
                Fonte de recursos: Recursos próprios
                Quantidade de parcelas: 36
                Vencimento final: 14/03/2028
                Garantia constituída: Penhor de equipamento
                A operação tem condições específicas. Juros remuneratórios de 100% do CDI + 2,25% a.a.
                """)
        ], new DateOnly(2026, 11, 27));

        Assert.Equal("Banco Sintético S.A.", result.Extracted.Single(field => field.Key == "institution").Value);
        Assert.Equal("Cooperativa de Teste Ltda.", result.Extracted.Single(field => field.Key == "borrower").Value);
        Assert.Contains(result.Extracted, field => field is
        {
            Key: "contract_number", Value: "000571-A", Page: 1,
            Evidence: "Numero da CCB     Valor do crédito      Data de emissao\n000571-A          R$ 39.500,00          14/03/2025"
        });
        Assert.Contains(result.Extracted, field => field is { Key: "issue_date", Value: "14/03/2025" });
        Assert.Contains(result.Extracted, field => field is { Key: "contract_amount", Value: "R$ 39.500,00" });
        Assert.Contains(result.Extracted, field => field is { Key: "purpose", Value: "Aquisição de implementos agrícolas" });
        Assert.Contains(result.Extracted, field => field is { Key: "payment_term", Value: "36 parcelas" });
        Assert.DoesNotContain(result.Extracted, field => field.Key == "final_due_date");
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest", Value: "100% do CDI + 2,25% a.a." });
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest_period", Value: "a.a." });
        Assert.Contains(result.Extracted, field => field is { Key: "variable_index", Value: "CDI" });
    }

    [Fact]
    public void Keeps_financial_context_and_leaves_conflicting_fields_pending()
    {
        var result = ContractFieldExtractor.ExtractDocument(
        [
            new("""
                Taxa anual de juros: 12,9%
                Taxa de juros de mora: 3% a.m.
                Valor contratado: R$ 39.500,00
                Saldo devedor atual em 25/09/2025: R$ 32.100,00
                Data de emissão: 31/02/2025
                Credor deverá manter o registro do contrato.
                """, """
                Taxa de juros contratada anual: 15,2%
                Valor do crédito: 39.500,00
                Origem dos recursos      Emitente
                Valor único sem coluna correspondente
                """)
        ], new DateOnly(2026, 11, 27));

        Assert.DoesNotContain(result.Extracted, field => field.Key is "historical_balance" or "historical_balance_reference_date");
        Assert.Contains(result.Extracted, field => field is { Key: "contract_amount", Value: "R$ 39.500,00" });
        Assert.All(new[] { "contract_interest", "contract_interest_period", "bacen_interest", "current_balance",
            "issue_date", "institution", "borrower", "funding_source" }, key => Assert.Contains(key, result.Pending));
    }

    [Fact]
    public void Uses_the_explicitly_dated_current_balance_and_does_not_convert_a_monthly_rate()
    {
        var result = ContractFieldExtractor.ExtractDocument(
        [
            new("""
                Saldo devedor vigente em 27/11/2026: R$ 7.800,00
                Taxa de juros pactuada:
                """),
            new("Juros remuneratórios de 1,25% ao mês")
        ], new DateOnly(2026, 11, 27));

        Assert.Contains(result.Extracted, field => field is { Key: "current_balance", Value: "R$ 7.800,00" });
        Assert.DoesNotContain(result.Extracted, field => field.Key == "balance_reference_date");
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest", Value: "1,25%", Page: 2 });
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest_period", Value: "ao mês", Page: 2 });
    }

    [Fact]
    public void Associates_annual_and_monthly_rates_only_when_both_have_explicit_periods()
    {
        var result = ContractFieldExtractor.Extract(
            ["Taxa de juros: 12,9% a.a./1,02% a.m.", "Emissão: 14 de março de 2025", "Valor do crédito: R$ 39.500"]);
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest", Value: "12,9%" });
        Assert.Contains(result.Extracted, field => field is { Key: "contract_interest_period", Value: "a.a." });
        Assert.Contains(result.Extracted, field => field is { Key: "issue_date", Value: "14 de março de 2025" });
        Assert.Contains(result.Extracted, field => field is { Key: "contract_amount", Value: "R$ 39.500" });
    }

    [Fact]
    public void A_due_date_alone_does_not_fill_the_payment_term()
    {
        var result = ContractFieldExtractor.Extract(["Vencimento final: 14/03/2028"]);
        Assert.Contains("payment_term", result.Pending);
        Assert.DoesNotContain(result.Extracted, field => field.Key is "payment_term" or "final_due_date");
    }

    [Fact]
    public void DivergentOcrReadingsDoNotSilentlySelectAContractNumber()
    {
        var result = ContractFieldExtractor.ExtractDocument(
            [new ContractPageText("", "Nº do contrato: 7712345678", "Nº do contrato: 12345678")], null);
        Assert.Contains("contract_number", result.Pending);
        Assert.DoesNotContain(result.Extracted, field => field.Key == "contract_number");
    }

    [Fact]
    public void ReadsIssuerAndNominalAmountFromSplitPdfTableRows()
    {
        var text = """
             3. EMITENTE(S)
                                  MARIA EXEMPLO SILVA
                                  CNPJ / CPF: 000.000.000-00
             3.A         EMITENTE            Endereço: Rua Exemplo

                     Desembolso do Valor
             5.C                             R$ 42.000,00 (quarenta e dois mil reais)
                        Total Nominal
            """;
        var result = ContractFieldExtractor.Extract([text]);
        var borrower = Assert.Single(result.Extracted, item => item.Key == "borrower");
        var amount = Assert.Single(result.Extracted, item => item.Key == "contract_amount");
        Assert.Equal("MARIA EXEMPLO SILVA", borrower.Value);
        Assert.Equal("R$ 42.000,00", amount.Value);
        Assert.Contains("EMITENTE(S)\nMARIA EXEMPLO SILVA", borrower.Evidence);
        Assert.Contains("Desembolso do Valor\n5.C", amount.Evidence);
    }

    [Fact]
    public void DoesNotGuessWhenIssuerOrNominalAmountIsAmbiguous()
    {
        var text = """
            3. EMITENTE(S)
            MARIA EXEMPLO SILVA
            Endereço: Rua Exemplo
            Desembolso do Valor
            5.C R$ 42.000,00 e R$ 20.000,00
            Total Nominal
            """;
        var result = ContractFieldExtractor.Extract([text]);
        Assert.Contains("borrower", result.Pending);
        Assert.Contains("contract_amount", result.Pending);
    }
}
