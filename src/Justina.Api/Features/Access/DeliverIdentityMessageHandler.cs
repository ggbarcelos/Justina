using System.Globalization;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace Justina.Api.Features.Access;

public sealed record IdentityMailContent(string Recipient, string Subject, string TextBody, string HtmlBody,
    string? CalendarContent = null);

public interface IIdentityMessageSender
{
    Task SendAsync(IdentityMailContent message, CancellationToken cancellationToken);
}

/// <summary>Claims, decrypts, renders, and sends protected identity outbox messages.</summary>
public sealed class DeliverIdentityMessageHandler(
    JustinaDbContext dbContext,
    IdentityMessageEnvelopeProtector envelopeProtector,
    IIdentityMessageSender messageSender,
    TimeProvider timeProvider,
    ILogger<DeliverIdentityMessageHandler> logger)
{
    private const int BatchSize = 32;
    // Keep retries outside the sender's 15 second total SMTP timeout to avoid overlapping
    // attempts across worker replicas that claim the same pending row.
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>Expires old envelopes and processes all currently due messages, up to one batch.</summary>
    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        await ExpirePendingAsync(cancellationToken).ConfigureAwait(false);

        var attempted = 0;
        for (; attempted < BatchSize; attempted++)
        {
            var delivery = await ClaimNextAsync(cancellationToken).ConfigureAwait(false);
            if (delivery is null)
            {
                break;
            }

            await DeliverAsync(delivery, cancellationToken).ConfigureAwait(false);
        }

        return attempted;
    }

    private async Task ExpirePendingAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var expired = await dbContext.IdentityMessageDeliveries
            .FromSql($"""
                SELECT * FROM justina.identity_message_deliveries
                WHERE protected_envelope IS NOT NULL
                    AND accepted_at IS NULL
                    AND expired_at IS NULL
                    AND cancelled_at IS NULL
                    AND expires_at <= {now}
                ORDER BY expires_at, id
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var delivery in expired)
        {
            delivery.MarkExpired(now);
        }

        if (expired.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        foreach (var delivery in expired)
        {
            logger.LogInformation(
                "Identity message {DeliveryId} expired with category {FailureCategory}; its protected envelope was removed.",
                delivery.Id,
                "identity_message.expired");
        }
    }

    private async Task<IdentityMessageDelivery?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var retryCutoff = now - RetryDelay;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var delivery = await dbContext.IdentityMessageDeliveries
            .FromSql($"""
                SELECT * FROM justina.identity_message_deliveries
                WHERE protected_envelope IS NOT NULL
                    AND accepted_at IS NULL
                    AND expired_at IS NULL
                    AND cancelled_at IS NULL
                    AND expires_at > {now}
                    AND (last_attempt_at IS NULL OR last_attempt_at <= {retryCutoff})
                ORDER BY created_at, id
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (delivery is not null)
        {
            delivery.RecordAttempt(now);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return delivery;
    }

    private async Task DeliverAsync(IdentityMessageDelivery delivery, CancellationToken cancellationToken)
    {
        IdentityMailContent message;
        try
        {
            var envelope = delivery.ProtectedEnvelope
                ?? throw new InvalidOperationException("The claimed identity message no longer has an envelope.");
            var plaintext = envelopeProtector.Unprotect(envelope);
            message = IdentityMessageMailComposer.Compose(delivery, plaintext);
        }
        catch (CryptographicException)
        {
            LogPendingFailure(delivery.Id, "identity_message.envelope_invalid");
            return;
        }
        catch (IdentityMessageFormatException)
        {
            LogPendingFailure(delivery.Id, "identity_message.content_invalid");
            return;
        }

        try
        {
            await messageSender.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var smtpError = exception as MailKit.Net.Smtp.SmtpCommandException;
            logger.LogWarning(
                "Identity message {DeliveryId} remains pending with failure category {FailureCategory}. Exception type: {ExceptionType}. SMTP status: {SmtpStatus}. SMTP error: {SmtpError}.",
                delivery.Id,
                "identity_message.smtp_failure",
                exception.GetType().Name,
                smtpError?.StatusCode,
                smtpError?.ErrorCode);
            return;
        }

        var acceptedAt = timeProvider.GetUtcNow();
        try
        {
            delivery.MarkAccepted(acceptedAt);
            // Persist SMTP acceptance even if graceful host shutdown began after SendAsync.
            // A crash/database failure in this gap remains an at-least-once duplicate risk.
            await dbContext.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            logger.LogInformation(
                "SMTP accepted identity message {DeliveryId}; recipient delivery is not confirmed.",
                delivery.Id);
        }
        catch (InvalidOperationException)
        {
            // If SMTP returned at the expiry boundary, leave the envelope for the expiry pass.
            LogPendingFailure(delivery.Id, "identity_message.acceptance_not_recorded");
        }
        catch (DbUpdateConcurrencyException)
        {
            dbContext.Entry(delivery).State = EntityState.Detached;
            logger.LogInformation(
                "Identity message {DeliveryId} changed while SMTP delivery was in flight; its current state was preserved.",
                delivery.Id);
        }
    }

    private void LogPendingFailure(Guid deliveryId, string category) =>
        logger.LogWarning(
            "Identity message {DeliveryId} remains pending with failure category {FailureCategory}.",
            deliveryId,
            category);
}

