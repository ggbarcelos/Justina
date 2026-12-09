using System.Security.Cryptography.X509Certificates;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Justina.Api.Infrastructure.Identity;

public sealed class IdentitySecurityOptions
{
    public const string SectionName = "Identity";

    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromHours(8);
    public TimeSpan PasswordSessionLifetime { get; set; } = TimeSpan.FromDays(30);
    public int MaxFailedAccessAttempts { get; set; } = 5;
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan InvitationLifetime { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan PasswordResetTokenLifetime { get; set; } = TimeSpan.FromHours(1);
}

public sealed class JustinaDataProtectionOptions
{
    public const string SectionName = "DataProtection";

    public string KeyRingPath { get; set; } = string.Empty;
    public string CertificatePath { get; set; } = string.Empty;
    public string CertificatePassword { get; set; } = string.Empty;
}

public sealed class IdentityMessageEnvelopeProtector(IDataProtector protector)
{
    public string Protect(string message) => protector.Protect(message);

    public string Unprotect(string protectedMessage) => protector.Unprotect(protectedMessage);
}

public static class IdentityConfiguration
{
    public static IServiceCollection AddJustinaIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddJustinaDataProtection(configuration);

        var identitySection = configuration.GetSection(IdentitySecurityOptions.SectionName);
        var identitySettings = identitySection.Get<IdentitySecurityOptions>() ?? new IdentitySecurityOptions();

        services.AddOptions<IdentitySecurityOptions>()
            .Bind(identitySection)
            .Validate(HasValidIdentitySettings, "Identity lifetime and lockout settings must be positive.")
            .ValidateOnStart();

        services.AddOptions<PartnerAccessCodeOptions>()
            .Bind(configuration.GetSection(PartnerAccessCodeOptions.SectionName))
            .Validate(PartnerAccessCodeOptions.IsValid, "Partner access code settings must include a 256-bit HMAC key and positive limits.")
            .ValidateOnStart();

        services.AddIdentityCore<AppIdentityUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<JustinaDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();

        services.Configure<IdentityOptions>(options => ConfigureIdentityOptions(options, identitySettings));
        services.Configure<DataProtectionTokenProviderOptions>(options => ConfigurePasswordResetTokenOptions(options, identitySettings));
        services.AddSingleton<PartnerAccessCodeHasher>();
        services.AddScoped<PartnerAccessCodeRateLimiter>();
        services.AddScoped<HostIdentityAdapter>();

        return services;
    }

    public static void ConfigureIdentityOptions(IdentityOptions options, IdentitySecurityOptions settings)
    {
        options.User.RequireUniqueEmail = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = settings.MaxFailedAccessAttempts;
        options.Lockout.DefaultLockoutTimeSpan = settings.LockoutDuration;
    }

    public static void ConfigurePasswordResetTokenOptions(
        DataProtectionTokenProviderOptions options,
        IdentitySecurityOptions settings) => options.TokenLifespan = settings.PasswordResetTokenLifetime;

    public static IServiceCollection AddJustinaDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(JustinaDataProtectionOptions.SectionName).Get<JustinaDataProtectionOptions>()
            ?? new JustinaDataProtectionOptions();

        if (string.IsNullOrWhiteSpace(settings.KeyRingPath) || !Path.IsPathRooted(settings.KeyRingPath))
        {
            throw new InvalidOperationException("DataProtection:KeyRingPath must be configured as an absolute persistent path.");
        }

        if (string.IsNullOrWhiteSpace(settings.CertificatePath) || !File.Exists(settings.CertificatePath))
        {
            throw new InvalidOperationException("DataProtection:CertificatePath must point to the configured key-ring certificate.");
        }

        if (string.IsNullOrEmpty(settings.CertificatePassword))
        {
            throw new InvalidOperationException("DataProtection:CertificatePassword must be configured.");
        }

