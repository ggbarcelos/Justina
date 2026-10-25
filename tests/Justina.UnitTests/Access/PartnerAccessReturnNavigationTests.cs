using Justina.Partner.Client.Features.Access;

namespace Justina.UnitTests.Access;

public sealed class PartnerAccessReturnNavigationTests
{
    private static readonly Uri ApplicationBaseUri = new("https://partners.justina.test/");

    [Theory]
    [InlineData("/leads", "/leads")]
    [InlineData("/meetings/42?tab=upcoming", "/meetings/42?tab=upcoming")]
    [InlineData("/documents#recent", "/documents#recent")]
    public void Accepts_same_origin_return_paths(string candidate, string expected)
    {
        Assert.Equal(expected, PartnerAccessReturnNavigation.GetSafeReturnUrl(candidate, ApplicationBaseUri));
    }

    [Theory]
    [InlineData("https://attacker.test/steal")]
    [InlineData("//attacker.test/steal")]
    [InlineData("///attacker.test/steal")]
    [InlineData("/\\\\attacker.test/steal")]
    [InlineData("/login")]
    [InlineData("/login?returnUrl=%2Fleads")]
    [InlineData("relative/path")]
    public void Rejects_external_protocol_relative_and_login_return_paths(string candidate)
    {
        Assert.Equal("/", PartnerAccessReturnNavigation.GetSafeReturnUrl(candidate, ApplicationBaseUri));
    }

    [Fact]
    public void Reads_the_return_url_from_the_login_query()
    {
        Assert.Equal(
            "/meetings/42?tab=upcoming",
            PartnerAccessReturnNavigation.ReadQueryValue("?source=link&returnUrl=%2Fmeetings%2F42%3Ftab%3Dupcoming", "returnUrl"));
    }
}