/// <summary>Turns a Data Protection envelope payload into a safe branded email body.</summary>
public static class IdentityMessageMailComposer
{
    public static IdentityMailContent Compose(IdentityMessageDelivery delivery, string plaintextEnvelope)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextEnvelope);

        try
        {
            using var document = JsonDocument.Parse(plaintextEnvelope);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new IdentityMessageFormatException();
            }

            var recipient = GetRequiredString(root, "Recipient");
            if (!string.Equals(recipient.Trim(), delivery.RecipientEmail.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new IdentityMessageFormatException();
            }

            if (!IsValidRecipient(delivery.RecipientEmail))
            {
                throw new IdentityMessageFormatException();
            }

            var expiresAt = GetRequiredDateTime(root, "ExpiresAt");
            // PostgreSQL timestamptz persists microseconds, while the protected JSON
            // envelope preserves DateTimeOffset's 100ns ticks.
            if (expiresAt.UtcTicks / 10 != delivery.ExpiresAt.UtcTicks / 10)
            {
                throw new IdentityMessageFormatException();
            }

            var expiresText = expiresAt.ToString("dd/MM/yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture);

            return delivery.Purpose switch
            {
                IdentityMessagePurposes.InternalAccessCode => new IdentityMailContent(
                    delivery.RecipientEmail, "Seu código de acesso Justina",
                    $"Código para entrar no Dashboard: {GetRequiredCode(root)}. Válido até {expiresText}.", $"<p>Código para entrar no Dashboard: <strong>{GetRequiredCode(root)}</strong>. Válido até {HtmlEncoder.Default.Encode(expiresText)}.</p>"),
                IdentityMessagePurposes.PartnerAccessCode => CreatePartnerMessage(
                    delivery.RecipientEmail,
                    GetRequiredPartnerLoginLink(root, delivery.RecipientEmail),
                    GetRequiredCode(root),
                    expiresText),
                IdentityMessagePurposes.InternalAccountInvitation => CreateInternalMessage(
                    delivery.RecipientEmail,
                    "ActivationLink",
                    "Ative sua conta Justina",
                    "Ative sua conta Justina",
                    "Use o link abaixo para definir a senha inicial da sua conta:",
                    "Defina sua senha inicial usando o link abaixo.",
                    expiresText,
                    root),
                IdentityMessagePurposes.InternalPasswordRecovery => CreateRecoveryMessage(
                    delivery.RecipientEmail,
                    root,
                    expiresText),
                _ => throw new IdentityMessageFormatException()
            };
        }
        catch (JsonException)
        {
            throw new IdentityMessageFormatException();
        }
        catch (FormatException)
        {
            throw new IdentityMessageFormatException();
        }
    }

    private static IdentityMailContent CreatePartnerMessage(
        string recipient,
        Uri accessLink,
        string code,
        string expiresText)
    {
        var encodedLink = HtmlEncoder.Default.Encode(accessLink.AbsoluteUri);
        var html = $"""
            <!doctype html>
            <html lang="pt-BR"><body style="margin:0;background:#f3f5f7;font-family:Arial,sans-serif;color:#17212b">
              <div style="max-width:560px;margin:32px auto;background:#fff;border-radius:12px;overflow:hidden">
                <div style="padding:22px 28px;background:#123c5a;color:#fff;font-size:20px;font-weight:700">JUSTINA</div>
                <main style="padding:28px">
                  <h1 style="font-size:22px;margin:0 0 16px">Acesse sua área de parceiros</h1>
                  <p>Abra a página de acesso e digite o código recebido neste e-mail.</p>
                  <p style="margin:24px 0"><a href="{encodedLink}" style="display:inline-block;padding:12px 18px;background:#087e8b;color:#fff;text-decoration:none;border-radius:6px">Abrir área de parceiros</a></p>
                  <p style="margin-bottom:4px">Seu código de acesso</p>
                  <p style="font-size:28px;font-weight:700;letter-spacing:5px;margin-top:0">{HtmlEncoder.Default.Encode(code)}</p>
                  <p>Válido até {HtmlEncoder.Default.Encode(expiresText)}.</p>
                  <p style="font-size:13px;color:#52616b">Se você não solicitou este código, ignore esta mensagem. Ele não concede acesso sem ser digitado na página.</p>
                </main>
              </div>
            </body></html>
            """;
        var text = $"Acesse sua área de parceiros: {accessLink.AbsoluteUri}\n\nDigite o código de acesso: {code}\nVálido até {expiresText}.\n\nO link abre a página e não contém o código.";

        return new IdentityMailContent(recipient, "Seu código de acesso Justina", text, html);
    }

    private static IdentityMailContent CreateInternalMessage(
        string recipient,
        string linkProperty,
        string subject,
        string heading,
        string instruction,
        string plainInstruction,
        string expiresText,
        JsonElement root)
    {
        var link = GetRequiredHttpsLink(root, linkProperty, allowQuery: true, expectedPath: null);
        if (!HasTokenParameter(link) || HasCodeParameter(link))
        {
            throw new IdentityMessageFormatException();
        }

        return CreateSecretLinkMessage(
            recipient,
            subject,
            heading,
            instruction,
            plainInstruction,
            link,
            expiresText);
    }

    private static IdentityMailContent CreateRecoveryMessage(
        string recipient,
        JsonElement root,
        string expiresText)
    {
        // T101's protected envelope contract: Recipient, PasswordResetLink, ExpiresAt.
        return CreateInternalMessage(
            recipient,
            "PasswordResetLink",
            "Recupere o acesso à Justina",
            "Recupere o acesso à Justina",
            "Use o link seguro abaixo para redefinir a senha da sua conta interna:",
            "Redefina sua senha interna usando o link abaixo.",
            expiresText,
            root);
    }

    private static IdentityMailContent CreateSecretLinkMessage(
        string recipient,
        string subject,
        string heading,
        string instruction,
        string plainInstruction,
        Uri link,
        string expiresText)
    {
        var encodedLink = HtmlEncoder.Default.Encode(link.AbsoluteUri);
        var encodedHeading = HtmlEncoder.Default.Encode(heading);
        var encodedInstruction = HtmlEncoder.Default.Encode(instruction);
        var encodedExpiry = HtmlEncoder.Default.Encode(expiresText);
        var html = $"""
            <!doctype html>
            <html lang="pt-BR"><body style="margin:0;background:#f3f5f7;font-family:Arial,sans-serif;color:#17212b">
              <div style="max-width:560px;margin:32px auto;background:#fff;border-radius:12px;overflow:hidden">
                <div style="padding:22px 28px;background:#123c5a;color:#fff;font-size:20px;font-weight:700">JUSTINA</div>
                <main style="padding:28px">
                  <h1 style="font-size:22px;margin:0 0 16px">{encodedHeading}</h1>
                  <p>{encodedInstruction}</p>
                  <p style="margin:24px 0"><a href="{encodedLink}" style="display:inline-block;padding:12px 18px;background:#087e8b;color:#fff;text-decoration:none;border-radius:6px">Continuar na Justina</a></p>
                  <p>Este link expira em {encodedExpiry}.</p>
                </main>
              </div>
            </body></html>
            """;
        var text = $"{plainInstruction}\n\n{link.AbsoluteUri}\n\nEste link expira em {expiresText}.";
        return new IdentityMailContent(recipient, subject, text, html);
    }

    private static string GetRequiredCode(JsonElement root)
    {
        var code = GetRequiredString(root, "Code");
        if (code.Length is < 6 or > 12 || !code.All(char.IsAsciiDigit))
        {
            throw new IdentityMessageFormatException();
        }

        return code;
    }

    private static Uri GetRequiredHttpsLink(JsonElement root, string propertyName, bool allowQuery, string? expectedPath)
    {
        var value = GetRequiredString(root, propertyName);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var link)
            || link.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrWhiteSpace(link.Host)
            || !string.IsNullOrEmpty(link.UserInfo)
            || !string.IsNullOrEmpty(link.Fragment)
            || (!allowQuery && !string.IsNullOrEmpty(link.Query))
            || (expectedPath is not null && !string.Equals(link.AbsolutePath, expectedPath, StringComparison.Ordinal)))
        {
            throw new IdentityMessageFormatException();
        }

        return link;
    }

    private static Uri GetRequiredPartnerLoginLink(JsonElement root, string recipient)
    {
        // Old queued messages may still contain the original clean /login link. New messages
        // carry only the registered email and step; the one-time code is never placed in a URL.
        var link = GetRequiredHttpsLink(root, "LoginLink", allowQuery: true, expectedPath: "/login");
        var query = QueryHelpers.ParseQuery(link.Query);
        if (query.Count == 0)
        {
            return link;
        }

        if (query.Count != 2
            || !query.TryGetValue("step", out var step)
            || step.Count != 1
            || !string.Equals(step[0], "code", StringComparison.Ordinal)
            || !query.TryGetValue("email", out var email)
            || email.Count != 1
            || !string.Equals(email[0], recipient.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new IdentityMessageFormatException();
        }

        return link;
    }

    private static bool HasTokenParameter(Uri link)
    {
        var token = QueryHelpers.ParseQuery(link.Query)
            .FirstOrDefault(pair => string.Equals(pair.Key, "token", StringComparison.OrdinalIgnoreCase));
        return token.Value.Count == 1 && !string.IsNullOrWhiteSpace(token.Value[0]);
    }

    private static bool IsValidRecipient(string recipient) =>
        !recipient.Any(char.IsControl)
        && MailboxAddress.TryParse(recipient.Trim(), out var mailbox)
        && mailbox is not null
        && mailbox.Address.Contains('@', StringComparison.Ordinal)
        && string.Equals(mailbox.Address, recipient.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool HasCodeParameter(Uri link) => QueryHelpers.ParseQuery(link.Query)
        .Keys
        .Any(key => string.Equals(key, "code", StringComparison.OrdinalIgnoreCase));

    private static DateTimeOffset GetRequiredDateTime(JsonElement root, string propertyName)
    {
        if (!TryGetProperty(root, propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || !property.TryGetDateTimeOffset(out var result))
        {
            throw new IdentityMessageFormatException();
        }

        return result;
    }

    private static string GetRequiredString(JsonElement root, string propertyName)
    {
        if (!TryGetProperty(root, propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new IdentityMessageFormatException();
        }

        return property.GetString()!;
    }

    private static bool TryGetProperty(JsonElement root, string propertyName, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

public sealed class IdentityMessageFormatException : Exception
{
}
