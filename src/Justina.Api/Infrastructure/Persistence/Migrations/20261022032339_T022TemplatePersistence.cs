using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022032339_T022TemplatePersistence : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "template_definitions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                is_active = table.Column<bool>(type: "boolean", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_template_definitions", x => x.id);
                table.CheckConstraint("ck_template_definitions_kind_revision", "kind IN ('contract', 'opinion') AND revision > 0");
                table.CheckConstraint("ck_template_definitions_name", "length(btrim(name)) > 0");
                table.CheckConstraint("ck_template_definitions_times", "updated_at >= created_at");
            });

        migrationBuilder.CreateTable(
            name: "template_versions",
            schema: "justina",
            columns: table => new
            {
                template_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                service = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                content = table.Column<string>(type: "text", nullable: true),
                artifact_reference = table.Column<string>(type: "text", nullable: true),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_template_versions", x => new { x.template_id, x.version });
                table.CheckConstraint("ck_template_versions_approval", "(state = 'draft' AND approved_by_user_id IS NULL AND approved_at IS NULL) OR (state = 'approved' AND approved_by_user_id IS NOT NULL AND approved_at IS NOT NULL AND approved_at >= created_at)");
                table.CheckConstraint("ck_template_versions_service_type", "length(btrim(service)) > 0 AND length(btrim(type)) > 0");
                table.CheckConstraint("ck_template_versions_source", "(content IS NOT NULL AND length(btrim(content)) > 0 AND artifact_reference IS NULL) OR (content IS NULL AND artifact_reference IS NOT NULL AND length(btrim(artifact_reference)) > 0)");
                table.CheckConstraint("ck_template_versions_version_state", "version > 0 AND state IN ('draft', 'approved')");
                table.ForeignKey(
                    name: "fk_template_versions_admin_users_approved_by_user_id",
                    column: x => x.approved_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_template_versions_admin_users_created_by_user_id",
                    column: x => x.created_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_template_versions_definitions_template_id",
                    column: x => x.template_id,
                    principalSchema: "justina",
                    principalTable: "template_definitions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_template_definitions_kind_active_name",
            schema: "justina",
            table: "template_definitions",
            columns: new[] { "kind", "is_active", "name" });

        migrationBuilder.CreateIndex(
            name: "IX_template_versions_approved_by_user_id",
            schema: "justina",
            table: "template_versions",
            column: "approved_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_template_versions_created_by_user_id",
            schema: "justina",
            table: "template_versions",
            column: "created_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_template_versions_template_state",
            schema: "justina",
            table: "template_versions",
            columns: new[] { "template_id", "state" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "template_versions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "template_definitions",
            schema: "justina");
    }
}
