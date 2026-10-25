using Justina.Api.Features.Access;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Justina.Api.Infrastructure.Identity;

public sealed class IdentityMailOptions
{
    public const string SectionName = "Mail";

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string From { get; set; } = string.Empty;
    public string SenderName { get; set; } = "Justina";
    public string? UserName { get; set; }
    public string? Password { get; set; }
}

/// <summary>Sends rendered identity messages over SMTP with certificate validation enabled.</summary>
public sealed class SmtpIdentityMessageSender(
    IOptions<IdentityMailOptions> options) : IIdentityMessageSender
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);

    public async Task SendAsync(IdentityMailContent message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sendTimeout.CancelAfter(SendTimeout);

        var settings = options.Value;
        var from = MailboxAddress.Parse(settings.From);
        from.Name = settings.SenderName;

        var mail = new MimeMessage();
        mail.From.Add(from);
        mail.To.Add(MailboxAddress.Parse(message.Recipient));
        mail.Subject = message.Subject;
        mail.Body = new BodyBuilder
        {
            TextBody = message.TextBody,
            HtmlBody = message.HtmlBody
        }.ToMessageBody();

        using var client = new MailKit.Net.Smtp.SmtpClient
        {
            CheckCertificateRevocation = true,
            Timeout = 15_000
        };

        await client.ConnectAsync(
                settings.Host,
                settings.Port,
                GetSocketOptions(settings),
                sendTimeout.Token)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(settings.UserName))
        {
            await client.AuthenticateAsync(settings.UserName, settings.Password!, sendTimeout.Token)
                .ConfigureAwait(false);
        }

        await client.SendAsync(mail, sendTimeout.Token).ConfigureAwait(false);
        // SendAsync returning is the SMTP acceptance boundary. A QUIT failure after that
        // must not turn an accepted message into a retry and a possible duplicate.
    }

    private static SecureSocketOptions GetSocketOptions(IdentityMailOptions settings)
    {
        if (settings.UseSsl)
        {
            return settings.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        }

        // Mailpit has no TLS listener by default. This mode is accepted only in local/test
        // environments; real SMTP servers still use STARTTLS when they advertise it.
        return SecureSocketOptions.StartTlsWhenAvailable;
    }
}

public static class IdentityMailConfiguration
{
    public static IServiceCollection AddIdentityMailDelivery(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddOptions<IdentityMailOptions>()
            .Bind(configuration.GetSection(IdentityMailOptions.SectionName))
            .Validate(options => IsValid(options, environment),
                "SMTP settings must include a valid sender and host; TLS is required outside Development/Test, and Mailpit is limited to Development/Test.")
            .ValidateOnStart();

        services.AddSingleton<IIdentityMessageSender, SmtpIdentityMessageSender>();
        services.AddScoped<DeliverIdentityMessageHandler>();
        return services;
    }

    public static bool IsValid(IdentityMailOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);

        var localOrTest = environment.IsDevelopment()
            || environment.IsEnvironment("Test")
            || environment.IsEnvironment("Testing");
        var mailpitHost = options.Host is not null
            && (string.Equals(options.Host, "mailpit", StringComparison.OrdinalIgnoreCase)
                || options.Host.EndsWith(".mailpit", StringComparison.OrdinalIgnoreCase));
        var validCredentials = string.IsNullOrWhiteSpace(options.UserName) == string.IsNullOrWhiteSpace(options.Password);

        return !string.IsNullOrWhiteSpace(options.Host)
            && options.Port is > 0 and <= 65535
            && MailboxAddress.TryParse(options.From, out _)
            && !string.IsNullOrWhiteSpace(options.SenderName)
            && validCredentials
            && (localOrTest || (options.UseSsl && !mailpitHost))
            && (!mailpitHost || localOrTest)
            && (options.UseSsl || (localOrTest && mailpitHost));
    }
}
