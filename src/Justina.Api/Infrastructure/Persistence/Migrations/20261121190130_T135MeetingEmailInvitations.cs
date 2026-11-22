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
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "meeting_email_deliveries",
            schema: "justina");

        migrationBuilder.CreateTable(
            name: "outlook_connections",
            schema: "justina",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                ProtectedRefreshToken = table.Column<string>(type: "text", nullable: true),
                Account = table.Column<string>(type: "text", nullable: true),
                State = table.Column<string>(type: "text", nullable: true),
                ProtectedVerifier = table.Column<string>(type: "text", nullable: true),
                SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