        var certificate = X509CertificateLoader.LoadPkcs12FromFile(
            settings.CertificatePath,
            settings.CertificatePassword);
        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new InvalidOperationException("The Data Protection certificate must include its private key.");
        }

        services.AddDataProtection()
            .SetApplicationName("Justina")
            .PersistKeysToFileSystem(new DirectoryInfo(settings.KeyRingPath))
            .ProtectKeysWithCertificate(certificate);

        services.AddSingleton(provider => new IdentityMessageEnvelopeProtector(
            provider.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector(IdentityDataProtectionPurposes.MessageDeliveryEnvelope)));

        return services;
    }

    internal static void ConfigureModel(ModelBuilder modelBuilder, string schema)
    {
        modelBuilder.Entity<AppIdentityUser>(user =>
        {
            user.ToTable("identity_users", schema, table => table.HasCheckConstraint(
                "ck_identity_users_admin_user_id",
                "admin_user_id <> '00000000-0000-0000-0000-000000000000'"));
            user.Property(item => item.AdminUserId).HasColumnName("admin_user_id").IsRequired();
            user.Property(item => item.NormalizedEmail).HasColumnName("normalized_email").IsRequired().HasMaxLength(256);
            user.HasIndex(item => item.NormalizedEmail)
                .IsUnique()
                .HasDatabaseName("ux_identity_users_normalized_email");
            user.HasIndex(item => item.AdminUserId)
                .IsUnique()
                .HasDatabaseName("ux_identity_users_admin_user_id");
        });

        modelBuilder.Entity<IdentityRole<Guid>>().ToTable("identity_roles", schema);
        modelBuilder.Entity<IdentityUserRole<Guid>>().ToTable("identity_user_roles", schema);
        modelBuilder.Entity<IdentityUserClaim<Guid>>().ToTable("identity_user_claims", schema);
        modelBuilder.Entity<IdentityUserLogin<Guid>>().ToTable("identity_user_logins", schema);
        modelBuilder.Entity<IdentityRoleClaim<Guid>>().ToTable("identity_role_claims", schema);
        modelBuilder.Entity<IdentityUserToken<Guid>>().ToTable("identity_user_tokens", schema);

        modelBuilder.Entity<InternalAccountInvitation>(invitation =>
        {
            invitation.ToTable("account_invitations", schema, table =>
            {
                table.HasCheckConstraint("ck_account_invitations_revision", "revision > 0 AND version > 0");
                table.HasCheckConstraint("ck_account_invitations_times", "expires_at > created_at AND (consumed_at IS NULL OR consumed_at >= created_at) AND (revoked_at IS NULL OR revoked_at >= created_at)");
                table.HasCheckConstraint("ck_account_invitations_terminal_state", "consumed_at IS NULL OR revoked_at IS NULL");
                table.HasCheckConstraint("ck_account_invitations_digest", "token_digest ~ '^[0-9a-f]{64}$'");
            });
            invitation.HasKey(item => item.Id).HasName("pk_account_invitations");
            invitation.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            invitation.Property(item => item.UserId).HasColumnName("user_id");
            invitation.Property(item => item.Purpose).HasColumnName("purpose").HasMaxLength(64).IsRequired();
            invitation.Property(item => item.Revision).HasColumnName("revision");
            invitation.Property(item => item.TokenDigest).HasColumnName("token_digest").HasMaxLength(64).IsRequired();
            invitation.Property(item => item.CreatedAt).HasColumnName("created_at");
            invitation.Property(item => item.ExpiresAt).HasColumnName("expires_at");
            invitation.Property(item => item.ConsumedAt).HasColumnName("consumed_at");
            invitation.Property(item => item.RevokedAt).HasColumnName("revoked_at");
            invitation.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            invitation.HasIndex(item => new { item.UserId, item.Purpose, item.Revision })
                .IsUnique()
                .HasDatabaseName("ux_account_invitations_revision");
            invitation.HasIndex(item => new { item.UserId, item.Purpose })
                .IsUnique()
                .HasFilter("consumed_at IS NULL AND revoked_at IS NULL")
                .HasDatabaseName("ux_account_invitations_open");
        });

        modelBuilder.Entity<AuthSession>(session =>
        {
            session.ToTable("auth_sessions", schema, table =>
            {
                table.HasCheckConstraint("ck_auth_sessions_audience", "(audience = 'internal' AND partner_id IS NULL) OR (audience = 'partner' AND partner_id IS NOT NULL)");
                table.HasCheckConstraint("ck_auth_sessions_times", "expires_at > created_at AND (revoked_at IS NULL OR revoked_at >= created_at)");
                table.HasCheckConstraint("ck_auth_sessions_version", "version > 0");
            });
            session.HasKey(item => item.Id).HasName("pk_auth_sessions");
            session.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            session.Property(item => item.UserId).HasColumnName("user_id");
            session.Property(item => item.PartnerId).HasColumnName("partner_id");
            session.Property(item => item.Audience).HasColumnName("audience").HasMaxLength(24).IsRequired();
            session.Property(item => item.CreatedAt).HasColumnName("created_at");
            session.Property(item => item.ExpiresAt).HasColumnName("expires_at");
            session.Property(item => item.RevokedAt).HasColumnName("revoked_at");
            session.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            session.HasIndex(item => new { item.UserId, item.ExpiresAt })
                .HasFilter("revoked_at IS NULL")
                .HasDatabaseName("ix_auth_sessions_active_user");
            session.HasIndex(item => item.ExpiresAt).HasDatabaseName("ix_auth_sessions_expiry");
        });

        modelBuilder.Entity<BootstrapState>(state =>
        {
            state.ToTable("bootstrap_state", schema, table => table.HasCheckConstraint("ck_bootstrap_state_singleton", "id = 1 AND version > 0"));
            state.HasKey(item => item.Id).HasName("pk_bootstrap_state");
            state.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            state.Property(item => item.AdminUserId).HasColumnName("admin_user_id");
            state.Property(item => item.ActorCode).HasColumnName("actor_code").HasMaxLength(64).IsRequired();
            state.Property(item => item.CompletedAt).HasColumnName("completed_at");
            state.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
        });

        modelBuilder.Entity<IdentityMessageDelivery>(delivery =>
        {
            delivery.ToTable("identity_message_deliveries", schema, table =>
            {
                table.HasCheckConstraint("ck_identity_message_deliveries_attempts", "attempt_count >= 0 AND version > 0");
                table.HasCheckConstraint("ck_identity_message_deliveries_times", "expires_at > created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) AND (accepted_at IS NULL OR accepted_at >= created_at) AND (expired_at IS NULL OR expired_at >= expires_at) AND (cancelled_at IS NULL OR cancelled_at >= created_at)");
                table.HasCheckConstraint("ck_identity_message_deliveries_terminal_state", "(accepted_at IS NULL OR expired_at IS NULL) AND (accepted_at IS NULL OR cancelled_at IS NULL) AND (expired_at IS NULL OR cancelled_at IS NULL)");
                table.HasCheckConstraint("ck_identity_message_deliveries_envelope", "(accepted_at IS NULL AND expired_at IS NULL AND cancelled_at IS NULL) OR protected_envelope IS NULL");
            });
            delivery.HasKey(item => item.Id).HasName("pk_identity_message_deliveries");
            delivery.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            delivery.Property(item => item.UserId).HasColumnName("user_id");
            delivery.Property(item => item.Purpose).HasColumnName("purpose").HasMaxLength(64).IsRequired();
            delivery.Property(item => item.RecipientEmail).HasColumnName("recipient_email").HasMaxLength(320).IsRequired();
            delivery.Property(item => item.ProtectedEnvelope).HasColumnName("protected_envelope").HasColumnType("text");
            delivery.Property(item => item.AttemptCount).HasColumnName("attempt_count");
            delivery.Property(item => item.CreatedAt).HasColumnName("created_at");
            delivery.Property(item => item.ExpiresAt).HasColumnName("expires_at");
            delivery.Property(item => item.LastAttemptAt).HasColumnName("last_attempt_at");
            delivery.Property(item => item.AcceptedAt).HasColumnName("accepted_at");
            delivery.Property(item => item.ExpiredAt).HasColumnName("expired_at");
            delivery.Property(item => item.CancelledAt).HasColumnName("cancelled_at");
            delivery.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            delivery.HasIndex(item => new { item.ExpiresAt, item.CreatedAt })
                .HasFilter("accepted_at IS NULL AND expired_at IS NULL")
                .HasDatabaseName("ix_identity_message_deliveries_pending");
        });

        modelBuilder.Entity<PartnerAccessCode>(code =>
        {
            code.ToTable("partner_access_codes", schema, table =>
            {
                table.HasCheckConstraint(
                    "ck_partner_access_codes_attempts",
                    "max_failed_attempts > 0 AND failed_attempts >= 0 AND failed_attempts <= max_failed_attempts AND ((failed_attempts = 0 AND last_failed_at IS NULL) OR (failed_attempts > 0 AND last_failed_at IS NOT NULL)) AND version > 0");
                table.HasCheckConstraint(
                    "ck_partner_access_codes_times",
                    "expires_at > issued_at AND (consumed_at IS NULL OR consumed_at >= issued_at) AND (revoked_at IS NULL OR revoked_at >= issued_at)");
                table.HasCheckConstraint("ck_partner_access_codes_terminal_state", "consumed_at IS NULL OR revoked_at IS NULL");
                table.HasCheckConstraint("ck_access_codes_scope", "(partner_id IS NULL) = (contact_id IS NULL)");
                table.HasCheckConstraint("ck_partner_access_codes_digest", "hmac_digest ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("ck_partner_access_codes_normalized_email", "length(normalized_email) BETWEEN 3 AND 320");
            });
            code.HasKey(item => item.Id).HasName("pk_partner_access_codes");
            code.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            code.Property(item => item.UserId).HasColumnName("user_id");
            code.Property(item => item.PartnerId).HasColumnName("partner_id");
            code.Property(item => item.ContactId).HasColumnName("contact_id");
            code.Property(item => item.NormalizedEmail).HasColumnName("normalized_email").HasMaxLength(320).IsRequired();
            code.Property(item => item.HmacDigest).HasColumnName("hmac_digest").HasMaxLength(64).IsRequired();
            code.Property(item => item.IssuedAt).HasColumnName("issued_at");
            code.Property(item => item.ExpiresAt).HasColumnName("expires_at");
            code.Property(item => item.FailedAttempts).HasColumnName("failed_attempts");
            code.Property(item => item.MaxFailedAttempts).HasColumnName("max_failed_attempts");
            code.Property(item => item.LastFailedAt).HasColumnName("last_failed_at");
            code.Property(item => item.ConsumedAt).HasColumnName("consumed_at");
            code.Property(item => item.RevokedAt).HasColumnName("revoked_at");
            code.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            code.HasIndex(item => item.UserId)
                .IsUnique()
                .HasFilter("consumed_at IS NULL AND revoked_at IS NULL")
                .HasDatabaseName("ux_partner_access_codes_open_user");
            code.HasIndex(item => new { item.NormalizedEmail, item.IssuedAt })
                .HasDatabaseName("ix_partner_access_codes_email_issued");
            code.HasOne<AppIdentityUser>()
                .WithMany()
                .HasForeignKey(item => item.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_partner_access_codes_identity_users_user_id");
            code.HasOne<PartnerContactEntity>()
                .WithMany()
                .HasForeignKey(item => new { item.ContactId, item.PartnerId })
                .HasPrincipalKey(item => new { item.Id, item.PartnerId })
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_partner_access_codes_partner_contacts_contact_partner");
        });

        modelBuilder.Entity<IdentityRateLimitBucket>(bucket =>
        {
            bucket.ToTable("identity_rate_limit_buckets", schema, table =>
                table.HasCheckConstraint("ck_identity_rate_limit_buckets_count", "count > 0"));
            bucket.HasKey(item => item.BucketKey).HasName("pk_identity_rate_limit_buckets");
            bucket.Property(item => item.BucketKey).HasColumnName("bucket_key").HasMaxLength(64).IsRequired();
            bucket.Property(item => item.Count).HasColumnName("count");
            bucket.Property(item => item.WindowEndsAt).HasColumnName("window_ends_at");
            bucket.HasIndex(item => item.WindowEndsAt)
                .HasDatabaseName("ix_identity_rate_limit_buckets_expiry");
        });
    }

    private static bool HasValidIdentitySettings(IdentitySecurityOptions options) =>
        options.SessionLifetime > TimeSpan.Zero &&
        options.PasswordSessionLifetime > options.SessionLifetime &&
        options.MaxFailedAccessAttempts > 0 &&
        options.LockoutDuration > TimeSpan.Zero &&
        options.InvitationLifetime > TimeSpan.Zero &&
        options.PasswordResetTokenLifetime > TimeSpan.Zero;
}
