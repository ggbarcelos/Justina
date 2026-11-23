using Justina.Api.Features.Access;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Justina.Api.Infrastructure.Identity;

public sealed class IdentityMailOptions
{
    public const string SectionName = "Mail";
    public const string ApprovedSenderAddress = "controladoria@advgoulart.com.br";
    public const string TemporarySenderAddress = "glauberbarcelos@hotmail.com";

    public static bool IsApprovedSender(string? address) =>
        string.Equals(address, ApprovedSenderAddress, StringComparison.OrdinalIgnoreCase)
        || string.Equals(address, TemporarySenderAddress, StringComparison.OrdinalIgnoreCase);

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string From { get; set; } = ApprovedSenderAddress;
    public string SenderName { get; set; } = "Justina";
    public string Authentication { get; set; } = "Auto";
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string? OAuthClientId { get; set; }
    public string? OAuthRefreshToken { get; set; }
}

/// <summary>Sends rendered identity messages over SMTP with certificate validation enabled.</summary>
public sealed class SmtpIdentityMessageSender(
    IOptions<IdentityMailOptions> options,
    IHttpClientFactory httpClientFactory) : IIdentityMessageSender
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);
    private const string OutlookTokenEndpoint = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
    private const string OutlookSmtpScope = "https://outlook.office.com/SMTP.Send offline_access";
    private readonly SemaphoreSlim outlookTokenLock = new(1, 1);
    private string? cachedOutlookAccessToken;
    private string? rotatedOutlookRefreshToken;
    private DateTimeOffset outlookAccessTokenExpiresAt;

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
        var alternatives = new Multipart("alternative")
        {
            new TextPart("plain") { Text = message.TextBody },
            new TextPart("html") { Text = message.HtmlBody }
        };
        if (!string.IsNullOrWhiteSpace(message.CalendarContent))
        {
            var calendar = new TextPart("calendar")
            {
                Text = message.CalendarContent,
                ContentTransferEncoding = ContentEncoding.Base64
            };
            calendar.ContentType.Parameters.Add("method", "REQUEST");
            calendar.ContentType.Charset = "utf-8";
            calendar.ContentDisposition = new ContentDisposition(ContentDisposition.Inline);
            alternatives.Add(calendar);
        }
        mail.Body = alternatives;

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

        var authentication = IdentityMailConfiguration.ResolveAuthentication(settings);
        if (authentication == "Password")
        {
            await client.AuthenticateAsync(settings.UserName!, settings.Password!, sendTimeout.Token)
                .ConfigureAwait(false);
        }
        else if (authentication == "OAuth2")
        {
            var accessToken = await GetOutlookAccessTokenAsync(settings, sendTimeout.Token)
                .ConfigureAwait(false);
            await client.AuthenticateAsync(
                    new SaslMechanismOAuth2(settings.UserName!, accessToken),
                    sendTimeout.Token)
                .ConfigureAwait(false);
        }

        await client.SendAsync(mail, sendTimeout.Token).ConfigureAwait(false);
        // SendAsync returning is the SMTP acceptance boundary. A QUIT failure after that
        // must not turn an accepted message into a retry and a possible duplicate.
    }

    private async Task<string> GetOutlookAccessTokenAsync(
        IdentityMailOptions settings,
        CancellationToken cancellationToken)
    {
        await outlookTokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(cachedOutlookAccessToken)
                && outlookAccessTokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
            {
                return cachedOutlookAccessToken;
            }

            using var httpClient = httpClientFactory.CreateClient();
            using var response = await httpClient.PostAsync(
                    OutlookTokenEndpoint,
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = settings.OAuthClientId!,
                        ["grant_type"] = "refresh_token",
                        ["refresh_token"] = rotatedOutlookRefreshToken ?? settings.OAuthRefreshToken!,
                        ["scope"] = OutlookSmtpScope
                    }),
                    cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Microsoft Outlook OAuth token refresh failed with HTTP {(int)response.StatusCode}.");
            }

            var token = await response.Content
                .ReadFromJsonAsync<OutlookTokenResponse>(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(token?.AccessToken))
            {
                throw new InvalidOperationException("Microsoft Outlook OAuth token response did not include an access token.");
            }

            // Keep replacement tokens only in memory; the original secret stays in the ignored local env file.
            if (!string.IsNullOrWhiteSpace(token.RefreshToken))
            {
                rotatedOutlookRefreshToken = token.RefreshToken;
            }

            cachedOutlookAccessToken = token.AccessToken;
            outlookAccessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(30, (token.ExpiresIn ?? 3600) - 60));
            return cachedOutlookAccessToken;
        }
        finally
        {
            outlookTokenLock.Release();
        }
    }

    private sealed record OutlookTokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int? ExpiresIn);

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
                "SMTP settings must use an approved sender and a valid host; TLS is required outside Development/Test, and Mailpit is limited to Development/Test.")
            .ValidateOnStart();

        services.AddHttpClient();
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
        var authentication = ResolveAuthentication(options);
        var hasUserName = !string.IsNullOrWhiteSpace(options.UserName);
        var hasPassword = !string.IsNullOrWhiteSpace(options.Password);
        var hasOAuthClientId = !string.IsNullOrWhiteSpace(options.OAuthClientId);
        var hasOAuthRefreshToken = !string.IsNullOrWhiteSpace(options.OAuthRefreshToken);
        var validCredentials = authentication switch
        {
            "None" => !hasUserName && !hasPassword && !hasOAuthClientId && !hasOAuthRefreshToken,
            "Password" => hasUserName && hasPassword && !hasOAuthClientId && !hasOAuthRefreshToken,
            "OAuth2" => hasUserName && !hasPassword && hasOAuthClientId && hasOAuthRefreshToken,
            _ => false
        };

        return !string.IsNullOrWhiteSpace(options.Host)
            && options.Port is > 0 and <= 65535
            && MailboxAddress.TryParse(options.From, out var from)
            && IdentityMailOptions.IsApprovedSender(from.Address)
            && !string.IsNullOrWhiteSpace(options.SenderName)
            && validCredentials
            && (localOrTest || (options.UseSsl && !mailpitHost))
            && (!mailpitHost || localOrTest)
            && (options.UseSsl || (localOrTest && mailpitHost));
    }

    public static string ResolveAuthentication(IdentityMailOptions options)
    {
        if (string.Equals(options.Authentication, "None", StringComparison.OrdinalIgnoreCase))
        {
            return "None";
        }

        if (string.Equals(options.Authentication, "Password", StringComparison.OrdinalIgnoreCase))
        {
            return "Password";
        }

        if (string.Equals(options.Authentication, "OAuth2", StringComparison.OrdinalIgnoreCase))
        {
            return "OAuth2";
        }

        if (!string.IsNullOrWhiteSpace(options.Authentication)
            && !string.Equals(options.Authentication, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            return options.Authentication;
        }

        if (!string.IsNullOrWhiteSpace(options.OAuthClientId)
            || !string.IsNullOrWhiteSpace(options.OAuthRefreshToken))
        {
            return "OAuth2";
        }

        return !string.IsNullOrWhiteSpace(options.UserName)
            || !string.IsNullOrWhiteSpace(options.Password)
                ? "Password"
                : "None";
    }
}
