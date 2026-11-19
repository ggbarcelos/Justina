using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261105192450_T134PartnerMeetingRequestOptions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_meeting_request",
            schema: "justina",
            table: "attendances");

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

        // Older open requests have no alternatives to choose from. Preserve their requested date,
        // but make the partner resubmit options. Scheduled rows are deliberately left untouched.
        migrationBuilder.Sql(
            "UPDATE justina.attendances " +
            "SET meeting_request_status = 'needs_options', meeting_forwarded_at = NULL, meeting_forwarded_by_user_id = NULL " +
            "WHERE meeting_request_status IN ('requested', 'forwarded')");

        migrationBuilder.CreateIndex(
            name: "IX_attendances_meeting_requester_contact_id",
            schema: "justina",
            table: "attendances",
            column: "meeting_requester_contact_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_meeting_request",
            schema: "justina",
            table: "attendances",
            sql: "meeting_request_status IN ('none', 'needs_options', 'requested', 'forwarded', 'scheduled') AND ((meeting_request_status = 'none' AND meeting_requested_at IS NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'needs_options' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'requested' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'forwarded' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'scheduled' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NOT NULL AND meeting_time_zone_id IS NOT NULL)) AND (is_deleted = (deleted_at IS NOT NULL))");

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
        migrationBuilder.Sql(
            "UPDATE justina.attendances SET meeting_request_status = 'requested' " +
            "WHERE meeting_request_status = 'needs_options'");

        migrationBuilder.DropForeignKey(
            name: "fk_attendances_partner_contacts_meeting_requester_contact_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropTable(
            name: "meeting_request_options",
            schema: "justina");

        migrationBuilder.DropIndex(
            name: "IX_attendances_meeting_requester_contact_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_meeting_request",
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

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_meeting_request",
            schema: "justina",
            table: "attendances",
            sql: "meeting_request_status IN ('none', 'requested', 'forwarded', 'scheduled') AND ((meeting_request_status = 'none' AND meeting_requested_at IS NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'requested' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'forwarded' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'scheduled' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NOT NULL AND meeting_time_zone_id IS NOT NULL)) AND (is_deleted = (deleted_at IS NOT NULL))");
    }
}
