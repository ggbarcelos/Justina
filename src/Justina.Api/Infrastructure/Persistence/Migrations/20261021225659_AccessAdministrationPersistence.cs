using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261021225659_AccessAdministrationPersistence : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "access_level_definitions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                is_active = table.Column<bool>(type: "boolean", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_access_level_definitions", x => x.id);
                table.CheckConstraint("ck_access_level_definitions_revision", "revision > 0");
            });

        migrationBuilder.CreateTable(
            name: "partners",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                cpf = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                street = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                city = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                state = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                access_revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partners", x => x.id);
                table.CheckConstraint("ck_partners_access_revision", "access_revision > 0");
                table.CheckConstraint("ck_partners_kind_identification", "(kind = 'individual' AND cpf ~ '^[0-9]{11}$' AND cnpj IS NULL) OR (kind = 'company' AND cnpj ~ '^[0-9]{14}$' AND cpf IS NULL)");
                table.CheckConstraint("ck_partners_state", "status IN ('active', 'inactive')");
            });

        migrationBuilder.CreateTable(
            name: "partner_contacts",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                normalized_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                access_revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_contacts", x => x.id);
                table.UniqueConstraint("ak_partner_contacts_id_partner_id", x => new { x.id, x.partner_id });
                table.CheckConstraint("ck_partner_contacts_state_revision", "state IN ('pending', 'active', 'blocked') AND access_revision > 0");
                table.ForeignKey(
                    name: "fk_partner_contacts_partners_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "justina",
                    principalTable: "partners",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "partner_scope_grants",
            schema: "justina",
            columns: table => new
            {
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                module_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                resource_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                action_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_scope_grants", x => new { x.partner_id, x.module_key, x.resource_key, x.action_key });
                table.ForeignKey(
                    name: "fk_partner_scope_grants_partners_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "justina",
                    principalTable: "partners",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "admin_users",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                audience = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                partner_contact_id = table.Column<Guid>(type: "uuid", nullable: true),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_users", x => x.id);
                table.CheckConstraint("ck_admin_users_audience_contact", "(audience = 'internal' AND partner_contact_id IS NULL) OR (audience = 'partner' AND partner_contact_id IS NOT NULL)");
                table.CheckConstraint("ck_admin_users_state_revision", "state IN ('pending', 'invited', 'active', 'blocked') AND revision > 0");
                table.ForeignKey(
                    name: "fk_admin_users_partner_contacts_partner_contact_id",
                    column: x => x.partner_contact_id,
                    principalSchema: "justina",
                    principalTable: "partner_contacts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "contact_access_assignments",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                contact_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_access_assignments", x => x.id);
                table.CheckConstraint("ck_contact_access_assignments_revision", "revision > 0");
                table.ForeignKey(
                    name: "fk_contact_access_assignments_partner_contacts_contact_partner",
                    columns: x => new { x.contact_id, x.partner_id },
                    principalSchema: "justina",
                    principalTable: "partner_contacts",
                    principalColumns: new[] { "id", "partner_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_contact_access_assignments_partners_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "justina",
                    principalTable: "partners",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "access_level_versions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_access_level_versions", x => x.id);
                table.CheckConstraint("ck_access_level_versions_number", "version > 0");
                table.ForeignKey(
                    name: "fk_access_level_versions_admin_users_created_by_user_id",
                    column: x => x.created_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_access_level_versions_definitions_definition_id",
                    column: x => x.definition_id,
                    principalSchema: "justina",
                    principalTable: "access_level_definitions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "access_level_version_grants",
            schema: "justina",
            columns: table => new
            {
                version_id = table.Column<Guid>(type: "uuid", nullable: false),
                module_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                resource_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                action_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_access_level_version_grants", x => new { x.version_id, x.module_key, x.resource_key, x.action_key });
                table.ForeignKey(
                    name: "fk_access_level_version_grants_versions_version_id",
                    column: x => x.version_id,
                    principalSchema: "justina",
                    principalTable: "access_level_versions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "access_level_version_menus",
            schema: "justina",
            columns: table => new
            {
                version_id = table.Column<Guid>(type: "uuid", nullable: false),
                menu_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_access_level_version_menus", x => new { x.version_id, x.menu_key });
                table.ForeignKey(
                    name: "fk_access_level_version_menus_versions_version_id",
                    column: x => x.version_id,
                    principalSchema: "justina",
                    principalTable: "access_level_versions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "contact_access_revisions",
            schema: "justina",
            columns: table => new
            {
                assignment_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                selected_level_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                changed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_access_revisions", x => new { x.assignment_id, x.revision });
                table.CheckConstraint("ck_contact_access_revisions_revision", "revision > 0");
                table.ForeignKey(
                    name: "fk_contact_access_revisions_admin_users_changed_by_user_id",
                    column: x => x.changed_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_contact_access_revisions_assignments_assignment_id",
                    column: x => x.assignment_id,
                    principalSchema: "justina",
                    principalTable: "contact_access_assignments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_contact_access_revisions_level_versions_selected_level_version_id",
                    column: x => x.selected_level_version_id,
                    principalSchema: "justina",
                    principalTable: "access_level_versions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "contact_access_revision_grants",
            schema: "justina",
            columns: table => new
            {
                assignment_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                module_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                resource_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                action_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_access_revision_grants", x => new { x.assignment_id, x.revision, x.module_key, x.resource_key, x.action_key });
                table.ForeignKey(
                    name: "fk_contact_access_revision_grants_revisions_assignment_revision",
                    columns: x => new { x.assignment_id, x.revision },
                    principalSchema: "justina",
                    principalTable: "contact_access_revisions",
                    principalColumns: new[] { "assignment_id", "revision" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "contact_access_revision_menus",
            schema: "justina",
            columns: table => new
            {
                assignment_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                menu_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_access_revision_menus", x => new { x.assignment_id, x.revision, x.menu_key });
                table.ForeignKey(
                    name: "fk_contact_access_revision_menus_revisions_assignment_revision",
                    columns: x => new { x.assignment_id, x.revision },
                    principalSchema: "justina",
                    principalTable: "contact_access_revisions",
                    principalColumns: new[] { "assignment_id", "revision" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ux_access_level_definitions_name",
            schema: "justina",
            table: "access_level_definitions",
            column: "name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_access_level_versions_created_by_user_id",
            schema: "justina",
            table: "access_level_versions",
            column: "created_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ux_access_level_versions_definition_version",
            schema: "justina",
            table: "access_level_versions",
            columns: new[] { "definition_id", "version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_admin_users_partner_contact",
            schema: "justina",
            table: "admin_users",
            column: "partner_contact_id",
            unique: true,
            filter: "partner_contact_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_contact_access_assignments_contact_id_partner_id",
            schema: "justina",
            table: "contact_access_assignments",
            columns: new[] { "contact_id", "partner_id" });

        migrationBuilder.CreateIndex(
            name: "IX_contact_access_assignments_partner_id",
            schema: "justina",
            table: "contact_access_assignments",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "ux_contact_access_assignments_contact",
            schema: "justina",
            table: "contact_access_assignments",
            column: "contact_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_contact_access_revisions_changed_by_user_id",
            schema: "justina",
            table: "contact_access_revisions",
            column: "changed_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_contact_access_revisions_selected_level_version_id",
            schema: "justina",
            table: "contact_access_revisions",
            column: "selected_level_version_id");

        migrationBuilder.CreateIndex(
            name: "IX_partner_contacts_partner_id",
            schema: "justina",
            table: "partner_contacts",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "ux_partner_contacts_normalized_email",
            schema: "justina",
            table: "partner_contacts",
            column: "normalized_email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_partners_cnpj",
            schema: "justina",
            table: "partners",
            column: "cnpj",
            unique: true,
            filter: "cnpj IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ux_partners_cpf",
            schema: "justina",
            table: "partners",
            column: "cpf",
            unique: true,
            filter: "cpf IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "fk_identity_users_admin_user",
            schema: "justina",
            table: "identity_users",
            column: "admin_user_id",
            principalSchema: "justina",
            principalTable: "admin_users",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_identity_users_admin_user",
            schema: "justina",
            table: "identity_users");

        migrationBuilder.DropTable(
            name: "access_level_version_grants",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "access_level_version_menus",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "contact_access_revision_grants",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "contact_access_revision_menus",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "partner_scope_grants",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "contact_access_revisions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "contact_access_assignments",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "access_level_versions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "admin_users",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "access_level_definitions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "partner_contacts",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "partners",
            schema: "justina");
    }
}
