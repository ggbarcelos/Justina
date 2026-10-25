using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022040709_T028LeadAttendanceDocuments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "assignment_events",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                mode = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                previous_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                assigned_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_revision = table.Column<long>(type: "bigint", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_assignment_events", x => x.id);
                table.CheckConstraint("ck_assignment_events_has_owner", "assigned_user_id IS NOT NULL OR previous_user_id IS NULL");
                table.CheckConstraint("ck_assignment_events_mode_and_revision", "mode IN ('manual', 'rotation') AND attendance_revision > 0");
                table.ForeignKey(
                    name: "fk_assignment_events_admin_users_actor_user_id",
                    column: x => x.actor_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_assignment_events_admin_users_assigned_user_id",
                    column: x => x.assigned_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_assignment_events_admin_users_previous_user_id",
                    column: x => x.previous_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "assignment_policies",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                mode = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                cursor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_assignment_policies", x => x.id);
                table.CheckConstraint("ck_assignment_policies_mode_and_revision", "mode IN ('manual', 'rotation') AND revision > 0");
                table.CheckConstraint("ck_assignment_policies_singleton", "id = 'global'");
                table.ForeignKey(
                    name: "fk_assignment_policies_admin_users_cursor_user_id",
                    column: x => x.cursor_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_assignment_policies_admin_users_updated_by_user_id",
                    column: x => x.updated_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "leads",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                contact = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                reason = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                origin = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_leads", x => x.id);
                table.UniqueConstraint("ak_leads_id_partner_created_by", x => new { x.id, x.partner_id, x.created_by_user_id });
                table.CheckConstraint("ck_leads_contact_text", "length(btrim(name)) > 0 AND length(btrim(contact)) > 0 AND length(btrim(email)) > 0 AND length(btrim(reason)) > 0");
                table.CheckConstraint("ck_leads_origin", "origin IN ('internal', 'partner')");
                table.ForeignKey(
                    name: "fk_leads_admin_users_created_by_user_id",
                    column: x => x.created_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_leads_partners_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "justina",
                    principalTable: "partners",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "attendances",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                lead_id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                assigned_to_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                stage = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                pending_count = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_attendances", x => x.id);
                table.CheckConstraint("ck_attendances_codes", "stage ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND status ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
                table.CheckConstraint("ck_attendances_partner_creator", "partner_id <> created_by_user_id");
                table.CheckConstraint("ck_attendances_revision_and_pending", "revision > 0 AND pending_count >= 0");
                table.ForeignKey(
                    name: "fk_attendances_admin_users_assigned_to_user_id",
                    column: x => x.assigned_to_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_attendances_admin_users_created_by_user_id",
                    column: x => x.created_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_attendances_leads_lead_partner_creator",
                    columns: x => new { x.lead_id, x.partner_id, x.created_by_user_id },
                    principalSchema: "justina",
                    principalTable: "leads",
                    principalColumns: new[] { "id", "partner_id", "created_by_user_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_attendances_partners_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "justina",
                    principalTable: "partners",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.AddForeignKey(
            name: "fk_assignment_events_attendances_attendance_id",
            schema: "justina",
            table: "assignment_events",
            column: "attendance_id",
            principalSchema: "justina",
            principalTable: "attendances",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.CreateTable(
            name: "documents",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                item_id = table.Column<Guid>(type: "uuid", nullable: true),
                uploaded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                bucket_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                object_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                content_type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                sha256_checksum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                idempotency_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                request_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_documents", x => x.id);
                table.CheckConstraint("ck_documents_hashes", "sha256_checksum ~ '^[0-9a-f]{64}$' AND idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$'");
                table.CheckConstraint("ck_documents_pdf_state", "content_type = 'application/pdf' AND state IN ('received', 'classified')");
                table.CheckConstraint("ck_documents_size_and_revision", "size_bytes > 0 AND revision > 0");
                table.CheckConstraint("ck_documents_storage_reference", "length(btrim(bucket_name)) > 0 AND length(btrim(object_key)) > 0 AND object_key !~ '(^/|(^|/)\\.\\.?(/|$))'");
                table.ForeignKey(
                    name: "fk_documents_admin_users_uploaded_by_user_id",
                    column: x => x.uploaded_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_documents_attendances_attendance_id",
                    column: x => x.attendance_id,
                    principalSchema: "justina",
                    principalTable: "attendances",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_assignment_events_actor_user_id",
            schema: "justina",
            table: "assignment_events",
            column: "actor_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_assignment_events_attendance_history",
            schema: "justina",
            table: "assignment_events",
            columns: new[] { "attendance_id", "occurred_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_assignment_events_assigned_user_id",
            schema: "justina",
            table: "assignment_events",
            column: "assigned_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_assignment_events_previous_user_id",
            schema: "justina",
            table: "assignment_events",
            column: "previous_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_assignment_policies_cursor_user_id",
            schema: "justina",
            table: "assignment_policies",
            column: "cursor_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_assignment_policies_updated_by_user_id",
            schema: "justina",
            table: "assignment_policies",
            column: "updated_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_attendances_assignment_queue",
            schema: "justina",
            table: "attendances",
            columns: new[] { "assigned_to_user_id", "status", "updated_at" });

        migrationBuilder.CreateIndex(
            name: "IX_attendances_created_by_user_id",
            schema: "justina",
            table: "attendances",
            column: "created_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_attendances_lead_id_partner_id_created_by_user_id",
            schema: "justina",
            table: "attendances",
            columns: new[] { "lead_id", "partner_id", "created_by_user_id" });

        migrationBuilder.CreateIndex(
            name: "ix_attendances_partner_queue",
            schema: "justina",
            table: "attendances",
            columns: new[] { "partner_id", "status", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ux_attendances_lead_id",
            schema: "justina",
            table: "attendances",
            column: "lead_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_documents_attendance_history",
            schema: "justina",
            table: "documents",
            columns: new[] { "attendance_id", "uploaded_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_documents_item_id",
            schema: "justina",
            table: "documents",
            column: "item_id");

        migrationBuilder.CreateIndex(
            name: "ux_documents_storage_object",
            schema: "justina",
            table: "documents",
            columns: new[] { "bucket_name", "object_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_documents_uploader_idempotency",
            schema: "justina",
            table: "documents",
            columns: new[] { "uploaded_by_user_id", "idempotency_key_hash" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_leads_created_by_user_id",
            schema: "justina",
            table: "leads",
            column: "created_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_leads_partner_created_at",
            schema: "justina",
            table: "leads",
            columns: new[] { "partner_id", "created_at", "id" });

        migrationBuilder.Sql("""
            INSERT INTO justina.assignment_policies (id, mode, cursor_user_id, updated_by_user_id, updated_at, revision)
            VALUES ('global', 'manual', NULL, NULL, CURRENT_TIMESTAMP, 1);

            CREATE FUNCTION justina.reject_assignment_event_changes() RETURNS trigger
            LANGUAGE plpgsql AS $function$
            BEGIN
                RAISE EXCEPTION 'Assignment history is append-only.' USING ERRCODE = '23514';
                RETURN NULL;
            END;
            $function$;

            CREATE TRIGGER assignment_events_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.assignment_events
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_assignment_event_changes();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "assignment_events",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "assignment_policies",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "documents",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "attendances",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "leads",
            schema: "justina");

        migrationBuilder.Sql("DROP FUNCTION justina.reject_assignment_event_changes();");
    }
}
