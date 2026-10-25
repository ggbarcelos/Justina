using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Notifications;

internal static class NotificationConfiguration
{
    public static void ConfigureModel(ModelBuilder modelBuilder, string schema)
    {
        ConfigurePushSubscription(modelBuilder, schema);
        ConfigurePreference(modelBuilder, schema);
        ConfigureNotification(modelBuilder, schema);
        ConfigureDeliveryAttempt(modelBuilder, schema);
    }

    private static void ConfigurePushSubscription(ModelBuilder modelBuilder, string schema)
    {
        modelBuilder.Entity<AuthSession>()
            .HasAlternateKey(item => new { item.Id, item.UserId, item.Audience })
            .HasName("ak_auth_sessions_id_user_id_audience");

        var subscription = modelBuilder.Entity<PushSubscription>();
        subscription.ToTable("push_subscriptions", schema, table =>
        {
            table.HasCheckConstraint("ck_push_subscriptions_audience_state",
                "audience IN ('internal', 'partner') AND state IN ('active', 'revoked', 'expired')");
            table.HasCheckConstraint("ck_push_subscriptions_material",
                "endpoint_hash ~ '^[0-9a-f]{64}$' AND length(protected_endpoint) > 0 AND length(protected_auth) > 0 " +
                "AND length(p256dh) BETWEEN 1 AND 256 AND vapid_key_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$'");
            table.HasCheckConstraint("ck_push_subscriptions_origin",
                "origin ~ '^https://[^/]+$'");
            table.HasCheckConstraint("ck_push_subscriptions_times",
                "(expiration_time IS NULL OR expiration_time > created_at) AND updated_at >= created_at " +
                "AND (revoked_at IS NULL OR revoked_at >= created_at) " +
                "AND ((state = 'revoked' AND revoked_at IS NOT NULL) OR (state <> 'revoked' AND revoked_at IS NULL))");
            table.HasCheckConstraint("ck_push_subscriptions_version", "version > 0");
        });
        subscription.HasKey(item => item.Id).HasName("pk_push_subscriptions");
        subscription.HasAlternateKey(item => new { item.Id, item.UserId, item.Audience, item.Origin })
            .HasName("ak_push_subscriptions_id_user_id_audience_origin");
        subscription.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        subscription.Property(item => item.UserId).HasColumnName("user_id");
        subscription.Property(item => item.Audience).HasColumnName("audience").HasMaxLength(24).IsRequired();
        subscription.Property(item => item.Origin).HasColumnName("origin").HasMaxLength(255).IsRequired();
        subscription.Property(item => item.EndpointHash).HasColumnName("endpoint_hash").HasMaxLength(64).IsRequired();
        subscription.Property(item => item.ProtectedEndpoint).HasColumnName("protected_endpoint").IsRequired();
        subscription.Property(item => item.P256dh).HasColumnName("p256dh").HasMaxLength(256).IsRequired();
        subscription.Property(item => item.ProtectedAuth).HasColumnName("protected_auth").IsRequired();
        subscription.Property(item => item.VapidKeyId).HasColumnName("vapid_key_id").HasMaxLength(128).IsRequired();
        subscription.Property(item => item.AuthSessionId).HasColumnName("auth_session_id");
        subscription.Property(item => item.ExpirationTime).HasColumnName("expiration_time");
        subscription.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        subscription.Property(item => item.CreatedAt).HasColumnName("created_at");
        subscription.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        subscription.Property(item => item.RevokedAt).HasColumnName("revoked_at");
        subscription.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
        subscription.HasIndex(item => item.EndpointHash)
            .IsUnique()
            .HasFilter("state = 'active'")
            .HasDatabaseName("ux_push_subscriptions_active_endpoint_hash");
        subscription.HasIndex(item => new { item.UserId, item.Audience, item.Origin, item.State })
            .HasDatabaseName("ix_push_subscriptions_owner_state");
        subscription.HasIndex(item => new { item.AuthSessionId, item.UserId, item.Audience })
            .HasDatabaseName("ix_push_subscriptions_auth_session_binding");
        subscription.HasOne<AppIdentityUser>()
            .WithMany()
            .HasForeignKey(item => item.UserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_push_subscriptions_identity_users_user_id");
        subscription.HasOne<AuthSession>()
            .WithMany()
            .HasForeignKey(item => new { item.AuthSessionId, item.UserId, item.Audience })
            .HasPrincipalKey(item => new { item.Id, item.UserId, item.Audience })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_push_subscriptions_auth_sessions_binding");
    }

    private static void ConfigurePreference(ModelBuilder modelBuilder, string schema)
    {
        var preference = modelBuilder.Entity<NotificationPreference>();
        preference.ToTable("notification_preferences", schema, table =>
        {
            table.HasCheckConstraint("ck_notification_preferences_audience_channel",
                "audience IN ('internal', 'partner') AND (channel = 'push' OR (channel = 'teams' AND audience = 'internal'))");
            table.HasCheckConstraint("ck_notification_preferences_codes",
                "event_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$' AND origin ~ '^https://[^/]+$'");
            table.HasCheckConstraint("ck_notification_preferences_times",
                "updated_at >= created_at AND version > 0");
        });
        preference.HasKey(item => new { item.UserId, item.Audience, item.Origin, item.EventType, item.Channel })
            .HasName("pk_notification_preferences");
        preference.Property(item => item.UserId).HasColumnName("user_id");
        preference.Property(item => item.Audience).HasColumnName("audience").HasMaxLength(24).IsRequired();
        preference.Property(item => item.Origin).HasColumnName("origin").HasMaxLength(255).IsRequired();
        preference.Property(item => item.EventType).HasColumnName("event_type").HasMaxLength(100).IsRequired();
        preference.Property(item => item.Channel).HasColumnName("channel").HasMaxLength(24).IsRequired();
        preference.Property(item => item.IsEnabled).HasColumnName("is_enabled");
        preference.Property(item => item.CreatedAt).HasColumnName("created_at");
        preference.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        preference.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
        preference.HasOne<AppIdentityUser>()
            .WithMany()
            .HasForeignKey(item => item.UserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_notification_preferences_identity_users_user_id");
    }

    private static void ConfigureNotification(ModelBuilder modelBuilder, string schema)
    {
        var notification = modelBuilder.Entity<Notification>();
        notification.ToTable("notifications", schema, table =>
        {
            table.HasCheckConstraint("ck_notifications_audience_channel_subscription",
                "audience IN ('internal', 'partner') AND " +
                "((channel = 'push' AND subscription_id IS NOT NULL) OR " +
                "(channel = 'teams' AND audience = 'internal' AND subscription_id IS NULL))");
            table.HasCheckConstraint("ck_notifications_status",
                "status IN ('pending', 'processing', 'accepted', 'unknown', 'failed', 'expired')");
            table.HasCheckConstraint("ck_notifications_codes",
                "origin ~ '^https://[^/]+$' AND (last_failure_code IS NULL OR last_failure_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$')");
            table.HasCheckConstraint("ck_notifications_attempts_version",
                "attempt_count >= 0 AND version > 0");
            table.HasCheckConstraint("ck_notifications_times",
                "expires_at > created_at AND updated_at >= created_at " +
                "AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) " +
                "AND (next_attempt_at IS NULL OR next_attempt_at >= created_at) " +
                "AND (accepted_at IS NULL OR accepted_at >= created_at)");
            table.HasCheckConstraint("ck_notifications_accepted_at",
                "(status = 'accepted' AND accepted_at IS NOT NULL AND next_attempt_at IS NULL) OR " +
                "(status <> 'accepted' AND accepted_at IS NULL)");
        });
        notification.HasKey(item => item.Id).HasName("pk_notifications");
        notification.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        notification.Property(item => item.EventId).HasColumnName("event_id");
        notification.Property(item => item.RecipientUserId).HasColumnName("recipient_user_id");
        notification.Property(item => item.SubscriptionId).HasColumnName("subscription_id");
        notification.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
        notification.Property(item => item.Audience).HasColumnName("audience").HasMaxLength(24).IsRequired();
        notification.Property(item => item.Origin).HasColumnName("origin").HasMaxLength(255).IsRequired();
        notification.Property(item => item.Channel).HasColumnName("channel").HasMaxLength(24).IsRequired();
        notification.Property(item => item.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
        notification.Property(item => item.AttemptCount).HasColumnName("attempt_count");
        notification.Property(item => item.CreatedAt).HasColumnName("created_at");
        notification.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        notification.Property(item => item.LastAttemptAt).HasColumnName("last_attempt_at");
        notification.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at");
        notification.Property(item => item.ExpiresAt).HasColumnName("expires_at");
        notification.Property(item => item.AcceptedAt).HasColumnName("accepted_at");
        notification.Property(item => item.LastFailureCode).HasColumnName("last_failure_code").HasMaxLength(100);
        notification.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
        notification.HasIndex(item => new { item.EventId, item.RecipientUserId, item.SubscriptionId, item.Channel })
            .IsUnique()
            .HasFilter("subscription_id IS NOT NULL")
            .HasDatabaseName("ux_notifications_event_recipient_subscription_channel");
        notification.HasIndex(item => new { item.EventId, item.RecipientUserId, item.Channel })
            .IsUnique()
            .HasFilter("subscription_id IS NULL")
            .HasDatabaseName("ux_notifications_event_recipient_channel_without_subscription");
        notification.HasIndex(item => new { item.Status, item.NextAttemptAt })
            .HasFilter("status IN ('pending', 'unknown')")
            .HasDatabaseName("ix_notifications_due");
        notification.HasIndex(item => new { item.RecipientUserId, item.CreatedAt })
            .HasDatabaseName("ix_notifications_recipient_created_at");
        notification.HasIndex(item => new { item.SubscriptionId, item.RecipientUserId, item.Audience, item.Origin })
            .HasDatabaseName("ix_notifications_subscription_binding");
        notification.HasOne<AttendanceEvent>()
            .WithMany()
            .HasForeignKey(item => item.EventId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_notifications_attendance_events_event_id");
        notification.HasOne<AppIdentityUser>()
            .WithMany()
            .HasForeignKey(item => item.RecipientUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_notifications_identity_users_recipient_user_id");
        notification.HasOne<AppIdentityUser>()
            .WithMany()
            .HasForeignKey(item => item.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_notifications_identity_users_created_by_user_id");
        notification.HasOne<PushSubscription>()
            .WithMany()
            .HasForeignKey(item => new { item.SubscriptionId, item.RecipientUserId, item.Audience, item.Origin })
            .HasPrincipalKey(item => new { item.Id, item.UserId, item.Audience, item.Origin })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_notifications_push_subscriptions_recipient_audience_origin");
    }

    private static void ConfigureDeliveryAttempt(ModelBuilder modelBuilder, string schema)
    {
        var attempt = modelBuilder.Entity<DeliveryAttempt>();
        attempt.ToTable("notification_delivery_attempts", schema, table =>
        {
            table.HasCheckConstraint("ck_notification_delivery_attempts_status",
                "status IN ('started', 'accepted', 'unknown', 'failed')");
            table.HasCheckConstraint("ck_notification_delivery_attempts_times",
                "attempt_number > 0 AND version > 0 AND " +
                "((status = 'started' AND completed_at IS NULL) OR (status <> 'started' AND completed_at IS NOT NULL)) " +
                "AND (completed_at IS NULL OR completed_at >= started_at) " +
                "AND (failure_code IS NULL OR failure_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$') " +
                "AND (status <> 'accepted' OR failure_code IS NULL)");
        });
        attempt.HasKey(item => item.Id).HasName("pk_notification_delivery_attempts");
        attempt.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        attempt.Property(item => item.NotificationId).HasColumnName("notification_id");
        attempt.Property(item => item.AttemptNumber).HasColumnName("attempt_number");
        attempt.Property(item => item.StartedAt).HasColumnName("started_at");
        attempt.Property(item => item.CompletedAt).HasColumnName("completed_at");
        attempt.Property(item => item.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
        attempt.Property(item => item.FailureCode).HasColumnName("failure_code").HasMaxLength(100);
        attempt.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
        attempt.HasIndex(item => new { item.NotificationId, item.AttemptNumber })
            .IsUnique()
            .HasDatabaseName("ux_notification_delivery_attempts_notification_number");
        attempt.HasOne<Notification>()
            .WithMany()
            .HasForeignKey(item => item.NotificationId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_notification_delivery_attempts_notifications_notification_id");
    }
}
