using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022004122_PartnerAccessCodePersistence : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "partner_access_codes",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                contact_id = table.Column<Guid>(type: "uuid", nullable: false),
                normalized_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                hmac_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                failed_attempts = table.Column<int>(type: "integer", nullable: false),
                max_failed_attempts = table.Column<int>(type: "integer", nullable: false),
                consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_access_codes", x => x.id);
                table.CheckConstraint("ck_partner_access_codes_attempts", "max_failed_attempts > 0 AND failed_attempts >= 0 AND failed_attempts <= max_failed_attempts AND version > 0");
                table.CheckConstraint("ck_partner_access_codes_digest", "hmac_digest ~ '^[0-9a-f]{64}$'");
                table.CheckConstraint("ck_partner_access_codes_normalized_email", "length(normalized_email) BETWEEN 3 AND 320");
                table.CheckConstraint("ck_partner_access_codes_terminal_state", "consumed_at IS NULL OR revoked_at IS NULL");
                table.CheckConstraint("ck_partner_access_codes_times", "expires_at > issued_at AND (consumed_at IS NULL OR consumed_at >= issued_at) AND (revoked_at IS NULL OR revoked_at >= issued_at)");
                table.ForeignKey(
                    name: "fk_partner_access_codes_identity_users_user_id",
                    column: x => x.user_id,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_partner_access_codes_partner_contacts_contact_partner",
                    columns: x => new { x.contact_id, x.partner_id },
                    principalSchema: "justina",
                    principalTable: "partner_contacts",
                    principalColumns: new[] { "id", "partner_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_partner_access_codes_contact_id_partner_id",
            schema: "justina",
            table: "partner_access_codes",
            columns: new[] { "contact_id", "partner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_access_codes_email_issued",
            schema: "justina",
            table: "partner_access_codes",
            columns: new[] { "normalized_email", "issued_at" });

        migrationBuilder.CreateIndex(
            name: "ux_partner_access_codes_open_user",
            schema: "justina",
            table: "partner_access_codes",
            column: "user_id",
            unique: true,
            filter: "consumed_at IS NULL AND revoked_at IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "partner_access_codes",
            schema: "justina");
    }
}
