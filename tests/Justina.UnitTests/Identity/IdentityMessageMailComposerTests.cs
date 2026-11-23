using System.Text.Json;
using System.Text.RegularExpressions;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Justina.UnitTests.Identity;

public sealed class IdentityMessageMailComposerTests
{
    private static readonly DateTimeOffset ExpiresAt = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Partner_code_is_in_the_message_body_and_the_link_is_fixed_without_a_query()
    {
        const string code = "573921";
        var delivery = CreateDelivery(IdentityMessagePurposes.PartnerAccessCode, "partner@example.test");
        var payload = JsonSerializer.Serialize(new
        {
            Recipient = "partner@example.test",
            Subject = "ignored subject",
            LoginLink = "https://partner.justina.test/login",
            Code = code,
            ExpiresAt
        });

        var message = IdentityMessageMailComposer.Compose(delivery, payload);
        var link = Regex.Match(message.HtmlBody, "href=\"([^\"]+)\"").Groups[1].Value;

        Assert.Equal("Seu código de acesso Justina", message.Subject);
        Assert.Contains(code, message.TextBody, StringComparison.Ordinal);
        Assert.Contains(code, message.HtmlBody, StringComparison.Ordinal);
        Assert.Equal("https://partner.justina.test/login", link);
        Assert.DoesNotContain(code, link, StringComparison.Ordinal);
        Assert.DoesNotContain("?", link, StringComparison.Ordinal);
        Assert.DoesNotContain(code, message.Subject, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IdentityMessagePurposes.InternalAccountInvitation, "ActivationLink", "https://dashboard.justina.test/activate?token=activation-secret")]
    [InlineData(IdentityMessagePurposes.InternalPasswordRecovery, "PasswordResetLink", "https://dashboard.justina.test/password-reset?token=recovery-secret")]
    public void Internal_activation_and_recovery_links_are_rendered_only_in_the_message_body(
        string purpose,
        string linkProperty,
        string link)
    {
        var delivery = CreateDelivery(purpose, "staff@example.test");
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["Recipient"] = "staff@example.test",
            [linkProperty] = link,
            ["ExpiresAt"] = ExpiresAt
        });

        var message = IdentityMessageMailComposer.Compose(delivery, payload);

        Assert.Contains(link, message.TextBody, StringComparison.Ordinal);
        Assert.Contains(link, message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", message.Subject, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Partner_code_envelope_rejects_a_link_that_carries_a_query_string()
    {
        var delivery = CreateDelivery(IdentityMessagePurposes.PartnerAccessCode, "partner@example.test");
        var payload = JsonSerializer.Serialize(new
        {
            Recipient = "partner@example.test",
            LoginLink = "https://partner.justina.test/login?code=573921",
            Code = "573921",
            ExpiresAt
        });

        Assert.Throws<IdentityMessageFormatException>(() => IdentityMessageMailComposer.Compose(delivery, payload));
    }

    [Fact]
    public void Envelope_expiry_accepts_submicrosecond_ticks_lost_by_postgresql()
    {
        var envelopeExpiry = ExpiresAt.AddTicks(9);
        var delivery = CreateDelivery(
            IdentityMessagePurposes.InternalAccountInvitation,
            "staff@example.test",
            TruncateToPostgreSqlMicroseconds(envelopeExpiry));
        var payload = JsonSerializer.Serialize(new
        {
            Recipient = "staff@example.test",
            ActivationLink = "https://dashboard.justina.test/activate?token=activation-secret",
            ExpiresAt = envelopeExpiry
        });

        var message = IdentityMessageMailComposer.Compose(delivery, payload);

        Assert.Contains("activation-secret", message.TextBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(-10)]
    public void Envelope_expiry_rejects_a_difference_of_at_least_one_microsecond(int tickDifference)
    {
        var delivery = CreateDelivery(IdentityMessagePurposes.InternalAccountInvitation, "staff@example.test");
        var payload = JsonSerializer.Serialize(new
        {
            Recipient = "staff@example.test",
            ActivationLink = "https://dashboard.justina.test/activate?token=activation-secret",
            ExpiresAt = delivery.ExpiresAt.AddTicks(tickDifference)
        });

        Assert.Throws<IdentityMessageFormatException>(() => IdentityMessageMailComposer.Compose(delivery, payload));
    }

    [Fact]
    public void Envelope_rejects_an_invalid_recipient_address()
    {
        var delivery = CreateDelivery(IdentityMessagePurposes.PartnerAccessCode, "invalid-recipient");
        var payload = JsonSerializer.Serialize(new
        {
            Recipient = "invalid-recipient",
            LoginLink = "https://partner.justina.test/login",
            Code = "573921",
            ExpiresAt
        });

        Assert.Throws<IdentityMessageFormatException>(() => IdentityMessageMailComposer.Compose(delivery, payload));
    }

    [Theory]
    [InlineData("https://dashboard.justina.test/password-reset")]
    [InlineData("https://dashboard.justina.test/password-reset?token=")]
    [InlineData("https://dashboard.justina.test/password-reset?token=one&token=two")]
    [InlineData("http://dashboard.justina.test/password-reset?token=secret")]
    [InlineData("https://dashboard.justina.test/password-reset?code=secret")]
    public void Internal_recovery_envelope_rejects_a_link_without_a_valid_secret_token(string link)
    {
        var delivery = CreateDelivery(IdentityMessagePurposes.InternalPasswordRecovery, "staff@example.test");
        var payload = JsonSerializer.Serialize(new
        {
            Recipient = "staff@example.test",
            PasswordResetLink = link,
            ExpiresAt
        });

        Assert.Throws<IdentityMessageFormatException>(() => IdentityMessageMailComposer.Compose(delivery, payload));
    }

    [Fact]
    public void Mailpit_without_tls_is_valid_only_in_development_or_test()
    {
        var options = new IdentityMailOptions
        {
            Host = "mailpit",
            Port = 1025,
            UseSsl = false,
            From = IdentityMailOptions.ApprovedSenderAddress
        };

        Assert.True(IdentityMailConfiguration.IsValid(options, new TestHostEnvironment(Environments.Development)));
        Assert.True(IdentityMailConfiguration.IsValid(options, new TestHostEnvironment("Test")));
        Assert.False(IdentityMailConfiguration.IsValid(options, new TestHostEnvironment(Environments.Production)));

        options.From = "no-reply@example.test";
        Assert.False(IdentityMailConfiguration.IsValid(options, new TestHostEnvironment(Environments.Development)));
        options.From = IdentityMailOptions.ApprovedSenderAddress;

        options.Host = "smtp.example.test";
        Assert.False(IdentityMailConfiguration.IsValid(options, new TestHostEnvironment(Environments.Development)));
        options.UseSsl = true;
        Assert.True(IdentityMailConfiguration.IsValid(options, new TestHostEnvironment(Environments.Production)));
    }

    private static IdentityMessageDelivery CreateDelivery(
        string purpose,
        string recipient,
        DateTimeOffset? expiresAt = null)
    {
        var expiration = expiresAt ?? ExpiresAt;
        return new IdentityMessageDelivery(
            Guid.NewGuid(),
            Guid.NewGuid(),
            purpose,
            recipient,
            "protected-envelope",
            expiration.AddHours(-1),
            expiration);
    }

    private static DateTimeOffset TruncateToPostgreSqlMicroseconds(DateTimeOffset value)
    {
        var utcTicks = value.UtcDateTime.Ticks;
        return new DateTimeOffset(utcTicks - utcTicks % 10, TimeSpan.Zero);
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Justina.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
