using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022115303_T037MeetingPersistence : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "meetings",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                organizer_tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                organizer_mailbox = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                requested_start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                requested_end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                requested_time_zone_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                confirmed_start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirmed_end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirmed_time_zone_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                graph_event_id = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                graph_change_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                graph_transaction_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                graph_marker = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                teams_join_url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                schedule_revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meetings", x => x.id);
                table.CheckConstraint("ck_meetings_confirmed_interval", "(confirmed_start_at IS NULL AND confirmed_end_at IS NULL AND confirmed_time_zone_id IS NULL AND confirmed_at IS NULL) OR (confirmed_start_at IS NOT NULL AND confirmed_end_at IS NOT NULL AND confirmed_start_at < confirmed_end_at AND confirmed_time_zone_id IS NOT NULL AND confirmed_at IS NOT NULL)");
                table.CheckConstraint("ck_meetings_graph_markers", "length(btrim(graph_transaction_id)) > 0 AND length(btrim(graph_marker)) > 0");
                table.CheckConstraint("ck_meetings_requested_interval", "requested_start_at < requested_end_at AND revision > 0 AND schedule_revision > 0");
                table.CheckConstraint("ck_meetings_state", "state IN ('proposed', 'confirmation_pending', 'confirmed', 'held') AND (state NOT IN ('confirmed', 'held') OR (confirmed_start_at IS NOT NULL AND graph_event_id IS NOT NULL AND length(btrim(graph_event_id)) > 0 AND teams_join_url IS NOT NULL AND length(btrim(teams_join_url)) > 0))");
                table.ForeignKey(
                    name: "fk_meetings_admin_users_created_by_user_id",
                    column: x => x.created_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_meetings_admin_users_updated_by_user_id",
                    column: x => x.updated_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_meetings_attendances_attendance_id",
                    column: x => x.attendance_id,
                    principalSchema: "justina",
                    principalTable: "attendances",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "meeting_revisions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                requested_start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                requested_end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                requested_time_zone_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                confirmed_start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirmed_end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirmed_time_zone_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meeting_revisions", x => x.id);
                table.CheckConstraint("ck_meeting_revisions_confirmed_interval", "(confirmed_start_at IS NULL AND confirmed_end_at IS NULL AND confirmed_time_zone_id IS NULL) OR (confirmed_start_at IS NOT NULL AND confirmed_end_at IS NOT NULL AND confirmed_start_at < confirmed_end_at AND confirmed_time_zone_id IS NOT NULL)");
                table.CheckConstraint("ck_meeting_revisions_requested_interval", "revision > 0 AND requested_start_at < requested_end_at");
                table.ForeignKey(
                    name: "fk_meeting_revisions_admin_users_requested_by_user_id",
                    column: x => x.requested_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_meeting_revisions_meetings_meeting_id",
                    column: x => x.meeting_id,
                    principalSchema: "justina",
                    principalTable: "meetings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "meeting_participants",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                display_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                email_address = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meeting_participants", x => x.id);
                table.CheckConstraint("ck_meeting_participants_email", "length(btrim(email_address)) > 0 AND email_address = lower(btrim(email_address))");
                table.ForeignKey(
                    name: "fk_meeting_participants_revisions_meeting_revision_id",
                    column: x => x.meeting_revision_id,
                    principalSchema: "justina",
                    principalTable: "meeting_revisions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ux_meeting_participants_revision_email",
            schema: "justina",
            table: "meeting_participants",
            columns: new[] { "meeting_revision_id", "email_address" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_meeting_revisions_requested_by_user_id",
            schema: "justina",
            table: "meeting_revisions",
            column: "requested_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ux_meeting_revisions_meeting_revision",
            schema: "justina",
            table: "meeting_revisions",
            columns: new[] { "meeting_id", "revision" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_meetings_created_by_user_id",
            schema: "justina",
            table: "meetings",
            column: "created_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_meetings_updated_by_user_id",
            schema: "justina",
            table: "meetings",
            column: "updated_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ux_meetings_attendance_id",
            schema: "justina",
            table: "meetings",
            column: "attendance_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_meetings_organizer_marker",
            schema: "justina",
            table: "meetings",
            columns: new[] { "organizer_tenant_id", "organizer_mailbox", "graph_marker" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "meeting_participants",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "meeting_revisions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "meetings",
            schema: "justina");
    }
}
