using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class DeliverIdentityMessageHandlerTests
{
    [Fact]
    public async Task Smtp_acceptance_clears_the_protected_envelope_and_partner_code_stays_out_of_the_url()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run identity outbox delivery tests.");
        await factory.MigrateAsync(cancellationToken);

        const string code = "573921";
        var now = DateTimeOffset.UtcNow;
        var deliveryId = await AddDeliveryAsync(
            factory,
            IdentityMessagePurposes.PartnerAccessCode,
            "partner@example.test",
            JsonSerializer.Serialize(new
            {
                Recipient = "partner@example.test",
                LoginLink = "https://partner.justina.test/login",
                Code = code,
                ExpiresAt = now.AddMinutes(10)
            }),
            now,
            now.AddMinutes(10),
            cancellationToken);

        var sender = new CapturingSender();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>();
        var handler = new DeliverIdentityMessageHandler(
            dbContext,
            protector,
            sender,
            new ManualTimeProvider(now.AddSeconds(1)),
            new CapturingLogger());

        await handler.ProcessPendingAsync(cancellationToken);

        var delivery = await dbContext.IdentityMessageDeliveries.FindAsync([deliveryId], cancellationToken);
        Assert.NotNull(delivery);
        Assert.NotNull(delivery.AcceptedAt);
        Assert.Null(delivery.ProtectedEnvelope);
        Assert.Equal(1, delivery.AttemptCount);
        var sentMessage = Assert.Single(sender.Messages, message => message.TextBody.Contains(code, StringComparison.Ordinal));
        Assert.Contains("https://partner.justina.test/login", sentMessage.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("?code=", sentMessage.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(code, sentMessage.Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Smtp_failure_remains_pending_for_retry_and_logs_only_a_safe_category()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run identity outbox delivery tests.");
        await factory.MigrateAsync(cancellationToken);

        const string secretCode = "284619";
        const string secretToken = "private-reset-token-should-not-be-logged";
        var now = DateTimeOffset.UtcNow;
        var deliveryId = await AddDeliveryAsync(
            factory,
            IdentityMessagePurposes.InternalPasswordRecovery,
            "staff@example.test",
            JsonSerializer.Serialize(new
            {
                Recipient = "staff@example.test",
                PasswordResetLink = $"https://dashboard.justina.test/password-reset?token={secretToken}",
                ExpiresAt = now.AddHours(1)
            }),
            now,
            now.AddHours(1),
            cancellationToken);

        var sender = new CapturingSender
        {
            Failure = new InvalidOperationException($"SMTP rejected {secretToken} and {secretCode}")
        };
        var logger = new CapturingLogger();
        var timeProvider = new ManualTimeProvider(now.AddSeconds(1));
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var handler = new DeliverIdentityMessageHandler(
            dbContext,
            scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>(),
            sender,
            timeProvider,
            logger);

        await handler.ProcessPendingAsync(cancellationToken);

        var delivery = await dbContext.IdentityMessageDeliveries.FindAsync([deliveryId], cancellationToken);
        Assert.NotNull(delivery);
        Assert.Null(delivery.AcceptedAt);
        Assert.NotNull(delivery.ProtectedEnvelope);
        Assert.Equal(1, delivery.AttemptCount);
        Assert.Contains(logger.Messages, message => message.Contains("identity_message.smtp_failure", StringComparison.Ordinal));
        Assert.DoesNotContain(secretToken, string.Join("\n", logger.Messages), StringComparison.Ordinal);
        Assert.DoesNotContain(secretCode, string.Join("\n", logger.Messages), StringComparison.Ordinal);
        Assert.All(logger.Exceptions, Assert.Null);

        sender.Failure = null;
        timeProvider.Advance(TimeSpan.FromSeconds(29));
        await handler.ProcessPendingAsync(cancellationToken);
        Assert.Null(delivery.AcceptedAt);
        Assert.NotNull(delivery.ProtectedEnvelope);
        Assert.Equal(1, delivery.AttemptCount);
        Assert.Single(sender.Messages);

        timeProvider.Advance(TimeSpan.FromSeconds(2));
        await handler.ProcessPendingAsync(cancellationToken);

        Assert.NotNull(delivery.AcceptedAt);
        Assert.Null(delivery.ProtectedEnvelope);
        Assert.Equal(2, delivery.AttemptCount);
    }

    [Fact]
    public async Task Cancellation_during_smtp_send_does_not_abort_the_rest_of_the_batch()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run identity outbox delivery tests.");
        await factory.MigrateAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.AddHours(1);
        var firstDeliveryId = await AddDeliveryAsync(
            factory,
            IdentityMessagePurposes.InternalPasswordRecovery,
            "staff@example.test",
            JsonSerializer.Serialize(new
            {
                Recipient = "staff@example.test",
                PasswordResetLink = "https://dashboard.justina.test/password-reset?token=first",
                ExpiresAt = expiresAt
            }),
            now,
            expiresAt,
            cancellationToken);
        var secondDeliveryId = await AddDeliveryAsync(
            factory,
            IdentityMessagePurposes.InternalPasswordRecovery,
            "staff@example.test",
            JsonSerializer.Serialize(new
            {
                Recipient = "staff@example.test",
                PasswordResetLink = "https://dashboard.justina.test/password-reset?token=second",
                ExpiresAt = expiresAt
            }),
            now.AddSeconds(1),
            expiresAt,
            cancellationToken);

        var sender = new CapturingSender();
        var cancelledInFlight = false;
        sender.OnSend = async (_, token) =>
        {
            if (cancelledInFlight)
            {
                return;
            }

            cancelledInFlight = true;
            await using var concurrentScope = factory.Services.CreateAsyncScope();
            var concurrentDbContext = concurrentScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var inFlightDelivery = await concurrentDbContext.IdentityMessageDeliveries
                .FindAsync([firstDeliveryId], token);
            Assert.NotNull(inFlightDelivery);
            inFlightDelivery.Cancel(now.AddSeconds(2));
            await concurrentDbContext.SaveChangesAsync(token);
        };

        var logger = new CapturingLogger();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var handler = new DeliverIdentityMessageHandler(
            dbContext,
            scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>(),
            sender,
            new ManualTimeProvider(now.AddSeconds(3)),
            logger);

        await handler.ProcessPendingAsync(cancellationToken);

        var firstDelivery = await dbContext.IdentityMessageDeliveries.FindAsync([firstDeliveryId], cancellationToken);
        var secondDelivery = await dbContext.IdentityMessageDeliveries.FindAsync([secondDeliveryId], cancellationToken);
        Assert.NotNull(firstDelivery);
        Assert.NotNull(secondDelivery);
        Assert.NotNull(firstDelivery.CancelledAt);
        Assert.Null(firstDelivery.AcceptedAt);
        Assert.NotNull(secondDelivery.AcceptedAt);
        Assert.Equal(2, sender.Messages.Count);
        Assert.Contains(logger.Messages,
            message => message.Contains("changed while SMTP delivery was in flight", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Expired_outbox_envelope_is_removed_without_sending()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run identity outbox delivery tests.");
        await factory.MigrateAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var deliveryId = await AddDeliveryAsync(
            factory,
            IdentityMessagePurposes.InternalAccountInvitation,
            "staff@example.test",
            JsonSerializer.Serialize(new
            {
                Recipient = "staff@example.test",
                ActivationLink = "https://dashboard.justina.test/activate?token=expired-token",
                ExpiresAt = now.AddSeconds(-1)
            }),
            now.AddHours(-1),
            now.AddSeconds(-1),
            cancellationToken);

        var sender = new CapturingSender();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var handler = new DeliverIdentityMessageHandler(
            dbContext,
            scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>(),
            sender,
            new ManualTimeProvider(now),
            new CapturingLogger());

        await handler.ProcessPendingAsync(cancellationToken);

        var delivery = await dbContext.IdentityMessageDeliveries.FindAsync([deliveryId], cancellationToken);
        Assert.NotNull(delivery);
        Assert.NotNull(delivery.ExpiredAt);
        Assert.Null(delivery.ProtectedEnvelope);
        Assert.Empty(sender.Messages);
    }

    private static async Task<Guid> AddDeliveryAsync(
        AuthApiFactory factory,
        string purpose,
        string recipient,
        string plaintextEnvelope,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>();
        var delivery = new IdentityMessageDelivery(
            Guid.NewGuid(),
            Guid.NewGuid(),
            purpose,
            recipient,
            protector.Protect(plaintextEnvelope),
            createdAt,
            expiresAt);
        dbContext.IdentityMessageDeliveries.Add(delivery);
        await dbContext.SaveChangesAsync(cancellationToken);
        return delivery.Id;
    }

    private sealed class CapturingSender : IIdentityMessageSender
    {
        public List<IdentityMailContent> Messages { get; } = [];
        public Exception? Failure { get; set; }
        public Func<IdentityMailContent, CancellationToken, Task>? OnSend { get; set; }

        public async Task SendAsync(IdentityMailContent message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Messages.Add(message);
            if (Failure is not null)
            {
                throw Failure;
            }

            if (OnSend is not null)
            {
                await OnSend(message, cancellationToken);
            }
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset currentTime) : TimeProvider
    {
        private DateTimeOffset currentTime = currentTime;

        public override DateTimeOffset GetUtcNow() => currentTime;

        public void Advance(TimeSpan duration) => currentTime += duration;
    }

    private sealed class CapturingLogger : ILogger<DeliverIdentityMessageHandler>
    {
        public List<string> Messages { get; } = [];
        public List<Exception?> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            Exceptions.Add(exception);
        }
    }
}
