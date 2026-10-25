using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261021234116_ContactAccessAudit : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM justina.contact_access_revisions
                    WHERE changed_by_user_id IS NULL
                ) THEN
                    RAISE EXCEPTION 'Cannot require contact access revision actors while null changed_by_user_id values exist; attribute those revisions before retrying the migration.';
                END IF;
            END
            $$;
            """);

        migrationBuilder.AlterColumn<Guid>(
            name: "changed_by_user_id",
            schema: "justina",
            table: "contact_access_revisions",
            type: "uuid",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.CreateTable(
            name: "partner_contact_state_revisions",
            schema: "justina",
            columns: table => new
            {
                contact_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                previous_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                new_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                changed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_contact_state_revisions", x => new { x.contact_id, x.revision });
                table.CheckConstraint("ck_partner_contact_state_revisions_transition", "revision > 0 AND previous_state IN ('pending', 'active', 'blocked') AND new_state IN ('pending', 'active', 'blocked') AND previous_state <> new_state");
                table.ForeignKey(
                    name: "fk_partner_contact_state_revisions_admin_users_changed_by_user_id",
                    column: x => x.changed_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_partner_contact_state_revisions_contact_partner",
                    columns: x => new { x.contact_id, x.partner_id },
                    principalSchema: "justina",
                    principalTable: "partner_contacts",
                    principalColumns: new[] { "id", "partner_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_partner_contact_state_revisions_changed_by_user_id",
            schema: "justina",
            table: "partner_contact_state_revisions",
            column: "changed_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_contact_state_revisions_contact_partner",
            schema: "justina",
            table: "partner_contact_state_revisions",
            columns: new[] { "contact_id", "partner_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM justina.partner_contact_state_revisions
                ) THEN
                    RAISE EXCEPTION 'Cannot roll back contact access audit while partner contact state revisions exist; preserve the audit history before retrying the rollback.';
                END IF;
            END
            $$;
            """);

        migrationBuilder.DropTable(
            name: "partner_contact_state_revisions",
            schema: "justina");

        migrationBuilder.AlterColumn<Guid>(
            name: "changed_by_user_id",
            schema: "justina",
            table: "contact_access_revisions",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");
    }
}
