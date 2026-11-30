using Justina.Api.Features.OpenRouter;

namespace Justina.UnitTests;

public sealed class OpenRouterActivityNameTests
{
    [Theory]
    [InlineData("Extração de dados bancários", true)]
    [InlineData("diagnostico-contrato", true)]
    [InlineData("ação_2", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(" nome ", false)]
    [InlineData("ação/diagnóstico", false)]
    [InlineData("ação\n2", false)]
    public void ValidatesActivityName(string name, bool expected) =>
        Assert.Equal(expected, OpenRouterAdministration.IsValidActivity(name));
}
