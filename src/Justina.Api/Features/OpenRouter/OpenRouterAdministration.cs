using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.OpenRouter;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Features.ContractExtraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;

namespace Justina.Api.Features.OpenRouter;

public sealed record AiPrompt(string Activity, string Model, string Prompt, bool Enabled, string? DisplayName = null);
public sealed record AiBudget(int Id, decimal AlertBelowUsd);
public sealed record AiUsage(Guid Id, string Activity, string Model, DateTimeOffset At, decimal? CostUsd, string Status);

public sealed class OpenRouterAdministration(JustinaDbContext db, IConfiguration configuration,
    OpenRouterCreditsClient credits, IHttpClientFactory clients)
{
    public const int MaxPromptCharacters = 100_000;

    public async Task<object> ReadAsync(CancellationToken ct)
    {
        var threshold = await ThresholdAsync(ct);
        var balance = await BalanceAsync(ct);
        var usage = db.Set<AiUsage>().Where(x => x.At >= DateTimeOffset.UtcNow.AddDays(-30));
        return new
        {
            balance, threshold, low = balance?.RemainingUsd <= threshold, recommendedContractPrompt = RecommendedContractPrompt.Text,
            recommendedReviewPrompt = OpenRouterContractClient.InitialReviewPrompt,
            recommendedOpinionPrompt = CommercialOpinion.InitialPrompt,
            maxPromptCharacters = MaxPromptCharacters,
            prompts = await db.Set<AiPrompt>().OrderBy(x => x.Activity).ToArrayAsync(ct),
            recent = await usage.OrderByDescending(x => x.At).Take(100).ToArrayAsync(ct),
            totals = await usage.GroupBy(x => x.Activity).Select(g => new
                { activity = g.Key, count = g.Count(), costUsd = g.Sum(x => x.CostUsd), unknown = g.Count(x => x.CostUsd == null) }).ToArrayAsync(ct)
        };
    }

    public async Task<IResult> ModelsAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/models");
        var key = configuration["OpenRouter:ApiKey"];
        if (!string.IsNullOrWhiteSpace(key))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await clients.CreateClient("OpenRouterInference").SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(ct);
            if (body is null || !body.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array)
                return Results.Problem("Catálogo de modelos indisponível.", statusCode: 502);
            var models = data.EnumerateArray().Where(model =>
            {
                if (!model.TryGetProperty("endpoints", out var endpoints) || endpoints.ValueKind != JsonValueKind.Array)
                    return false;
                return endpoints.EnumerateArray().Any(endpoint =>
                    endpoint.ValueKind == JsonValueKind.String &&
                    endpoint.GetString() == "/api/v1/chat/completions");
            }).Select(model =>
            {
                var prices = model.GetProperty("pricing");
                var id = model.GetProperty("id").GetString() ?? "";
                var provider = id.StartsWith("anthropic/", StringComparison.Ordinal) ? "Claude (Anthropic)" : "OpenAI";
                return new OpenRouterModelOption(id, model.GetProperty("name").GetString() ?? id,
                    provider, Price(prices, "prompt"), Price(prices, "completion"));
            });
            var current = CurrentModelCatalog.Select(models);
            return Results.Ok(current);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException)
        {
            return Results.Problem("Catálogo de modelos indisponível.", statusCode: 502);
        }
    }

    private static decimal? Price(JsonElement prices, string name) =>
        prices.TryGetProperty(name, out var value) &&
        decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var price)
            ? price * 1_000_000 : null;

    private async Task<decimal> ThresholdAsync(CancellationToken ct) =>
        (await db.Set<AiBudget>().FindAsync([1], ct))?.AlertBelowUsd ?? 2m;

    private async Task<OpenRouterCreditBalance?> BalanceAsync(CancellationToken ct)
    {
        var key = configuration["OpenRouter:ManagementKey"];
        if (string.IsNullOrWhiteSpace(key)) return null;
        try { return await credits.GetBalanceAsync(key, ct); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException ||
                                  ex is OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    public async Task SaveAsync(AiPrompt prompt, CancellationToken ct)
    {
        var current = await db.Set<AiPrompt>().FindAsync([prompt.Activity], ct);
        if (current is null) db.Add(prompt);
        else db.Entry(current).CurrentValues.SetValues(prompt with { DisplayName = prompt.DisplayName ?? current.DisplayName });
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveBudgetAsync(decimal threshold, CancellationToken ct)
    {
        var budget = new AiBudget(1, threshold);
        var current = await db.Set<AiBudget>().FindAsync([1], ct);
        if (current is null) db.Add(budget);
        else db.Entry(current).CurrentValues.SetValues(budget);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IResult> RunSampleAsync(string activity, CancellationToken ct)
    {
        var prompt = await db.Set<AiPrompt>().FindAsync([activity], ct);
        var key = configuration["OpenRouter:ApiKey"];
        var balance = await BalanceAsync(ct);
        if (prompt is null || !prompt.Enabled || string.IsNullOrWhiteSpace(key) || balance is null || balance.RemainingUsd <= 0)
            return Results.Problem("Habilite o prompt e verifique as chaves e o saldo.", statusCode: 409);

        var usage = new AiUsage(Guid.NewGuid(), activity, prompt.Model, DateTimeOffset.UtcNow, null, "pending");
        db.Add(usage);
        await db.SaveChangesAsync(ct);
        string? answer = null;
        decimal? cost = null;
        try
        {
            if (activity == SuggestContractReviewField.Activity)
            {
                using var http = clients.CreateClient("OpenRouterInference");
                var result = await new OpenRouterContractClient(http).SuggestAsync(key, prompt.Model, prompt.Prompt,
                    "collateral", [new("collateral", "Penhor de safra", 1, "Garantia: Penhor de safra"),
                        new("collateral", "Hipoteca rural", 2, "Garantia adicional: Hipoteca rural")], ct);
                cost = result.Cost;
                answer = result.Suggestion?.Value;
            }
            else if (activity == CommercialOpinion.Activity)
            {
                using var http = clients.CreateClient("OpenRouterInference");
                const string example = """
                    {"operation_title":{"Value":"Crédito rural de custeio","Source":"p. 1"},
                     "extension_terms":{"Value":"Prorrogação sujeita a análise e comprovação de perdas","Source":"p. 2"},
                     "default_interest":{"Value":"1% ao mês","Source":"p. 3"},
                     "security_type":{"Value":"Penhor de safra","Source":"p. 4"}}
                    """;
                var result = await new OpenRouterContractClient(http).OpinionAsync(key, prompt.Model, prompt.Prompt, example, ct);
                cost = result.Cost;
                if (CommercialOpinion.Parse(result.Suggestion?.Value, false) is { } items)
                {
                    string Describe(string label, OpinionAnswer item)
                    {
                        var decision = item.Answer switch
                        {
                            "yes" => "Sim", "no" => "Não", "high" => "Alto", "medium" => "Médio",
                            "neither" => "Nem alto nem médio", _ => "Informações insuficientes"
                        };
                        return $"{label} — {decision}\n{item.Reason}";
                    }
                    answer = string.Join("\n\n", Describe("Alongamento", items["extension"]),
                        Describe("Redução de juros", items["reduction"]), Describe("Risco alto de perda de bens", items["high_risk"]),
                        Describe("Risco médio de perda de bens", items["medium_risk"]),
                        Describe("Defesa patrimonial", items["defense"]));
                }
            }
            else
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, "https://openrouter.ai/api/v1/chat/completions");
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                message.Content = JsonContent.Create(new
                {
                    model = prompt.Model, max_tokens = 256,
                    provider = new { data_collection = "deny", zdr = true, allow_fallbacks = false },
                    messages = new[] { new { role = "system", content = prompt.Prompt },
                        new { role = "user", content = "Exemplo fictício: responda apenas com uma demonstração curta, sem dados pessoais." } }
                });
                using var response = await clients.CreateClient("OpenRouterInference").SendAsync(message, ct);
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                if (body.TryGetProperty("usage", out var units) && units.TryGetProperty("cost", out var amount) &&
                    amount.ValueKind == JsonValueKind.Number && amount.TryGetDecimal(out var value)) cost = value;
                answer = body.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or
                                   InvalidOperationException or IndexOutOfRangeException or OperationCanceledException) { }
        using var recordTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        db.Entry(usage).CurrentValues.SetValues(usage with { CostUsd = cost, Status = answer is null ? "failed" : "completed" });
        await db.SaveChangesAsync(recordTimeout.Token);
        return answer is null ? Results.Problem("O modelo não retornou uma resposta.", statusCode: 502) : Results.Ok(new { answer });
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(ApiDefaults.ApiV1Prefix + "/openrouter").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Features.Get<PublicRequestContext>()?.Audience != PublicAudience.Internal ||
                http.Items[SessionValidator.ValidatedSessionItemKey] is not ValidatedSession session ||
                session.Session.Audience != IdentityAudiences.Internal || session.Session.PartnerId is not null)
                return Results.Forbid();
            var users = http.RequestServices.GetRequiredService<UserManager<AppIdentityUser>>();
            if (!await users.IsInRoleAsync(session.User, "administrator")) return Results.Forbid();
            http.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapGet("/access", () => Results.NoContent());
        group.MapGet("/models", (OpenRouterAdministration handler, CancellationToken ct) => handler.ModelsAsync(ct));
        group.MapGet("/", (OpenRouterAdministration handler, CancellationToken ct) => handler.ReadAsync(ct));
        group.MapPut("/prompt", async (AiPrompt prompt, OpenRouterAdministration handler, CancellationToken ct) =>
        {
            if (!IsValidActivity(prompt.Activity) ||
                (prompt.DisplayName is { } name && (name.Length is 0 or > 64 || name.Trim() != name || name.Any(char.IsControl))) ||
                string.IsNullOrWhiteSpace(prompt.Model) || prompt.Model.Length > 200 || !prompt.Model.Contains('/') ||
                !IsValidPrompt(prompt.Prompt))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["prompt"] = ["Informe atividade e modelo válidos e um prompt de até 100.000 caracteres."] });
            await handler.SaveAsync(prompt, ct);
            return Results.NoContent();
        }).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPut("/budget", async (AiBudget budget, OpenRouterAdministration handler, CancellationToken ct) =>
        {
            if (budget.AlertBelowUsd is < 0 or > 100000)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["alertBelowUsd"] = ["Informe um limite entre 0 e 100.000 USD."] });
            await handler.SaveBudgetAsync(budget.AlertBelowUsd, ct);
            return Results.NoContent();
        }).AddEndpointFilter<CsrfEndpointFilter>();
        group.MapPost("/sample/{activity}", (string activity, OpenRouterAdministration handler, CancellationToken ct) =>
            handler.RunSampleAsync(activity, ct)).AddEndpointFilter<CsrfEndpointFilter>();
    }

    public static bool IsValidActivity(string? activity) =>
        activity is { Length: > 0 and <= 64 } &&
        activity == activity.Trim() &&
        activity.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_');

    public static bool IsValidPrompt(string? prompt) =>
        !string.IsNullOrWhiteSpace(prompt) && prompt.Length <= MaxPromptCharacters;
}
