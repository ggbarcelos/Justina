using Justina.Api.Infrastructure.Identity;

namespace Justina.UnitTests.Identity;

public sealed class IdentityMessageDeliveryTests
{
    [Fact]
    public void Cancelling_a_superseded_message_clears_its_protected_envelope()
    {
        var createdAt = new DateTimeOffset(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);
        var delivery = new IdentityMessageDelivery(
            Guid.NewGuid(),
            Guid.NewGuid(),
            IdentityMessagePurposes.PartnerAccessCode,
            "partner@example.test",
            "protected-envelope",
            createdAt,
            createdAt.AddMinutes(10));

        delivery.Cancel(createdAt.AddSeconds(1));

        Assert.Null(delivery.ProtectedEnvelope);
        Assert.Equal(createdAt.AddSeconds(1), delivery.CancelledAt);
        Assert.Throws<InvalidOperationException>(() => delivery.RecordAttempt(createdAt.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => delivery.MarkAccepted(createdAt.AddSeconds(2)));
    }
}
