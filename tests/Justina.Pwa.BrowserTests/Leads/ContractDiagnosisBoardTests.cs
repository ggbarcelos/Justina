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
        var revision = 0;
        object[] reviewFields = [];
        object Review() => new { revision, savedAt = revision == 0 ? (DateTimeOffset?)null : DateTimeOffset.UtcNow, fields = reviewFields,
            analysis = new { complete = false, missingFields = new[] { "borrower", "variable_index" } } };
        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            if (path == $"{extractionPath}/review" && route.Request.Method == "PUT")
            {
                using var body = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal(0, body.RootElement.GetProperty("expectedRevision").GetInt32());
                Assert.Equal("bacen_interest", body.RootElement.GetProperty("key").GetString());
                Assert.Equal("15,30%", body.RootElement.GetProperty("value").GetString());
                revision = 1;
                reviewFields = [new { key = "bacen_interest", value = "15,30%", source = "Série de referência de teste" }];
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
                            temperature = "warm", meetingRequestStatus = "forwarded", diagnosisStatus = "ready_for_review",
                            createdAt = DateTimeOffset.UtcNow, version = 1 }
                    },
                    page = 1, pageSize = 25, totalCount = 1
                },
                "/api/v1/auth/csrf" => new { token = "test-csrf" },
                _ when path == attendancePath => new { id, lead = new { name = "Lead de teste" } },
                _ when path == $"{attendancePath}/documents" => new[]
                {
                    new { documentId, attendanceId = id, uploadedAt = DateTimeOffset.UtcNow, isBankContract = true }
                },
                _ when path == extractionPath => new
                {
                    documentId, status = "ready_for_review", canEdit = true, review = Review(),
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
                            new { key = "historical_balance", value = "R$ 99,00", page = 2, evidence = "Saldo histórico: R$ 99,00" }
                        },
                        pending = new[] { "bacen_interest", "contract_amount" },
                        pendingReasons = new { contract_amount = "conflicting" },
                        candidates = new[] {
                            new { key = "contract_amount", value = "R$ 100.000,00", page = 2, evidence = "Principal: R$ 100.000,00" },
                            new { key = "contract_amount", value = "R$ 101.000,00", page = 3, evidence = "Principal: R$ 101.000,00" }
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
        await Assertions.Expect(extraction).ToHaveAttributeAsync("href", $"/attendances/{id:D}/contract-extraction");
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Alertas de reunião" })).ToHaveCountAsync(0);
        await extraction.ClickAsync();

        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Extração do contrato" })).ToBeVisibleAsync();
        var essentials = page.GetByRole(AriaRole.Region, new() { Name = "Dados essenciais pendentes para análise" });
        await Assertions.Expect(essentials.GetByRole(AriaRole.Link, new() { Name = "Mutuário" }))
            .ToHaveAttributeAsync("href", "#field-borrower");
        await Assertions.Expect(page.GetByText("00042-A", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("12,9% a.a.", new() { Exact = true })).ToBeVisibleAsync();
        var amount = page.Locator("#field-contract_amount");
        await Assertions.Expect(amount.GetByText("Há valores divergentes; confira o contrato.")).ToBeVisibleAsync();
        await amount.GetByText("R$ 100.000,00 · Página 2").ClickAsync();
        await Assertions.Expect(amount.GetByText("Principal: R$ 100.000,00")).ToBeVisibleAsync();
        await Assertions.Expect(amount.GetByRole(AriaRole.Link, new() { Name = "Abrir página 2 do PDF" }))
            .ToHaveAttributeAsync("href", $"{attendancePath}/documents/{documentId:D}/content#page=2");
        await Assertions.Expect(amount.GetByText("R$ 101.000,00 · Página 3")).ToBeVisibleAsync();
        var summary = page.GetByRole(AriaRole.Complementary, new() { Name = "Resumo da revisão" });
        await Assertions.Expect(summary.GetByText("2", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(summary.GetByText("13", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(summary.GetByText("Encaminhamentos e observações são preenchidos pela equipe e não entram nesta contagem.")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Saldo devedor histórico", new() { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByText("Outros dados extraídos", new() { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByText("Alongamento pelo MCR", new() { Exact = true })).ToBeVisibleAsync();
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
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
    }
}
