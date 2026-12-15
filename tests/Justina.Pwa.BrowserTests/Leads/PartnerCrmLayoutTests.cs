using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Leads;

public sealed class PartnerCrmLayoutTests
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Lead_card_shows_contract_stage_and_registration_requires_a_contract(int viewportWidth)
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_PARTNER_URL");
        var endpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(executable)),
            "Set JUSTINA_TEST_PARTNER_URL and a Playwright endpoint or browser executable.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = !string.IsNullOrWhiteSpace(endpoint)
            ? await playwright.Chromium.ConnectAsync(endpoint)
            : await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            Locale = "pt-BR",
            ViewportSize = new() { Width = viewportWidth, Height = 900 },
            IgnoreHTTPSErrors = true,
            ServiceWorkers = ServiceWorkerPolicy.Block
        });
        var page = await context.NewPageAsync();

        var id = Guid.NewGuid();
        var processingId = Guid.NewGuid();
        var completedId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        const string leadName = "Mariana de Oliveira e Albuquerque";
        const string email = "mariana.contato.comercial.com.nome.extenso@example.test";

        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            if (path == "/api/v1/leads" && route.Request.Method == "POST")
            {
                await route.FulfillAsync(new() { Status = 201, ContentType = "application/json",
                    Body = System.Text.Json.JsonSerializer.Serialize(new { attendanceId = Guid.NewGuid(), status = "active", stage = "registered", version = 1 }) });
                return;
            }
            object? data = path switch
            {
                "/api/v1/auth/csrf" => new { token = "test-csrf" },
                "/api/v1/auth/session" => new
                {
                    user = new { id = Guid.NewGuid(), email = "parceiro@example.test", name = "Parceiro de teste" },
                    audience = "partner",
                    expiresAt = now.AddHours(1),
                    visibleMenus = new[] { "leads", "meetings" }
                },
                "/api/v1/attendances" => new
                {
                    items = new[] { new { id, stage = "registered", status = "active", temperature = "warm" },
                        new { id = processingId, stage = "registered", status = "active", temperature = "warm" },
                        new { id = completedId, stage = "registered", status = "active", temperature = "warm" } },
                    page = 1,
                    pageSize = 25,
                    totalCount = 3
                },
                _ when path == $"/api/v1/attendances/{id:D}" => new
                {
                    id, stage = "registered", status = "active", temperature = "warm", version = 1,
                    meetingRequestStatus = "none",
                    lead = new
                    {
                        name = leadName, email, contact = "(11) 5555-0100", partyKind = "individual",
                        reason = "Consulta inicial e organização da documentação.", createdAt = now
                    }
                },
                _ when path == $"/api/v1/attendances/{processingId:D}" => new
                {
                    id = processingId, stage = "registered", status = "active", temperature = "warm", version = 1,
                    diagnosisStatus = "processing",
                    meetingRequestStatus = "none",
                    lead = new
                    {
                        name = "Outro lead de teste", email = "outro@example.test", contact = "(11) 5555-0100",
                        partyKind = "individual", reason = "Análise contratual", createdAt = now
                    }
                },
                _ when path == $"/api/v1/attendances/{completedId:D}" => new
                {
                    id = completedId, stage = "registered", status = "active", temperature = "warm", version = 1,
                    diagnosisStatus = "review_completed", meetingRequestStatus = "none",
                    lead = new { name = "Contrato conferido", email, contact = "Contato", partyKind = "individual", reason = "Teste", createdAt = now }
                },
                _ when path == $"/api/v1/attendances/{completedId:D}/published-contract-review" =>
                    new
                    {
                        completedAt = now,
                        opinion = new Dictionary<string, string>
                        {
                            ["Contrato bancário com possibilidade de alongamento do prazo de pagamento"] = "Sim, existe probabilidade de viabilidade"
                        },
                        fields = new[]
                        {
                            new { key = "contract_number", value = "TESTE-1" },
                            new { key = "institution", value = "Cooperativa de Crédito Vale Verde" },
                            new { key = "borrower", value = "Agropecuária Horizonte Sul Ltda." },
                            new { key = "issue_date", value = "01/12/2026" },
                            new { key = "purpose", value = "Custeio agrícola para a safra de verão." },
                            new { key = "contract_amount", value = "R$ 240.000,00" },
                            new { key = "contract_interest", value = "12,75% ao ano" },
                            new { key = "payment_term", value = "36 meses" },
                            new { key = "collateral", value = "Penhor agrícola sobre a produção da safra.\nGarantia adicional descrita na cláusula oitava." }
                        }
                    },
                _ => null
            };
            await route.FulfillAsync(new()
            {
                Status = data is null ? 404 : 200,
                ContentType = "application/json",
                Body = System.Text.Json.JsonSerializer.Serialize(data)
            });
        });

        await page.GotoAsync(new Uri(new Uri(url!), "leads").AbsoluteUri);
        var card = page.GetByRole(AriaRole.Article, new() { Name = leadName });
        var details = card.Locator("summary");
        var contact = card.GetByRole(AriaRole.Link, new() { Name = email });

        // WebAssembly startup can take longer than the default assertion timeout on CI runners.
        await Assertions.Expect(card).ToBeVisibleAsync(new() { Timeout = 30000 });
        await Assertions.Expect(contact).ToBeHiddenAsync();
        await details.ClickAsync();
        await Assertions.Expect(contact).ToHaveAttributeAsync("href", $"mailto:{email}");
        await Assertions.Expect(contact).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
        await details.ClickAsync();
        await Assertions.Expect(contact).ToBeHiddenAsync();

        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Aguardando contrato" })).ToHaveCountAsync(0);
        var pendingLane = page.GetByRole(AriaRole.Region, new() { Name = "Com pendência" });
        await Assertions.Expect(pendingLane.GetByRole(AriaRole.Article, new() { Name = leadName })
            .GetByLabel("Anexar contrato")).ToBeVisibleAsync();
        var extractionLane = page.GetByRole(AriaRole.Region, new() { Name = "Em extração" });
        await Assertions.Expect(extractionLane.GetByRole(AriaRole.Status))
            .ToContainTextAsync("A Justina está extraindo os dados");
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Reuniões", Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Solicitar reunião" })).ToHaveCountAsync(0);
        var completedLane = page.GetByRole(AriaRole.Region, new() { Name = "Revisão concluída" });
        await completedLane.GetByRole(AriaRole.Link, new() { Name = "Ver revisão" }).ClickAsync();
        var report = page.GetByRole(AriaRole.Region, new() { Name = "Revisão do contrato" });
        await Assertions.Expect(report.GetByRole(AriaRole.Heading, new() { Name = "Parecer comercial" })).ToBeVisibleAsync();
        await Assertions.Expect(report.GetByText("Sim, existe probabilidade de viabilidade")).ToBeVisibleAsync();
        await Assertions.Expect(report.GetByRole(AriaRole.Region, new() { Name = "Resumo do contrato" }))
            .ToContainTextAsync("R$ 240.000,00");
        await Assertions.Expect(report.GetByRole(AriaRole.Region, new() { Name = "Identificação do contrato" }))
            .ToContainTextAsync("TESTE-1");
        await Assertions.Expect(report.GetByRole(AriaRole.Region, new() { Name = "Garantias e avalistas" }))
            .ToContainTextAsync("Garantia adicional");
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
        var summary = await report.GetByRole(AriaRole.Region, new() { Name = "Resumo do contrato" }).BoundingBoxAsync();
        Assert.NotNull(summary);
        Assert.True(summary.X >= 16 && summary.X + summary.Width <= viewportWidth - 16);
        await Assertions.Expect(page.GetByRole(AriaRole.Textbox)).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Voltar ao CRM" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Cadastrar lead" }).ClickAsync();
        await Assertions.Expect(page.Locator(".pdf-drop")).ToHaveCountAsync(3);
        await Assertions.Expect(page.GetByText("Escolher arquivos PDF", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#lead-contract")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#lead-statements")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#lead-other-documents")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#lead-contract")).ToHaveAttributeAsync("aria-required", "true");
        await page.Locator("#lead-name").FillAsync("Contato sintético");
        await page.Locator("#lead-contact").FillAsync("(11) 5555-0100");
        await page.Locator("#lead-email").FillAsync("contato@example.test");
        await page.Locator("#lead-party-kind").SelectOptionAsync("individual");
        await page.Locator("#lead-tax-identifier").FillAsync("52998224725");
        await page.Locator("#lead-temperature").SelectOptionAsync("warm");
        await page.Locator("#lead-reason").FillAsync("Análise contratual");
        await page.Locator("#lead-statements").SetInputFilesAsync(new FilePayload
        {
            Name = "extrato.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4"u8.ToArray()
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Cadastrar lead", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".pdf-item")).ToContainTextAsync("extrato.pdf");
        await Assertions.Expect(page.Locator("#lead-contract-error")).ToContainTextAsync("Anexe o contrato bancário");
        await Assertions.Expect(page.Locator("#lead-name")).ToHaveValueAsync("Contato sintético");
        await page.Locator("#lead-contract").SetInputFilesAsync(Enumerable.Range(1, 7).Select(i => new FilePayload
        {
            Name = $"financiamento-{i}.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4"u8.ToArray()
        }).ToArray());
        await Assertions.Expect(page.Locator(".contract-batch li")).ToHaveCountAsync(7);
        await Assertions.Expect(page.Locator("#lead-contract-error")).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Limpar contratos" }).ClickAsync();
        await Assertions.Expect(page.Locator(".contract-batch li")).ToHaveCountAsync(0);
        await page.Locator("#lead-contract").SetInputFilesAsync(new FilePayload
        {
            Name = "contrato.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4"u8.ToArray()
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Cadastrar lead", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "CRM", Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Lead cadastrado. Contrato bancário enviado para extração.")).ToBeVisibleAsync();
    }
}
