using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022021622_NotificationPersistence : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "ak_auth_sessions_id_user_id_audience",
            schema: "justina",
            table: "auth_sessions",
            columns: new[] { "id", "user_id", "audience" });

        migrationBuilder.CreateTable(
            name: "notification_preferences",
            schema: "justina",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                audience = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                origin = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                channel = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_preferences", x => new { x.user_id, x.audience, x.origin, x.event_type, x.channel });
                table.CheckConstraint("ck_notification_preferences_audience_channel", "audience IN ('internal', 'partner') AND (channel = 'push' OR (channel = 'teams' AND audience = 'internal'))");
                table.CheckConstraint("ck_notification_preferences_codes", "event_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$' AND origin ~ '^https://[^/]+$'");
                table.CheckConstraint("ck_notification_preferences_times", "updated_at >= created_at AND version > 0");
                table.ForeignKey(
                    name: "fk_notification_preferences_identity_users_user_id",
                    column: x => x.user_id,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "push_subscriptions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                audience = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                origin = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                endpoint_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                protected_endpoint = table.Column<string>(type: "text", nullable: false),
                p256dh = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                protected_auth = table.Column<string>(type: "text", nullable: false),
                vapid_key_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                auth_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                expiration_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_push_subscriptions", x => x.id);
                table.UniqueConstraint("ak_push_subscriptions_id_user_id_audience_origin", x => new { x.id, x.user_id, x.audience, x.origin });
                table.CheckConstraint("ck_push_subscriptions_audience_state", "audience IN ('internal', 'partner') AND state IN ('active', 'revoked', 'expired')");
                table.CheckConstraint("ck_push_subscriptions_material", "endpoint_hash ~ '^[0-9a-f]{64}$' AND length(protected_endpoint) > 0 AND length(protected_auth) > 0 AND length(p256dh) BETWEEN 1 AND 256 AND vapid_key_id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$'");
                table.CheckConstraint("ck_push_subscriptions_origin", "origin ~ '^https://[^/]+$'");
                table.CheckConstraint("ck_push_subscriptions_times", "(expiration_time IS NULL OR expiration_time > created_at) AND updated_at >= created_at AND (revoked_at IS NULL OR revoked_at >= created_at) AND ((state = 'revoked' AND revoked_at IS NOT NULL) OR (state <> 'revoked' AND revoked_at IS NULL))");
                table.CheckConstraint("ck_push_subscriptions_version", "version > 0");
                table.ForeignKey(
                    name: "fk_push_subscriptions_auth_sessions_binding",
                    columns: x => new { x.auth_session_id, x.user_id, x.audience },
                    principalSchema: "justina",
                    principalTable: "auth_sessions",
                    principalColumns: new[] { "id", "user_id", "audience" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_push_subscriptions_identity_users_user_id",
                    column: x => x.user_id,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "notifications",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                event_id = table.Column<Guid>(type: "uuid", nullable: false),
                recipient_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                subscription_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                audience = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                origin = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                channel = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                attempt_count = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_failure_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notifications", x => x.id);
                table.CheckConstraint("ck_notifications_accepted_at", "(status = 'accepted' AND accepted_at IS NOT NULL AND next_attempt_at IS NULL) OR (status <> 'accepted' AND accepted_at IS NULL)");
                table.CheckConstraint("ck_notifications_attempts_version", "attempt_count >= 0 AND version > 0");
                table.CheckConstraint("ck_notifications_audience_channel_subscription", "audience IN ('internal', 'partner') AND ((channel = 'push' AND subscription_id IS NOT NULL) OR (channel = 'teams' AND audience = 'internal' AND subscription_id IS NULL))");
                table.CheckConstraint("ck_notifications_codes", "origin ~ '^https://[^/]+$' AND (last_failure_code IS NULL OR last_failure_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$')");
                table.CheckConstraint("ck_notifications_status", "status IN ('pending', 'processing', 'accepted', 'unknown', 'failed', 'expired')");
                table.CheckConstraint("ck_notifications_times", "expires_at > created_at AND updated_at >= created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) AND (next_attempt_at IS NULL OR next_attempt_at >= created_at) AND (accepted_at IS NULL OR accepted_at >= created_at)");
                table.ForeignKey(
                    name: "fk_notifications_attendance_events_event_id",
                    column: x => x.event_id,
                    principalSchema: "justina",
                    principalTable: "attendance_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_notifications_identity_users_created_by_user_id",
                    column: x => x.created_by_user_id,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_notifications_identity_users_recipient_user_id",
                    column: x => x.recipient_user_id,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_notifications_push_subscriptions_recipient_audience_origin",
                    columns: x => new { x.subscription_id, x.recipient_user_id, x.audience, x.origin },
                    principalSchema: "justina",
                    principalTable: "push_subscriptions",
                    principalColumns: new[] { "id", "user_id", "audience", "origin" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "notification_delivery_attempts",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                notification_id = table.Column<Guid>(type: "uuid", nullable: false),
                attempt_number = table.Column<int>(type: "integer", nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                failure_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_delivery_attempts", x => x.id);
                table.CheckConstraint("ck_notification_delivery_attempts_status", "status IN ('started', 'accepted', 'unknown', 'failed')");
                table.CheckConstraint("ck_notification_delivery_attempts_times", "attempt_number > 0 AND version > 0 AND ((status = 'started' AND completed_at IS NULL) OR (status <> 'started' AND completed_at IS NOT NULL)) AND (completed_at IS NULL OR completed_at >= started_at) AND (failure_code IS NULL OR failure_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$') AND (status <> 'accepted' OR failure_code IS NULL)");
                table.ForeignKey(
                    name: "fk_notification_delivery_attempts_notifications_notification_id",
                    column: x => x.notification_id,
                    principalSchema: "justina",
                    principalTable: "notifications",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ux_notification_delivery_attempts_notification_number",
            schema: "justina",
            table: "notification_delivery_attempts",
            columns: new[] { "notification_id", "attempt_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_notifications_created_by_user_id",
            schema: "justina",
            table: "notifications",
            column: "created_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_due",
            schema: "justina",
            table: "notifications",
            columns: new[] { "status", "next_attempt_at" },
            filter: "status IN ('pending', 'unknown')");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_recipient_created_at",
            schema: "justina",
            table: "notifications",
            columns: new[] { "recipient_user_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_notifications_subscription_binding",
            schema: "justina",
            table: "notifications",
            columns: new[] { "subscription_id", "recipient_user_id", "audience", "origin" });

        migrationBuilder.CreateIndex(
            name: "ux_notifications_event_recipient_channel_without_subscription",
            schema: "justina",
            table: "notifications",
            columns: new[] { "event_id", "recipient_user_id", "channel" },
            unique: true,
            filter: "subscription_id IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_notifications_event_recipient_subscription_channel",
            schema: "justina",
            table: "notifications",
            columns: new[] { "event_id", "recipient_user_id", "subscription_id", "channel" },
            unique: true,
            filter: "subscription_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_push_subscriptions_auth_session_binding",
            schema: "justina",
            table: "push_subscriptions",
            columns: new[] { "auth_session_id", "user_id", "audience" });

        migrationBuilder.CreateIndex(
            name: "ix_push_subscriptions_owner_state",
            schema: "justina",
            table: "push_subscriptions",
            columns: new[] { "user_id", "audience", "origin", "state" });

        migrationBuilder.CreateIndex(
            name: "ux_push_subscriptions_active_endpoint_hash",
            schema: "justina",
            table: "push_subscriptions",
            column: "endpoint_hash",
            unique: true,
            filter: "state = 'active'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "notification_delivery_attempts",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "notification_preferences",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "notifications",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "push_subscriptions",
            schema: "justina");

        migrationBuilder.DropUniqueConstraint(
            name: "ak_auth_sessions_id_user_id_audience",
            schema: "justina",
            table: "auth_sessions");
    }
}
