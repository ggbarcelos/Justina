using Justina.Api.Features.OpenRouter;

namespace Justina.UnitTests;

public sealed class CurrentModelCatalogTests
{
    [Fact]
    public void SelectKeepsLatestVersionOfEachClaudeAndGptFamily()
    {
        var models = new[]
        {
            Model("openai/gpt-5.6-luna", "OpenAI", 0.5m),
            Model("openai/gpt-6-luna", "OpenAI", 1m),
            Model("openai/gpt-6.2-sol", "OpenAI", 2m),
            Model("openai/gpt-6.1-sol", "OpenAI", 1.5m),
            Model("anthropic/claude-sonnet-5.5", "Claude (Anthropic)", 3m),
            Model("anthropic/claude-sonnet-5", "Claude (Anthropic)", 2m),
            Model("anthropic/claude-opus-5.5", "Claude (Anthropic)", 4m)
        };

        var selected = CurrentModelCatalog.Select(models);

        Assert.Equal(
            ["anthropic/claude-opus-5.5", "anthropic/claude-sonnet-5.5", "openai/gpt-6-luna", "openai/gpt-6.2-sol"],
            selected.Select(model => model.Id));
        Assert.Equal(1m, selected.Single(model => model.Id == "openai/gpt-6-luna").PromptPerMillion);
    }

    [Fact]
    public void SelectExcludesOtherAuthorsAliasesAndSpecialVariants()
    {
        var models = new[]
        {
            Model("google/gemini-4", "Google", 1m),
            Model("anthropic/claude-sonnet-latest", "Claude (Anthropic)", 1m),
            Model("anthropic/claude-sonnet-5.5:free", "Claude (Anthropic)", 1m),
            Model("anthropic/claude-sonnet-5.5", "Claude (Anthropic)", 2m),
            Model("openai/gpt-6.2-sol-pro", "OpenAI", 2m),
            Model("openai/gpt-6.2-sol", "OpenAI", 2m),
            Model("openai/gpt-5-image", "OpenAI", 1m)
        };

        var selected = CurrentModelCatalog.Select(models);

        Assert.Equal(["anthropic/claude-sonnet-5.5", "openai/gpt-6.2-sol"],
            selected.Select(model => model.Id));
    }

    private static OpenRouterModelOption Model(string id, string provider, decimal price) =>
        new(id, id, provider, price, price * 2);
}
