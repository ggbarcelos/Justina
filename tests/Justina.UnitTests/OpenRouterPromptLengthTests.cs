using Justina.Api.Features.OpenRouter;

namespace Justina.UnitTests;

public sealed class OpenRouterPromptLengthTests
{
    [Theory]
    [InlineData(8_001, true)]
    [InlineData(100_000, true)]
    [InlineData(100_001, false)]
    public void AllowsLongPromptsUpToThePublishedLimit(int length, bool expected) =>
        Assert.Equal(expected, OpenRouterAdministration.IsValidPrompt(new string('a', length)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsEmptyPrompts(string? prompt) =>
        Assert.False(OpenRouterAdministration.IsValidPrompt(prompt));
}
