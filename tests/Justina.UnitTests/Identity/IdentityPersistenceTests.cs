using System.Security.Cryptography;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Justina.UnitTests.Identity;

public sealed class IdentityPersistenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Identity_user_has_unique_normalized_email_and_opaque_admin_link()
    {
        using var db = CreateContext();
        var user = db.Model.FindEntityType(typeof(AppIdentityUser))!;

        Assert.Equal("justina", user.GetSchema());
        Assert.Equal("identity_users", user.GetTableName());
        Assert.True(IsUniqueIndex(user, nameof(AppIdentityUser.NormalizedEmail)));
        Assert.True(IsUniqueIndex(user, nameof(AppIdentityUser.AdminUserId)));
        Assert.True(user.FindProperty(nameof(AppIdentityUser.AdminUserId))!.IsNullable is false);
    }

    [Fact]
    public void Invitations_persist_purpose_revision_expiry_and_single_use_concurrency()
    {
        using var db = CreateContext();
        var invitationType = db.Model.FindEntityType(typeof(InternalAccountInvitation))!;
        var invitation = new InternalAccountInvitation(
            Guid.NewGuid(), Guid.NewGuid(), 1, new string('a', 64), Now, Now.AddHours(24));

        Assert.Equal("account_invitations", invitationType.GetTableName());
        Assert.Equal(IdentityInvitationPurposes.InternalAccountActivation, invitation.Purpose);
        Assert.True(invitationType.FindProperty(nameof(InternalAccountInvitation.Version))!.IsConcurrencyToken);
        Assert.Contains(invitationType.GetIndexes(), index => index.IsUnique && index.GetFilter() == "consumed_at IS NULL AND revoked_at IS NULL");

        invitation.Consume(Now.AddMinutes(1));

        Assert.Equal(Now.AddMinutes(1), invitation.ConsumedAt);
        Assert.Throws<InvalidOperationException>(() => invitation.Consume(Now.AddMinutes(2)));
        Assert.Throws<ArgumentException>(() => new InternalAccountInvitation(
            Guid.NewGuid(), Guid.NewGuid(), 1, new string('a', 64), Now, Now));
    }

    [Fact]
    public void Bootstrap_state_is_a_singleton_and_sessions_are_revocable()
    {
        using var db = CreateContext();
        var designTimeModel = db.GetService<IDesignTimeModel>().Model;
        var bootstrapType = designTimeModel.FindEntityType(typeof(BootstrapState))!;
        var sessionType = db.Model.FindEntityType(typeof(AuthSession))!;
        var state = new BootstrapState(Guid.NewGuid(), Now);
        var session = new AuthSession(Guid.NewGuid(), Guid.NewGuid(), IdentityAudiences.Internal, Now, Now.AddHours(8));

        Assert.Equal(BootstrapState.SingletonId, state.Id);
        Assert.Equal(BootstrapState.BootstrapActorCode, state.ActorCode);
        Assert.Contains(bootstrapType.GetCheckConstraints(), constraint =>
            constraint.Name == "ck_bootstrap_state_singleton" && constraint.Sql.Contains("id = 1", StringComparison.Ordinal));
        Assert.True(bootstrapType.FindProperty(nameof(BootstrapState.Version))!.IsConcurrencyToken);
        Assert.Equal("auth_sessions", sessionType.GetTableName());
        Assert.True(sessionType.FindProperty(nameof(AuthSession.Version))!.IsConcurrencyToken);

        session.Revoke(Now.AddMinutes(3));

        Assert.Equal(Now.AddMinutes(3), session.RevokedAt);
        Assert.Throws<ArgumentException>(() => new AuthSession(
            Guid.NewGuid(), Guid.NewGuid(), IdentityAudiences.Partner, Now, Now.AddHours(8)));
    }

    [Fact]
    public void Identity_message_delivery_persists_only_a_protected_envelope_and_clears_it_after_acceptance()
    {
        using var db = CreateContext();
        var deliveryType = db.Model.FindEntityType(typeof(IdentityMessageDelivery))!;
        var delivery = new IdentityMessageDelivery(
            Guid.NewGuid(), Guid.NewGuid(), IdentityMessagePurposes.InternalAccountInvitation,
            "staff@example.test", "protected-envelope", Now, Now.AddHours(24));

        Assert.Equal("identity_message_deliveries", deliveryType.GetTableName());
        Assert.Equal("text", deliveryType.FindProperty(nameof(IdentityMessageDelivery.ProtectedEnvelope))!.GetColumnType());
        Assert.True(deliveryType.FindProperty(nameof(IdentityMessageDelivery.ProtectedEnvelope))!.IsNullable);

        delivery.RecordAttempt(Now.AddMinutes(1));
        delivery.MarkAccepted(Now.AddMinutes(2));

        Assert.Equal(1, delivery.AttemptCount);
        Assert.Null(delivery.ProtectedEnvelope);
        Assert.Equal(Now.AddMinutes(2), delivery.AcceptedAt);
    }

    [Fact]
    public void Identity_defaults_are_configurable_and_protection_purposes_are_separate()
    {
        var defaults = new IdentitySecurityOptions();
        var identityOptions = new IdentityOptions();
        var tokenOptions = new DataProtectionTokenProviderOptions();
        IdentityConfiguration.ConfigureIdentityOptions(identityOptions, defaults);
        IdentityConfiguration.ConfigurePasswordResetTokenOptions(tokenOptions, defaults);

        Assert.Equal(TimeSpan.FromHours(8), defaults.SessionLifetime);
        Assert.Equal(5, identityOptions.Lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(5), identityOptions.Lockout.DefaultLockoutTimeSpan);
        Assert.Equal(TimeSpan.FromHours(24), defaults.InvitationLifetime);
        Assert.Equal(TimeSpan.FromHours(1), tokenOptions.TokenLifespan);

        var configured = new IdentitySecurityOptions
        {
            SessionLifetime = TimeSpan.FromHours(4),
            MaxFailedAccessAttempts = 3,
            LockoutDuration = TimeSpan.FromMinutes(10),
            InvitationLifetime = TimeSpan.FromHours(12),
            PasswordResetTokenLifetime = TimeSpan.FromMinutes(30)
        };
        IdentityConfiguration.ConfigureIdentityOptions(identityOptions, configured);
        IdentityConfiguration.ConfigurePasswordResetTokenOptions(tokenOptions, configured);
        Assert.Equal(3, identityOptions.Lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(10), identityOptions.Lockout.DefaultLockoutTimeSpan);
        Assert.Equal(TimeSpan.FromMinutes(30), tokenOptions.TokenLifespan);

        var provider = new EphemeralDataProtectionProvider();
        var envelopeProtector = new IdentityMessageEnvelopeProtector(
            provider.CreateProtector(IdentityDataProtectionPurposes.MessageDeliveryEnvelope));
        var cookieProtector = provider.CreateProtector(IdentityDataProtectionPurposes.DashboardCookieScheme);
        var encrypted = envelopeProtector.Protect("invitation-code");

        Assert.NotEqual("invitation-code", encrypted);
        Assert.Equal("invitation-code", envelopeProtector.Unprotect(encrypted));
        Assert.Throws<CryptographicException>(() => cookieProtector.Unprotect(encrypted));
    }

    [Fact]
    public void Configured_key_ring_is_persisted_encrypted_and_reused_by_a_second_provider()
    {
        var root = Path.Combine(Path.GetTempPath(), $"justina-data-protection-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var keyRingPath = Path.Combine(root, "keys");
        Directory.CreateDirectory(keyRingPath);
        var certificatePath = Path.Combine(root, "key-ring-certificate.pfx");
        const string certificatePassword = "justina-test-only";
        const string plaintext = "invitation-secret-for-test";

        try
        {
            var testCertificatePath = Path.Combine(
                AppContext.BaseDirectory,
                "TestCertificates",
                "JustinaDataProtectionTest.pfx");
            File.Copy(testCertificatePath, certificatePath);

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"{JustinaDataProtectionOptions.SectionName}:KeyRingPath"] = keyRingPath,
                    [$"{JustinaDataProtectionOptions.SectionName}:CertificatePath"] = certificatePath,
                    [$"{JustinaDataProtectionOptions.SectionName}:CertificatePassword"] = certificatePassword
                })
                .Build();

            string protectedEnvelope;
            using (var firstProvider = CreateDataProtectionProvider(configuration))
            {
                protectedEnvelope = firstProvider.GetRequiredService<IdentityMessageEnvelopeProtector>().Protect(plaintext);
                var keyFile = Assert.Single(Directory.GetFiles(keyRingPath, "*.xml"));
                Assert.DoesNotContain(plaintext, File.ReadAllText(keyFile), StringComparison.Ordinal);
            }

            using var secondProvider = CreateDataProtectionProvider(configuration);
            Assert.Equal(
                plaintext,
                secondProvider.GetRequiredService<IdentityMessageEnvelopeProtector>().Unprotect(protectedEnvelope));

            var cookieProtector = secondProvider.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector(IdentityDataProtectionPurposes.DashboardCookieScheme);
            Assert.Throws<CryptographicException>(() => cookieProtector.Unprotect(protectedEnvelope));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static JustinaDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .Options;
        return new JustinaDbContext(options);
    }

    private static ServiceProvider CreateDataProtectionProvider(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        IdentityConfiguration.AddJustinaDataProtection(services, configuration);
        return services.BuildServiceProvider();
    }

    private static bool IsUniqueIndex(IEntityType entityType, string propertyName) =>
        entityType.GetIndexes().Any(index => index.IsUnique && index.Properties.Any(property => property.Name == propertyName));
}
