using System.Text.Json;
using Microsoft.Playwright;

namespace Justina.Pwa.BrowserTests.Leads;

public sealed class MeetingSchedulingJourneyTests
{
    [Theory]
    [InlineData("/attendances", 1440, false)]
    [InlineData("/attendances", 390, false)]
    [InlineData("/alerts/meetings", 1440, false)]
    [InlineData("/attendances", 1440, true)]
    [InlineData("/attendances", 390, true)]
    public async Task Scheduling_requires_a_valid_manual_teams_link_and_sends_invite_without_calendar_availability(
        string pagePath, int viewportWidth, bool startWithRequestedMeeting)
    {
        var url = Environment.GetEnvironmentVariable("JUSTINA_TEST_DASHBOARD_URL");
        var endpoint = Environment.GetEnvironmentVariable("JUSTINA_TEST_PLAYWRIGHT_WS_ENDPOINT");
        var executable = Environment.GetEnvironmentVariable("JUSTINA_TEST_BROWSER_EXECUTABLE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url) || (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(executable)),
            "Set JUSTINA_TEST_DASHBOARD_URL and a Playwright endpoint or browser executable.");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = !string.IsNullOrWhiteSpace(endpoint)
            ? await playwright.Chromium.ConnectAsync(endpoint)
            : await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { ExecutablePath = executable, Headless = true });
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            Locale = "pt-BR",
            ViewportSize = new() { Width = viewportWidth, Height = 900 },
            IgnoreHTTPSErrors = true,
            ServiceWorkers = ServiceWorkerPolicy.Block
        });
        var page = await context.NewPageAsync();

        var attendanceId = Guid.NewGuid();
        var participantId = Guid.NewGuid();
        var proposalIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var proposalTimes = Enumerable.Range(1, 3).Select(day => DateTimeOffset.UtcNow.AddDays(day + 1)).ToArray();
        var meetingStatus = startWithRequestedMeeting ? "requested" : "forwarded";
        var version = 7L;
        Guid? chosenParticipantId = null;
        Guid? scheduledOptionId = null;
        string? submittedMeetingUrl = null;

        await page.RouteAsync("**/api/v1/**", async route =>
        {
            var path = new Uri(route.Request.Url).AbsolutePath;
            var status = 200;
            object body;

            if (path == "/api/v1/auth/session")
            {
                body = new { user = new { id = Guid.NewGuid(), email = "commercial@example.test", name = "Comercial" }, audience = "internal", expiresAt = DateTimeOffset.UtcNow.AddHours(1), visibleMenus = Array.Empty<string>() };
            }
            else if (path == "/api/v1/auth/csrf")
            {
                body = new { token = "synthetic-csrf" };
            }
            else if (path == "/api/v1/attendances" && route.Request.Method == "GET")
            {
                body = new
                {
                    items = new[]
                    {
                        new
                        {
                            id = attendanceId,
                            stage = "qualified",
                            status = "active",
                            pendingCount = 0,
                            assignedTo = (Guid?)null,
                            meetingParticipantUserId = meetingStatus == "requested" ? (Guid?)null : participantId,
                            meetingParticipantName = meetingStatus == "requested" ? null : "Comercial de teste",
                            temperature = "warm",
                            leadName = "Lead de teste",
                            partnerName = "Parceiro de teste",
                            meetingRequestStatus = meetingStatus,
                            meetingRequestedAt = DateTimeOffset.UtcNow.AddHours(-1),
                            meetingScheduledAt = (DateTimeOffset?)null,
                            meetingUrl = (string?)null,
                            createdAt = DateTimeOffset.UtcNow.AddDays(-3),
                            version
                        }
                    },
                    page = 1,
                    pageSize = 25,
                    totalCount = 1
                };
            }
            else if (path == "/api/v1/meeting-requests" && route.Request.Method == "GET")
            {
                body = meetingStatus == "scheduled"
                    ? Array.Empty<object>()
                    : new object[]
                    {
                        new
                        {
                            attendanceId,
                            leadName = "Lead de teste",
                            leadEmail = "client@example.test",
                            partnerName = "Parceiro de teste",
                            requesterContactName = "Contato parceiro",
                            requesterContactEmail = "partner@example.test",
                            meetingRequestStatus = meetingStatus,
                            meetingRequestedAt = DateTimeOffset.UtcNow.AddHours(-1),
                            assignedTo = (Guid?)null,
                            meetingParticipantUserId = meetingStatus == "requested" ? (Guid?)null : participantId,
                            meetingParticipantName = meetingStatus == "requested" ? null : "Comercial de teste",
                            canManageParticipant = startWithRequestedMeeting,
                            canSchedule = meetingStatus == "forwarded",
                            version,
                            suggestions = proposalIds.Select((id, index) => new
                            {
                                id,
                                position = index + 1,
                                proposedAt = proposalTimes[index],
                                timeZoneId = "America/Sao_Paulo",
                                isSelected = false
                            }).ToArray()
                        }
                    };
            }
            else if (path == "/api/v1/meeting-request-participants" && route.Request.Method == "GET")
            {
                body = new[] { new { participantUserId = participantId, name = "Comercial de teste" } };
            }
            else if (path == $"/api/v1/attendances/{attendanceId:D}/meeting-request/forward" && route.Request.Method == "PUT")
            {
                using var submitted = JsonDocument.Parse(route.Request.PostData!);
                Assert.Equal("requested", meetingStatus);
                Assert.Equal(version, submitted.RootElement.GetProperty("expectedVersion").GetInt64());
                chosenParticipantId = submitted.RootElement.GetProperty("participantUserId").GetGuid();
                meetingStatus = "forwarded";
                body = new { attendanceId, version = ++version };
            }
            else if (path == $"/api/v1/attendances/{attendanceId:D}/meeting-request/schedule" && route.Request.Method == "PUT")
            {
                using var submitted = JsonDocument.Parse(route.Request.PostData!);
                scheduledOptionId = submitted.RootElement.GetProperty("selectedOptionId").GetGuid();
                submittedMeetingUrl = submitted.RootElement.GetProperty("meetingUrl").GetString();
                Assert.Equal(version, submitted.RootElement.GetProperty("expectedVersion").GetInt64());
                meetingStatus = "scheduled";
                body = new { attendanceId, version = ++version };
            }
            else
            {
                status = 404;
                body = new { title = "not_found" };
            }

            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = status,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(body)
            });
        });

        await page.GotoAsync(new Uri(new Uri(url!), pagePath).AbsoluteUri);
        if (pagePath == "/attendances")
        {
            await page.GetByRole(AriaRole.Heading, new() { Name = "CRM", Exact = true }).WaitForAsync();
            var card = page.GetByRole(AriaRole.Article, new() { Name = "Lead de teste" });
            await card.WaitForAsync();
            Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"));
            if (viewportWidth == 390)
            {
                var stageFilter = page.GetByLabel("Etapa", new() { Exact = true });
                await Assertions.Expect(stageFilter).ToBeHiddenAsync();
                await page.GetByRole(AriaRole.Button, new() { Name = "Filtros", Exact = true }).ClickAsync();
                await Assertions.Expect(stageFilter).ToBeVisibleAsync();
                await page.GetByRole(AriaRole.Button, new() { Name = "Recolher filtros", Exact = true }).ClickAsync();
                await Assertions.Expect(stageFilter).ToBeHiddenAsync();
            }

            if (startWithRequestedMeeting)
            {
                var request = card.GetByRole(AriaRole.Button, new() { Name = "Ver pedido de reunião", Exact = true });
                await Assertions.Expect(card.GetByRole(AriaRole.Link, new() { Name = "Abrir lead" })).ToHaveCountAsync(0);
                await Assertions.Expect(request).ToHaveAttributeAsync("aria-expanded", "false");
                await request.ClickAsync();
                await Assertions.Expect(card.GetByText("Opção 1", new() { Exact = false })).ToBeVisibleAsync();
                var forward = card.GetByRole(AriaRole.Button, new() { Name = "Encaminhar solicitação", Exact = true });
                await Assertions.Expect(forward).ToBeDisabledAsync();
                await card.GetByRole(AriaRole.Combobox).SelectOptionAsync(participantId.ToString("D"));
                await Assertions.Expect(forward).ToBeEnabledAsync();
                await forward.ClickAsync();
                await Assertions.Expect(page.GetByText("Pedido de Lead de teste encaminhado", new() { Exact = false })).ToBeVisibleAsync();
                Assert.Equal(participantId, chosenParticipantId);
            }
            else
            {
                var details = card.GetByRole(AriaRole.Button, new() { Name = "Detalhes", Exact = true });
                await Assertions.Expect(details).ToHaveAttributeAsync("aria-expanded", "false");
                await details.ClickAsync();
                await Assertions.Expect(card.GetByText("Solicitante")).ToBeVisibleAsync();
                await card.GetByRole(AriaRole.Button, new() { Name = "Recolher", Exact = true }).ClickAsync();
                await Assertions.Expect(card.GetByText("Solicitante")).ToBeHiddenAsync();
                await card.GetByRole(AriaRole.Button, new() { Name = "Escolher horário", Exact = true }).ClickAsync();
            }
        }
        else
        {
            await page.GetByRole(AriaRole.Heading, new() { Name = "Solicitações de reunião", Exact = true }).WaitForAsync();
            await page.Locator("summary").Filter(new() { HasTextString = "Escolher horário" }).ClickAsync();
        }

        var createButton = page.GetByRole(AriaRole.Button, new()
        {
            Name = pagePath == "/attendances" ? "Confirmar e convidar" : "Confirmar reunião e enviar convites",
            Exact = true
        });
        await createButton.WaitForAsync();
        Assert.True(await createButton.IsDisabledAsync());
        Assert.Equal("not-allowed", await createButton.EvaluateAsync<string>("element => getComputedStyle(element).cursor"));

        await page.GetByRole(AriaRole.Radio, new() { Name = "Opção 1", Exact = false }).First.ClickAsync();
        Assert.True(await createButton.IsDisabledAsync());

        var meetingLink = page.GetByLabel("Link da reunião no Teams", new() { Exact = true });
        await meetingLink.FillAsync("http://teams.microsoft.com/l/meetup-join/synthetic");
        Assert.True(await createButton.IsDisabledAsync());

        const string validMeetingUrl = "https://teams.microsoft.com/l/meetup-join/synthetic";
        await meetingLink.FillAsync(validMeetingUrl);
        Assert.False(await createButton.IsDisabledAsync());
        Assert.Equal("pointer", await createButton.EvaluateAsync<string>("element => getComputedStyle(element).cursor"));

        await createButton.ClickAsync();
        await page.GetByText("Reunião agendada para Lead de teste. Os convites entraram na fila de envio para os participantes.", new() { Exact = true }).WaitForAsync();
        Assert.Equal(proposalIds[0], scheduledOptionId);
        Assert.Equal(validMeetingUrl, submittedMeetingUrl);
    }
}
