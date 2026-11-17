using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System.Net.Sockets;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class SmtpIdentityDeliveryTests
{
    [Fact]
    public async Task Persisted_activation_outbox_is_accepted_by_configured_mailpit_smtp()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run real SMTP identity delivery tests.");
        Assert.SkipWhen(!factory.HasMailpit,
            "Set JUSTINA_TEST_MAILPIT_HOST and JUSTINA_TEST_MAILPIT_PORT to the isolated Mailpit SMTP listener to run real SMTP identity delivery tests.");
        await factory.MigrateAsync(cancellationToken);

        var recipient = $"smtp-delivery-{Guid.NewGuid():N}@example.test";
        Guid deliveryId;
        string tokenDigest;
        await using (var provisionScope = factory.Services.CreateAsyncScope())
        {
            var provider = provisionScope.ServiceProvider;
            var dbContext = provider.GetRequiredService<JustinaDbContext>();
            var provisioner = new ProvisionInternalUserHandler(
                dbContext,
                provider.GetRequiredService<HostIdentityAdapter>(),
                provider.GetRequiredService<IdentityMessageEnvelopeProtector>(),
                provider.GetRequiredService<IOptions<IdentitySecurityOptions>>(),
                TimeProvider.System);
            var account = await provisioner.ExecuteAsync(
                "SMTP integration test",
                recipient,
                new Uri("https://dashboard.justina.test"),
                cancellationToken);

            var delivery = await dbContext.IdentityMessageDeliveries.SingleAsync(
                item => item.UserId == account.IdentityUserId
                    && item.Purpose == IdentityMessagePurposes.InternalAccountInvitation,
                cancellationToken);
            var invitation = await dbContext.AccountInvitations.SingleAsync(
                item => item.UserId == account.IdentityUserId
                    && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation,
                cancellationToken);
            Assert.NotNull(delivery.ProtectedEnvelope);
            Assert.Null(delivery.AcceptedAt);
            deliveryId = delivery.Id;
            tokenDigest = invitation.TokenDigest;
            Assert.Equal(64, tokenDigest.Length);
            Assert.True(tokenDigest.All(Uri.IsHexDigit), "The activation digest should remain a SHA-256 hex value.");
        }

        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        var mailOptions = configuration.GetSection(IdentityMailOptions.SectionName).Get<IdentityMailOptions>()
            ?? new IdentityMailOptions();
        mailOptions.Host = factory.MailpitHost!;
        mailOptions.Port = factory.MailpitPort!.Value;
        mailOptions.UseSsl = false;
        mailOptions.From = "justina-test@example.test";
        mailOptions.SenderName = "Justina Integration Tests";
        mailOptions.UserName = null;
        mailOptions.Password = null;
        Assert.True(
            IdentityMailConfiguration.IsValid(
                mailOptions,
                factory.Services.GetRequiredService<IHostEnvironment>()),
            "The configured test SMTP settings must be valid for Mailpit.");

        var sender = new SmtpIdentityMessageSender(
            Options.Create(mailOptions), factory.Services.GetRequiredService<IHttpClientFactory>());
        await WaitForMailpitAsync(factory.MailpitHost!, factory.MailpitPort!.Value, cancellationToken);
        await using var deliveryScope = factory.Services.CreateAsyncScope();
        var deliveryDb = deliveryScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var failureLogger = new TargetDeliveryFailureCategoryLogger(deliveryId);
        var handler = new DeliverIdentityMessageHandler(
            deliveryDb,
            deliveryScope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>(),
            sender,
            TimeProvider.System,
            failureLogger);

        for (var batch = 0; batch < 80; batch++)
        {
            var currentDelivery = await deliveryDb.IdentityMessageDeliveries.AsNoTracking()
                .SingleAsync(item => item.Id == deliveryId, cancellationToken);
            if (currentDelivery.AcceptedAt is not null)
            {
                break;
            }

            await handler.ProcessPendingAsync(cancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }

        var acceptedDelivery = await deliveryDb.IdentityMessageDeliveries.AsNoTracking()
            .SingleAsync(item => item.Id == deliveryId, cancellationToken);
        Assert.True(
            acceptedDelivery.AcceptedAt is not null,
            $"SMTP acceptance should be persisted on the target outbox row. AttemptCount={acceptedDelivery.AttemptCount}; FailureCategories=[{string.Join(", ", failureLogger.FailureCategories)}].");
        Assert.Null(acceptedDelivery.ProtectedEnvelope);
        Assert.Equal(1, acceptedDelivery.AttemptCount);

        var persistedDigest = await deliveryDb.AccountInvitations.AsNoTracking()
            .Where(item => item.UserId == acceptedDelivery.UserId
                && item.Purpose == IdentityInvitationPurposes.InternalAccountActivation)
            .Select(item => item.TokenDigest)
            .SingleAsync(cancellationToken);
        Assert.True(
            string.Equals(tokenDigest, persistedDigest, StringComparison.Ordinal),
            "SMTP acceptance must not remove or change the activation token digest.");
    }

    private static async Task WaitForMailpitAsync(
        string host,
        int port,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = new TcpClient();
            try
            {
                await client.ConnectAsync(host, port, cancellationToken);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var greeting = await reader.ReadLineAsync(cancellationToken);
                if (greeting?.StartsWith("220 ", StringComparison.Ordinal) == true)
                {
                    await stream.WriteAsync("QUIT\r\n"u8.ToArray(), cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                    return;
                }
                throw new IOException("Mailpit did not return an SMTP service greeting.");
            }
            catch (Exception exception) when (exception is SocketException or IOException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            }
        }

        throw new TimeoutException("Mailpit did not accept an SMTP connection before the test timeout.");
    }

    private sealed class TargetDeliveryFailureCategoryLogger(Guid targetDeliveryId)
        : ILogger<DeliverIdentityMessageHandler>
    {
        private readonly ConcurrentQueue<string> failureCategories = new();

        public IReadOnlyCollection<string> FailureCategories => failureCategories.ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (state is not IEnumerable<KeyValuePair<string, object?>> properties)
            {
                return;
            }

            Guid? deliveryId = null;
            string? category = null;
            foreach (var (key, value) in properties)
            {
                if (key == "DeliveryId" && value is Guid id)
                {
                    deliveryId = id;
                }
                else if (key == "FailureCategory" && value is string valueCategory)
                {
                    category = valueCategory;
                }
            }

            if (deliveryId == targetDeliveryId && category is not null)
            {
                failureCategories.Enqueue(category);
            }
        }
    }
}
