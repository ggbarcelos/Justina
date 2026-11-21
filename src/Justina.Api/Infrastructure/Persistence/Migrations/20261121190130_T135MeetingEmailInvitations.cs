using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261121190130_T135MeetingEmailInvitations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "outlook_connections",
            schema: "justina");

        migrationBuilder.AddColumn<string>(
            name: "legal_name",
            schema: "justina",
            table: "leads",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "tax_identifier",
            schema: "justina",
            table: "leads",
            type: "character varying(14)",
            maxLength: 14,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "deleted_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "is_deleted",
            schema: "justina",
            table: "attendances",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "meeting_forwarded_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "meeting_forwarded_by_user_id",
            schema: "justina",
            table: "attendances",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "meeting_participant_user_id",
            schema: "justina",
            table: "attendances",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_request_status",
            schema: "justina",
            table: "attendances",
            type: "character varying(24)",
            maxLength: 24,
            nullable: false,
            defaultValue: "none");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "meeting_requested_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "meeting_requester_contact_id",
            schema: "justina",
            table: "attendances",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_requester_email",
            schema: "justina",
            table: "attendances",
            type: "character varying(320)",
            maxLength: 320,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_requester_name",
            schema: "justina",
            table: "attendances",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "meeting_scheduled_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_time_zone_id",
            schema: "justina",
            table: "attendances",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_url",
            schema: "justina",
            table: "attendances",
            type: "character varying(2048)",
            maxLength: 2048,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "meeting_email_deliveries",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                recipient_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                normalized_recipient = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                protected_envelope = table.Column<string>(type: "text", nullable: true),
                attempt_count = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meeting_email_deliveries", x => x.id);
                table.CheckConstraint("ck_meeting_email_deliveries_attempts", "attempt_count >= 0 AND version > 0");
                table.CheckConstraint("ck_meeting_email_deliveries_expiry", "expires_at > created_at");
                table.ForeignKey(
                    name: "fk_meeting_email_deliveries_attendance_events_event_id",
                    column: x => x.attendance_event_id,
                    principalSchema: "justina",
                    principalTable: "attendance_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "meeting_request_options",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                time_zone_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                selected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meeting_request_options", x => x.id);
                table.CheckConstraint("ck_meeting_request_options_position", "position BETWEEN 1 AND 12");
                table.CheckConstraint("ck_meeting_request_options_time_zone", "length(time_zone_id) BETWEEN 1 AND 128");
                table.ForeignKey(
                    name: "fk_meeting_request_options_attendances_attendance_id",
                    column: x => x.attendance_id,
                    principalSchema: "justina",
                    principalTable: "attendances",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_leads_party_identification",
            schema: "justina",
            table: "leads",
            sql: "(party_kind = 'unknown' AND tax_identifier IS NULL AND legal_name IS NULL) OR (party_kind = 'individual' AND tax_identifier ~ '^[0-9]{11}$' AND legal_name IS NULL) OR (party_kind = 'company' AND tax_identifier IS NOT NULL AND length(btrim(legal_name)) > 0)");

        migrationBuilder.CreateIndex(
            name: "IX_attendances_meeting_participant_user_id",
            schema: "justina",
            table: "attendances",
            column: "meeting_participant_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_attendances_meeting_requester_contact_id",
            schema: "justina",
            table: "attendances",
            column: "meeting_requester_contact_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_meeting_participant_state",
            schema: "justina",
            table: "attendances",
            sql: "(meeting_request_status IN ('none', 'needs_options', 'requested') AND meeting_participant_user_id IS NULL) OR meeting_request_status IN ('forwarded', 'scheduled')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_meeting_request",
            schema: "justina",
            table: "attendances",
            sql: "meeting_request_status IN ('none', 'needs_options', 'requested', 'forwarded', 'scheduled') AND ((meeting_request_status = 'none' AND meeting_requested_at IS NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'needs_options' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'requested' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'forwarded' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'scheduled' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NOT NULL AND meeting_time_zone_id IS NOT NULL)) AND (is_deleted = (deleted_at IS NOT NULL))");

        migrationBuilder.CreateIndex(
            name: "ix_meeting_email_deliveries_pending",
            schema: "justina",
            table: "meeting_email_deliveries",
            columns: new[] { "accepted_at", "expired_at", "expires_at", "last_attempt_at" });

        migrationBuilder.CreateIndex(
            name: "ux_meeting_email_deliveries_event_recipient",
            schema: "justina",
            table: "meeting_email_deliveries",
            columns: new[] { "attendance_event_id", "normalized_recipient" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_meeting_request_options_attendance_instant",
            schema: "justina",
            table: "meeting_request_options",
            columns: new[] { "attendance_id", "proposed_at" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_meeting_request_options_attendance_position",
            schema: "justina",
            table: "meeting_request_options",
            columns: new[] { "attendance_id", "position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_meeting_request_options_selected_per_attendance",
            schema: "justina",
            table: "meeting_request_options",
            column: "attendance_id",
            unique: true,
            filter: "selected_at IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "fk_attendances_admin_users_meeting_participant_user_id",
            schema: "justina",
            table: "attendances",
            column: "meeting_participant_user_id",
            principalSchema: "justina",
            principalTable: "admin_users",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "fk_attendances_partner_contacts_meeting_requester_contact_id",
            schema: "justina",
            table: "attendances",
            column: "meeting_requester_contact_id",
            principalSchema: "justina",
            principalTable: "partner_contacts",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_attendances_admin_users_meeting_participant_user_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropForeignKey(
            name: "fk_attendances_partner_contacts_meeting_requester_contact_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropTable(
            name: "meeting_email_deliveries",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "meeting_request_options",
            schema: "justina");

        migrationBuilder.DropCheckConstraint(
            name: "ck_leads_party_identification",
            schema: "justina",
            table: "leads");

        migrationBuilder.DropIndex(
            name: "IX_attendances_meeting_participant_user_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropIndex(
            name: "IX_attendances_meeting_requester_contact_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_meeting_participant_state",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_meeting_request",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "legal_name",
            schema: "justina",
            table: "leads");

        migrationBuilder.DropColumn(
            name: "tax_identifier",
            schema: "justina",
            table: "leads");

        migrationBuilder.DropColumn(
            name: "deleted_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "is_deleted",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_forwarded_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_forwarded_by_user_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_participant_user_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_request_status",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_requested_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_requester_contact_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_requester_email",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_requester_name",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_scheduled_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_time_zone_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_url",
            schema: "justina",
            table: "attendances");

        migrationBuilder.CreateTable(
            name: "outlook_connections",
            schema: "justina",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Account = table.Column<string>(type: "text", nullable: true),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ProtectedRefreshToken = table.Column<string>(type: "text", nullable: true),
                ProtectedVerifier = table.Column<string>(type: "text", nullable: true),
                SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                State = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_outlook_connections", x => x.UserId);
                table.ForeignKey(
                    name: "FK_outlook_connections_admin_users_UserId",
                    column: x => x.UserId,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }
}
