using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Leads;

public sealed class ContractDiagnosisBoardTests
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Internal_board_opens_full_editable_contract_review(int width)
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var endpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(executable)),
            "Dashboard and browser are required.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = !string.IsNullOrWhiteSpace(endpoint)
            ? await playwright.Chromium.ConnectAsync(endpoint)
            : await playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            Locale = "pt-BR", IgnoreHTTPSErrors = true, ServiceWorkers = ServiceWorkerPolicy.Block,
            ViewportSize = new() { Width = width, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var id = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var attendancePath = $"/api/v1/attendances/{id:D}";
        var extractionPath = $"{attendancePath}/documents/{documentId:D}/contract-extraction";
        var others = Enumerable.Range(1, 19).Select(_ => Guid.NewGuid()).ToArray();
        var revision = 0;
        var completed = false;
        var amountSuggestionRequests = 0;
        object[] reviewFields = [];
        object Review() => new { revision, savedAt = revision == 0 ? (DateTimeOffset?)null : DateTimeOffset.UtcNow, fields = reviewFields, completed,
            analysis = new { complete = revision >= 2, missingFields = revision >= 2 ? Array.Empty<string>() : new[] { "borrower", "variable_index" } } };
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            if (path == $"{attendancePath}/contracts.xlsx")
            {
                Assert.True(completed);
                Assert.Equal("POST", route.Request.Method);
                await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = "{}" });
                return;
            }
            if (path == $"{extractionPath}/review/complete" && route.Request.Method == "POST")
            {
                using var body = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal(revision, body.RootElement.GetProperty("expectedRevision").GetInt32());
                completed = true;
                revision++;
                await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = JsonSerializer.Serialize(Review()) });
                return;
            }
            if (path == $"{extractionPath}/review/suggestion" && route.Request.Method == "POST")
            {
                using var body = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal(revision, body.RootElement.GetProperty("expectedRevision").GetInt32());
                var key = body.RootElement.GetProperty("key").GetString();
                Assert.True(body.RootElement.GetProperty("operationId").TryGetGuid(out _));
                var candidates = body.RootElement.GetProperty("candidates").EnumerateArray()
                    .Select(item => item.GetInt32()).ToArray();
                object? suggestion = null;
                if (key == "opinion_draft")
                {
                    Assert.True(completed);
                    Assert.Empty(candidates);
                    suggestion = new { value = JsonSerializer.Serialize(new[] { "extension", "reduction", "high_risk", "medium_risk", "defense" }
                        .ToDictionary(k => k, k => new { Answer = k == "medium_risk" ? "pending" : "yes", Reason = "Conferir cláusula" })), source = "IA" };
                }
                else if (key == "collateral")
                {
                    Assert.Equal(new[] { 0, 1 }, candidates);
                    suggestion = new { value = "Penhor de safra\nHipoteca do imóvel rural", source = "Contrato · páginas 4, 5" };
                }
                else
                {
                    Assert.Equal("contract_amount", key);
                    Assert.Equal(new[] { 0 }, candidates);
                    if (amountSuggestionRequests++ == 0)
                    {
                        await route.FulfillAsync(new() { Status = 503, ContentType = "application/json",
                            Body = """{"code":"review_ai_model_missing"}""" });
                        return;
                    }
                }
                await route.FulfillAsync(new() { Status = 200, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new { suggestion }) });
                return;
            }
            if (path == $"{extractionPath}/review" && route.Request.Method == "PUT")
            {
                using var body = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal(revision, body.RootElement.GetProperty("expectedRevision").GetInt32());
                var key = body.RootElement.GetProperty("key").GetString();
                var value = body.RootElement.GetProperty("value").GetString();
                var source = body.RootElement.GetProperty("source").GetString();
                if (key is "opinion_draft" or "opinion_approved")
                {
                    Assert.True(completed);
                    Assert.Contains(key == "opinion_draft" ? "pending" : "no", value);
                }
                else if (key == "notes")
                {
                    Assert.Equal("Agendar retorno", value);
                    Assert.Null(source);
                }
                else Assert.Equal(revision == 0
                    ? ("bacen_interest", "15,30%", "Série de referência de teste")
                    : ("collateral", "Penhor de safra\nHipoteca do imóvel rural (conferida no PDF)", "Contrato · páginas 4, 5"),
                    (key, value, source));
                revision++;
                reviewFields = [.. reviewFields, new { key, value, source }];
                await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = JsonSerializer.Serialize(Review()) });
                return;
            }
            object? response = path switch
            {
                "/api/v1/auth/session" => new
                {
                    user = new { id = Guid.NewGuid(), email = "comercial@example.test", name = "Comercial" },
                    audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>()
                },
                "/api/v1/attendances" => new
                {
                    items = new[]
                    {
                        new { id, leadName = "Lead de teste", partnerName = "Parceiro de teste", stage = "new", status = "active",
                            temperature = "warm", meetingRequestStatus = "forwarded", diagnosisStatus = completed ? "review_completed" : "ready_for_review",
                            createdAt = DateTimeOffset.UtcNow, version = 1 }
                    },
                    page = 1, pageSize = 25, totalCount = 1
                },
                "/api/v1/auth/csrf" => new { token = "test-csrf" },
                _ when path == attendancePath => new { id, lead = new { name = "Lead de teste" } },
                _ when path == $"{attendancePath}/documents" => others.Append(documentId).Select((doc, i) =>
                    new { documentId = doc, attendanceId = id, uploadedAt = DateTimeOffset.UtcNow.AddDays(i),
                        isBankContract = true, reviewCompleted = doc != documentId || completed }).ToArray(),
                _ when path == extractionPath => new
                {
                    documentId, status = "ready_for_review", canEdit = !completed, review = Review(),
                    bacenReference = new
                    {
                        status = "ok", serie_sgs = 20769, data_consulta = "2026-12-01",
                        competencia = "2026-10", taxa_percentual_aa = 12.90m,
                        fonte = "https://api.bcb.gov.br/dados/serie/bcdata.sgs.20769/dados/ultimos/1?formato=json",
                        mensagem = (string?)null
                    },
                    fields = new
                    {
                        extracted = new[] {
                            new { key = "contract_number", value = "00042-A", page = 2, evidence = "Número do contrato: 00042-A" },
                            new { key = "contract_interest", value = "12,9%", page = 2, evidence = "Juros: 12,9% a.a." },
                            new { key = "contract_interest_period", value = "a.a.", page = 2, evidence = "Juros: 12,9% a.a." },
                            new { key = "collateral", value = "Penhor rural", page = 4, evidence = "Garantia: penhor rural" },
                            new { key = "historical_balance", value = "R$ 99,00", page = 2, evidence = "Saldo histórico: R$ 99,00" }
                        },
                        pending = new[] { "bacen_interest", "contract_amount" },
                        pendingReasons = new { contract_amount = "conflicting" },
                        candidates = new[] {
                            new { key = "contract_amount", value = "R$ 100.000,00", page = 2, evidence = "Principal: R$ 100.000,00" },
                            new { key = "contract_amount", value = "R$ 101.000,00", page = 3, evidence = "Principal: R$ 101.000,00" },
                            new { key = "collateral", value = "Penhor de safra", page = 4, evidence = "I. Penhor de safra" },
                            new { key = "collateral", value = "Hipoteca", page = 5, evidence = "II. Hipoteca do imóvel rural" }
                        }
                    }
                },
                _ => null
            };
            await route.FulfillAsync(new() { Status = response is null ? 404 : 200,
                ContentType = "application/json", Body = JsonSerializer.Serialize(response) });
        });

        await page.GotoAsync(new Uri(new Uri(url!), "/attendances").AbsoluteUri);
        var lane = page.GetByRole(AriaRole.Region, new() { Name = "Em revisão", Exact = true });
        var card = lane.GetByRole(AriaRole.Article, new() { Name = "Lead de teste" });
        await Assertions.Expect(card).ToBeVisibleAsync();
        var extraction = card.GetByRole(AriaRole.Link, new() { Name = "Ver extração", Exact = true });
        await Assertions.Expect(card.GetByRole(AriaRole.Link, new() { Name = "Abrir atendimento" })).ToHaveCountAsync(0);
        await Assertions.Expect(extraction).ToHaveAttributeAsync("href", $"/attendances/{id:D}/contract-extraction");
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Alertas de reunião" })).ToHaveCountAsync(0);
        await extraction.ClickAsync();

        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Extração do contrato" })).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".contract-picker option")).ToHaveCountAsync(20);
        await Assertions.Expect(page.GetByText("19 de 20 revisados")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Consolidar e gerar Excel")).ToHaveCountAsync(0);
        var finish = page.GetByRole(AriaRole.Button, new() { Name = "Concluir revisão" });
        await Assertions.Expect(finish).ToBeDisabledAsync();
        var confirmPending = page.GetByLabel("Conferi as pendências e desejo concluir a revisão mesmo assim.");
        await confirmPending.CheckAsync();
        await Assertions.Expect(finish).ToBeEnabledAsync();
        await confirmPending.UncheckAsync();
        await Assertions.Expect(finish).ToBeDisabledAsync();
        await Assertions.Expect(finish).ToHaveCSSAsync("cursor", "not-allowed");
        await Assertions.Expect(page.Locator(".review-pending a[href='#field-variable_index']")).ToBeVisibleAsync();
        var essentials = page.GetByRole(AriaRole.Region, new() { Name = "Dados essenciais pendentes para análise" });
        await Assertions.Expect(essentials.GetByRole(AriaRole.Link, new() { Name = "Mutuário" }))
            .ToHaveAttributeAsync("href", "#field-borrower");
        await Assertions.Expect(page.GetByText("00042-A", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("12,9% a.a.", new() { Exact = true })).ToBeVisibleAsync();
        var amount = page.Locator("#field-contract_amount");
        await Assertions.Expect(amount.GetByText("Há valores divergentes; confira o contrato.")).ToBeVisibleAsync();
        await amount.GetByText("Ver trecho do contrato", new() { Exact = true }).First.ClickAsync();
        await Assertions.Expect(amount.GetByText("Principal: R$ 100.000,00")).ToBeVisibleAsync();
        await Assertions.Expect(amount.GetByRole(AriaRole.Link, new() { Name = "Abrir página 2 do PDF" }))
            .ToHaveAttributeAsync("href", $"{attendancePath}/documents/{documentId:D}/content#page=2");
        await Assertions.Expect(amount.GetByText("R$ 101.000,00 · Página 3")).ToBeVisibleAsync();
        var summary = page.GetByRole(AriaRole.Complementary, new() { Name = "Resumo da revisão" });
        await Assertions.Expect(summary.GetByText("3", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(summary.GetByText("12", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(summary.GetByText("Observações são preenchidas pela equipe e não entram nesta contagem.")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Saldo devedor histórico", new() { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByText("Outros dados extraídos", new() { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByText("Alongamento pelo MCR", new() { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByText("Referência do Banco Central · série SGS 20769", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("12,9% ao ano · competência 2026-10 · consulta 2026-12-01", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Consultar fonte do Banco Central" }))
            .ToHaveAttributeAsync("href", "https://api.bcb.gov.br/dados/serie/bcdata.sgs.20769/dados/ultimos/1?formato=json");
        await page.GetByText("Ver evidência do PDF", new() { Exact = false }).First.ClickAsync();
        await Assertions.Expect(page.Locator("#field-contract_number").GetByRole(AriaRole.Link, new() { Name = "Abrir página 2 do PDF" }))
            .ToHaveAttributeAsync("href", $"{attendancePath}/documents/{documentId:D}/content#page=2");

        await page.GetByRole(AriaRole.Button, new() { Name = "Editar Taxa BACEN informada no contrato", Exact = true }).ClickAsync();
        await page.GetByLabel("Valor revisado", new() { Exact = true }).FillAsync("15,30%");
        await page.GetByLabel("Fonte ou observação", new() { Exact = false }).FillAsync("Série de referência de teste");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salvar campo", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("15,30%", new() { Exact = true })).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Assertions.Expect(page.GetByText("15,30%", new() { Exact = true }))
            .ToBeVisibleAsync(new() { Timeout = 15000 });
        await Assertions.Expect(page.GetByText("Série de referência de teste", new() { Exact = false })).ToBeVisibleAsync();

        var useAmount = amount.GetByRole(AriaRole.Button, new() { Name = "Usar texto selecionado" });
        await Assertions.Expect(useAmount).ToBeDisabledAsync();
        var amountOption = amount.GetByRole(AriaRole.Checkbox, new() { Name = "R$ 100.000,00 · Página 2" });
        await amountOption.CheckAsync();
        await amount.GetByRole(AriaRole.Button, new() { Name = "Analisar com IA" }).ClickAsync();
        await Assertions.Expect(amount.GetByRole(AriaRole.Status)).ToContainTextAsync("Falta configurar a revisão de propostas");
        await amount.GetByRole(AriaRole.Button, new() { Name = "Analisar com IA" }).ClickAsync();
        await Assertions.Expect(amount.GetByRole(AriaRole.Status))
            .ToContainTextAsync("Os trechos não sustentam uma sugestão segura");
        await useAmount.ClickAsync();
        await Assertions.Expect(amount.GetByLabel("Valor revisado")).ToHaveValueAsync("R$ 100.000,00");
        await Assertions.Expect(amount.GetByLabel("Fonte ou observação")).ToHaveValueAsync("Contrato · página 2");
        await amount.GetByRole(AriaRole.Button, new() { Name = "Cancelar" }).ClickAsync();
        await Assertions.Expect(amountOption).Not.ToBeCheckedAsync();
        await Assertions.Expect(amount.GetByText("A preencher", new() { Exact = true })).ToBeVisibleAsync();

        var collateral = page.Locator("#field-collateral");
        await collateral.GetByRole(AriaRole.Checkbox, new() { Name = "Hipoteca · Página 5" }).CheckAsync();
        await collateral.GetByRole(AriaRole.Checkbox, new() { Name = "Penhor de safra · Página 4" }).CheckAsync();
        await collateral.GetByRole(AriaRole.Button, new() { Name = "Analisar com IA" }).ClickAsync();
        var reviewedValue = collateral.GetByLabel("Valor revisado");
        await Assertions.Expect(reviewedValue).ToHaveValueAsync("Penhor de safra\nHipoteca do imóvel rural");
        await Assertions.Expect(collateral.GetByRole(AriaRole.Status)).ToContainTextAsync("Sugestão da IA carregada");
        await Assertions.Expect(reviewedValue).ToBeFocusedAsync();
        await Assertions.Expect(collateral.GetByLabel("Fonte ou observação")).ToHaveValueAsync("Contrato · páginas 4, 5");
        await Assertions.Expect(collateral.Locator(".extraction-value")).ToContainTextAsync("Penhor rural");
        await reviewedValue.FillAsync("Penhor de safra\nHipoteca do imóvel rural (conferida no PDF)");
        await collateral.GetByRole(AriaRole.Button, new() { Name = "Salvar campo" }).ClickAsync();
        await Assertions.Expect(collateral.Locator(".extraction-value")).ToContainTextAsync("Hipoteca do imóvel rural (conferida no PDF)");
        await page.ReloadAsync();
        await Assertions.Expect(collateral.Locator(".extraction-value")).ToContainTextAsync("Hipoteca do imóvel rural (conferida no PDF)");
        await collateral.GetByText("Ver valor original e evidência").ClickAsync();
        await Assertions.Expect(collateral.GetByText("Garantia: penhor rural")).ToBeVisibleAsync();
        var notes = page.Locator("#field-notes");
        await notes.Locator(".team-input").ClickAsync();
        await notes.Locator("textarea").FillAsync("Agendar retorno");
        await notes.GetByRole(AriaRole.Button, new() { Name = "Salvar campo" }).ClickAsync();
        await Assertions.Expect(notes.Locator(".team-input")).ToHaveTextAsync("Agendar retorno");
        await Assertions.Expect(finish).ToBeEnabledAsync();
        await finish.ClickAsync();
        await Assertions.Expect(page.GetByText("20 de 20 revisados")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Revisão concluída.", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Rascunho da IA salvo. Confira as respostas.")).ToBeVisibleAsync();
        var publish = page.GetByRole(AriaRole.Button, new() { Name = "Aprovar e publicar para o parceiro" });
        await Assertions.Expect(publish).ToBeDisabledAsync();
        await page.Locator("#answer-medium_risk").SelectOptionAsync("no");
        await page.Locator("#reason-medium_risk").FillAsync("Revisado pela equipe");
        await publish.ClickAsync();
        await Assertions.Expect(page.GetByText("Parecer publicado.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Consolidar e gerar Excel" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Baixar Excel consolidado" }))
            .ToHaveAttributeAsync("href", $"{attendancePath}/contracts.xlsx");
        await page.GetByRole(AriaRole.Navigation, new() { Name = "Navegação do atendimento" }).GetByRole(AriaRole.Link, new() { Name = "CRM" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Revisão concluída" })
            .GetByRole(AriaRole.Article, new() { Name = "Lead de teste" })).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
    }
}
