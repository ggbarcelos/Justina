using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022170221_T048MinuteConfirmationReceipts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "minute_confirmation_receipts",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_version_number = table.Column<int>(type: "integer", nullable: false),
                minute_version_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                idempotency_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                request_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                advance_to_proposal = table.Column<bool>(type: "boolean", nullable: false),
                external_operation_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_minute_confirmation_receipts", x => x.id);
                table.CheckConstraint("ck_minute_confirmation_receipts_operation", "minute_version_state = 'confirmed' AND idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$' AND ((advance_to_proposal AND external_operation_id IS NOT NULL) OR (NOT advance_to_proposal AND external_operation_id IS NULL))");
                table.ForeignKey(
                    name: "fk_minute_confirmation_receipts_confirmed_version",
                    columns: x => new { x.minute_version_id, x.attendance_id, x.minute_version_number, x.minute_version_state },
                    principalSchema: "justina",
                    principalTable: "minute_versions",
                    principalColumns: new[] { "id", "attendance_id", "number", "state" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_minute_confirmation_receipts_external_operation",
                    column: x => x.external_operation_id,
                    principalSchema: "justina",
                    principalTable: "external_operations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_minute_confirmation_receipts_external_operation",
            schema: "justina",
            table: "minute_confirmation_receipts",
            column: "external_operation_id");

        migrationBuilder.CreateIndex(
            name: "ix_minute_confirmation_receipts_minute_version",
            schema: "justina",
            table: "minute_confirmation_receipts",
            columns: new[] { "minute_version_id", "attendance_id", "minute_version_number", "minute_version_state" });

        migrationBuilder.CreateIndex(
            name: "ux_minute_confirmation_receipts_actor_key",
            schema: "justina",
            table: "minute_confirmation_receipts",
            columns: new[] { "actor_user_id", "idempotency_key_hash" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "minute_confirmation_receipts",
            schema: "justina");
    }
}
