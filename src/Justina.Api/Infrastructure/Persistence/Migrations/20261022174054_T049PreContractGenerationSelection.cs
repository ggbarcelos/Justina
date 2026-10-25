using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022174054_T049PreContractGenerationSelection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "pending_reason_code",
            schema: "justina",
            table: "pre_contracts",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "selected_at",
            schema: "justina",
            table: "pre_contracts",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "selected_by_admin_user_id",
            schema: "justina",
            table: "pre_contracts",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "selected_template_id",
            schema: "justina",
            table: "pre_contracts",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "selected_template_version_number",
            schema: "justina",
            table: "pre_contracts",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "selection_reason",
            schema: "justina",
            table: "pre_contracts",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "pre_contract_resume_receipts",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                external_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                idempotency_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                request_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_pre_contract_resume_receipts", x => x.id);
                table.CheckConstraint("ck_pre_contract_resume_receipts_hashes", "idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$'");
                table.ForeignKey(
                    name: "fk_pre_contract_resume_receipts_external_operation",
                    column: x => x.external_operation_id,
                    principalSchema: "justina",
                    principalTable: "external_operations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_pre_contracts_selected_by_admin_user_id",
            schema: "justina",
            table: "pre_contracts",
            column: "selected_by_admin_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_pre_contracts_selected_template_id_selected_template_versio~",
            schema: "justina",
            table: "pre_contracts",
            columns: new[] { "selected_template_id", "selected_template_version_number" });

        migrationBuilder.AddCheckConstraint(
            name: "ck_pre_contracts_pending_reason_code",
            schema: "justina",
            table: "pre_contracts",
            sql: "pending_reason_code IS NULL OR pending_reason_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");

        migrationBuilder.AddCheckConstraint(
            name: "ck_pre_contracts_template_selection",
            schema: "justina",
            table: "pre_contracts",
            sql: "(selected_template_id IS NULL AND selected_template_version_number IS NULL AND selection_reason IS NULL AND selected_by_admin_user_id IS NULL AND selected_at IS NULL) OR (selected_template_id IS NOT NULL AND selected_template_version_number IS NOT NULL AND selected_template_version_number > 0 AND selection_reason IS NOT NULL AND length(btrim(selection_reason)) > 0 AND selected_by_admin_user_id IS NOT NULL AND selected_at IS NOT NULL)");

        migrationBuilder.CreateIndex(
            name: "ix_pre_contract_resume_receipts_external_operation",
            schema: "justina",
            table: "pre_contract_resume_receipts",
            column: "external_operation_id");

        migrationBuilder.CreateIndex(
            name: "ux_pre_contract_resume_receipts_actor_key",
            schema: "justina",
            table: "pre_contract_resume_receipts",
            columns: new[] { "actor_user_id", "idempotency_key_hash" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "fk_pre_contracts_admin_users_selected_by_admin_user_id",
            schema: "justina",
            table: "pre_contracts",
            column: "selected_by_admin_user_id",
            principalSchema: "justina",
            principalTable: "admin_users",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "fk_pre_contracts_selected_template_version",
            schema: "justina",
            table: "pre_contracts",
            columns: new[] { "selected_template_id", "selected_template_version_number" },
            principalSchema: "justina",
            principalTable: "template_versions",
            principalColumns: new[] { "template_id", "version" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_pre_contracts_admin_users_selected_by_admin_user_id",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropForeignKey(
            name: "fk_pre_contracts_selected_template_version",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropTable(
            name: "pre_contract_resume_receipts",
            schema: "justina");

        migrationBuilder.DropIndex(
            name: "IX_pre_contracts_selected_by_admin_user_id",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropIndex(
            name: "IX_pre_contracts_selected_template_id_selected_template_versio~",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_pre_contracts_pending_reason_code",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_pre_contracts_template_selection",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropColumn(
            name: "pending_reason_code",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropColumn(
            name: "selected_at",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropColumn(
            name: "selected_by_admin_user_id",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropColumn(
            name: "selected_template_id",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropColumn(
            name: "selected_template_version_number",
            schema: "justina",
            table: "pre_contracts");

        migrationBuilder.DropColumn(
            name: "selection_reason",
            schema: "justina",
            table: "pre_contracts");
    }
}
