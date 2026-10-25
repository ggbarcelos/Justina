using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022155849_T045MinutesAndPreContracts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_meetings_id_attendance_id",
            schema: "justina",
            table: "meetings",
            columns: new[] { "id", "attendance_id" });

        migrationBuilder.AddUniqueConstraint(
            name: "AK_external_operations_id_attendance_id_operation_type_resourc~",
            schema: "justina",
            table: "external_operations",
            columns: new[] { "id", "attendance_id", "operation_type", "resource_type", "resource_id", "resource_version" });

        migrationBuilder.CreateTable(
            name: "meeting_contents",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_origin = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                content_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                content_reference = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                graph_artifact_id = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                captured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meeting_contents", x => x.id);
                table.UniqueConstraint("ak_meeting_contents_id_meeting_id", x => new { x.id, x.meeting_id });
                table.CheckConstraint("ck_meeting_contents_codes", "source_origin ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND content_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
                table.CheckConstraint("ck_meeting_contents_graph_artifact", "graph_artifact_id IS NULL OR length(btrim(graph_artifact_id)) > 0");
                table.CheckConstraint("ck_meeting_contents_reference", "length(btrim(content_reference)) > 0");
                table.ForeignKey(
                    name: "fk_meeting_contents_admin_users_recorded_by_user_id",
                    column: x => x.recorded_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_meeting_contents_meetings_meeting_id",
                    column: x => x.meeting_id,
                    principalSchema: "justina",
                    principalTable: "meetings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "meeting_occurrences",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                evidence_reference = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meeting_occurrences", x => x.id);
                table.CheckConstraint("ck_meeting_occurrences_evidence", "evidence_reference IS NULL OR length(btrim(evidence_reference)) > 0");
                table.CheckConstraint("ck_meeting_occurrences_source", "source ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
                table.ForeignKey(
                    name: "fk_meeting_occurrences_admin_users_recorded_by_user_id",
                    column: x => x.recorded_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_meeting_occurrences_meetings_meeting_id",
                    column: x => x.meeting_id,
                    principalSchema: "justina",
                    principalTable: "meetings",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "minutes",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                current_version = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_minutes", x => x.id);
                table.UniqueConstraint("ak_minutes_id_meeting_attendance", x => new { x.id, x.meeting_id, x.attendance_id });
                table.CheckConstraint("ck_minutes_version_revision", "current_version >= 0 AND revision > 0");
                table.ForeignKey(
                    name: "fk_minutes_meetings_meeting_attendance",
                    columns: x => new { x.meeting_id, x.attendance_id },
                    principalSchema: "justina",
                    principalTable: "meetings",
                    principalColumns: new[] { "id", "attendance_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "content_use_authorizations",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_id = table.Column<Guid>(type: "uuid", nullable: false),
                purpose = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                actor_role_verified = table.Column<bool>(type: "boolean", nullable: false),
                evidence_reference = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                authorized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revoked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                revoked_by_role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                revoked_by_role_verified = table.Column<bool>(type: "boolean", nullable: true),
                revocation_reason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                revocation_evidence_reference = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_content_use_authorizations", x => x.id);
                table.CheckConstraint("ck_content_use_authorizations_codes", "purpose ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND actor_role ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND (revoked_by_role IS NULL OR revoked_by_role ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
                table.CheckConstraint("ck_content_use_authorizations_revocation", "(revoked_at IS NULL AND revoked_by_user_id IS NULL AND revoked_by_role IS NULL AND revoked_by_role_verified IS NULL AND revocation_reason IS NULL AND revocation_evidence_reference IS NULL) OR (revoked_at IS NOT NULL AND revoked_by_user_id IS NOT NULL AND revoked_by_role IS NOT NULL AND revoked_by_role_verified IS NOT NULL AND revocation_reason IS NOT NULL)");
                table.CheckConstraint("ck_content_use_authorizations_version", "version > 0");
                table.ForeignKey(
                    name: "fk_content_use_authorizations_admin_users_actor_user_id",
                    column: x => x.actor_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_content_use_authorizations_admin_users_revoked_by_user_id",
                    column: x => x.revoked_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_content_use_authorizations_meeting_contents_source_meeting",
                    columns: x => new { x.source_id, x.meeting_id },
                    principalSchema: "justina",
                    principalTable: "meeting_contents",
                    principalColumns: new[] { "id", "meeting_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "minute_versions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                authored_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                confirmed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_minute_versions", x => x.id);
                table.UniqueConstraint("ak_minute_versions_id_attendance_number_state", x => new { x.id, x.attendance_id, x.number, x.state });
                table.UniqueConstraint("ak_minute_versions_id_meeting_id", x => new { x.id, x.meeting_id });
                table.CheckConstraint("ck_minute_versions_confirmation", "(state = 'draft' AND confirmed_by_user_id IS NULL AND confirmed_at IS NULL) OR (state = 'confirmed' AND confirmed_by_user_id IS NOT NULL AND confirmed_at IS NOT NULL)");
                table.CheckConstraint("ck_minute_versions_state", "number > 0 AND state IN ('draft', 'confirmed')");
                table.ForeignKey(
                    name: "fk_minute_versions_admin_users_authored_by_user_id",
                    column: x => x.authored_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_minute_versions_admin_users_confirmed_by_user_id",
                    column: x => x.confirmed_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_minute_versions_minutes_minute_meeting_attendance",
                    columns: x => new { x.minute_id, x.meeting_id, x.attendance_id },
                    principalSchema: "justina",
                    principalTable: "minutes",
                    principalColumns: new[] { "id", "meeting_id", "attendance_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "content_use_authorization_revisions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                actor_role_verified = table.Column<bool>(type: "boolean", nullable: false),
                evidence_reference = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                reason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_content_use_authorization_revisions", x => x.id);
                table.CheckConstraint("ck_content_use_authorization_revisions_action", "action IN ('recorded', 'revoked') AND (actor_role IS NULL OR actor_role ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
                table.CheckConstraint("ck_content_use_authorization_revisions_evidence", "(evidence_reference IS NULL OR length(btrim(evidence_reference)) > 0) AND (reason IS NULL OR length(btrim(reason)) > 0)");
                table.CheckConstraint("ck_content_use_authorization_revisions_version", "version > 0");
                table.ForeignKey(
                    name: "fk_content_auth_revisions_authorization_id",
                    column: x => x.authorization_id,
                    principalSchema: "justina",
                    principalTable: "content_use_authorizations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_content_use_authorization_revisions_admin_users_actor_user_id",
                    column: x => x.actor_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "minute_fields",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                value = table.Column<string>(type: "text", nullable: true),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                source_origin = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                source_content_id = table.Column<Guid>(type: "uuid", nullable: true),
                authored_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                authored_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                confirmed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_minute_fields", x => x.id);
                table.UniqueConstraint("ak_minute_fields_id_version_id", x => new { x.id, x.minute_version_id });
                table.UniqueConstraint("ak_minute_fields_id_version_state", x => new { x.id, x.minute_version_id, x.state });
                table.CheckConstraint("ck_minute_fields_codes", "source_origin ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND length(btrim(name)) > 0");
                table.CheckConstraint("ck_minute_fields_state", "state IN ('proposed', 'pending', 'corrected', 'confirmed') AND (state <> 'confirmed' OR (confirmed_by_user_id IS NOT NULL AND confirmed_at IS NOT NULL)) AND (state = 'confirmed' OR (confirmed_by_user_id IS NULL AND confirmed_at IS NULL))");
                table.ForeignKey(
                    name: "fk_minute_fields_admin_users_authored_by_user_id",
                    column: x => x.authored_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_minute_fields_admin_users_confirmed_by_user_id",
                    column: x => x.confirmed_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_minute_fields_meeting_contents_source_meeting",
                    columns: x => new { x.source_content_id, x.meeting_id },
                    principalSchema: "justina",
                    principalTable: "meeting_contents",
                    principalColumns: new[] { "id", "meeting_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_minute_fields_minute_versions_version_meeting",
                    columns: x => new { x.minute_version_id, x.meeting_id },
                    principalSchema: "justina",
                    principalTable: "minute_versions",
                    principalColumns: new[] { "id", "meeting_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "pre_contracts",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_version_number = table.Column<int>(type: "integer", nullable: false),
                minute_version_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                external_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                operation_resource_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                operation_resource_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation_resource_version = table.Column<long>(type: "bigint", nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_pre_contracts", x => x.id);
                table.UniqueConstraint("ak_pre_contracts_id_attendance_minute_version", x => new { x.id, x.attendance_id, x.minute_version_id });
                table.CheckConstraint("ck_pre_contracts_minute_version", "minute_version_number > 0 AND minute_version_state = 'confirmed'");
                table.CheckConstraint("ck_pre_contracts_operation_scope", "operation_type = 'precontract.generate' AND operation_resource_type = 'minute-version' AND operation_resource_id = minute_version_id AND operation_resource_version = minute_version_number");
                table.CheckConstraint("ck_pre_contracts_state_revision", "state IN ('pending', 'processing', 'generated') AND revision > 0 AND updated_at >= created_at");
                table.ForeignKey(
                    name: "fk_pre_contracts_attendances_attendance_id",
                    column: x => x.attendance_id,
                    principalSchema: "justina",
                    principalTable: "attendances",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_pre_contracts_external_operations_business_scope",
                    columns: x => new { x.external_operation_id, x.attendance_id, x.operation_type, x.operation_resource_type, x.operation_resource_id, x.operation_resource_version },
                    principalSchema: "justina",
                    principalTable: "external_operations",
                    principalColumns: new[] { "id", "attendance_id", "operation_type", "resource_type", "resource_id", "resource_version" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_pre_contracts_minute_versions_confirmed_scope",
                    columns: x => new { x.minute_version_id, x.attendance_id, x.minute_version_number, x.minute_version_state },
                    principalSchema: "justina",
                    principalTable: "minute_versions",
                    principalColumns: new[] { "id", "attendance_id", "number", "state" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "pre_contract_versions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                pre_contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                template_id = table.Column<Guid>(type: "uuid", nullable: false),
                template_version_number = table.Column<int>(type: "integer", nullable: false),
                generated_content_reference = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                generated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                generated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_pre_contract_versions", x => x.id);
                table.UniqueConstraint("ak_pre_contract_versions_id_minute_version", x => new { x.id, x.minute_version_id });
                table.CheckConstraint("ck_pre_contract_versions_artifact", "length(btrim(generated_content_reference)) > 0");
                table.CheckConstraint("ck_pre_contract_versions_state", "number > 0 AND state = 'generated'");
                table.ForeignKey(
                    name: "fk_pre_contract_versions_admin_users_generated_by_user_id",
                    column: x => x.generated_by_user_id,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_pre_contract_versions_pre_contracts_scope",
                    columns: x => new { x.pre_contract_id, x.attendance_id, x.minute_version_id },
                    principalSchema: "justina",
                    principalTable: "pre_contracts",
                    principalColumns: new[] { "id", "attendance_id", "minute_version_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_pre_contract_versions_template_versions_template_version",
                    columns: x => new { x.template_id, x.template_version_number },
                    principalSchema: "justina",
                    principalTable: "template_versions",
                    principalColumns: new[] { "template_id", "version" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "pre_contract_gaps",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                pre_contract_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                field_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                reason_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_pre_contract_gaps", x => x.id);
                table.CheckConstraint("ck_pre_contract_gaps_codes", "field_key ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND reason_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'");
                table.ForeignKey(
                    name: "fk_pre_contract_gaps_versions_pre_contract_version_id",
                    column: x => x.pre_contract_version_id,
                    principalSchema: "justina",
                    principalTable: "pre_contract_versions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "pre_contract_used_fields",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                pre_contract_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                minute_field_id = table.Column<Guid>(type: "uuid", nullable: false),
                field_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                field_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_pre_contract_used_fields", x => x.id);
                table.CheckConstraint("ck_pre_contract_used_fields_confirmed", "field_state = 'confirmed' AND length(btrim(field_name)) > 0");
                table.ForeignKey(
                    name: "fk_pre_contract_used_fields_minute_fields_source_version",
                    columns: x => new { x.minute_field_id, x.minute_version_id, x.field_state },
                    principalSchema: "justina",
                    principalTable: "minute_fields",
                    principalColumns: new[] { "id", "minute_version_id", "state" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_pre_contract_used_fields_versions_minute_scope",
                    columns: x => new { x.pre_contract_version_id, x.minute_version_id },
                    principalSchema: "justina",
                    principalTable: "pre_contract_versions",
                    principalColumns: new[] { "id", "minute_version_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_content_use_authorization_revisions_actor_history",
            schema: "justina",
            table: "content_use_authorization_revisions",
            columns: new[] { "actor_user_id", "occurred_at" });

        migrationBuilder.CreateIndex(
            name: "ux_content_use_authorization_revisions_version",
            schema: "justina",
            table: "content_use_authorization_revisions",
            columns: new[] { "authorization_id", "version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_content_use_authorizations_actor_user_id",
            schema: "justina",
            table: "content_use_authorizations",
            column: "actor_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_content_use_authorizations_history",
            schema: "justina",
            table: "content_use_authorizations",
            columns: new[] { "meeting_id", "source_id", "authorized_at" });

        migrationBuilder.CreateIndex(
            name: "IX_content_use_authorizations_revoked_by_user_id",
            schema: "justina",
            table: "content_use_authorizations",
            column: "revoked_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_content_use_authorizations_source_id_meeting_id",
            schema: "justina",
            table: "content_use_authorizations",
            columns: new[] { "source_id", "meeting_id" });

        migrationBuilder.CreateIndex(
            name: "ux_content_use_authorizations_current_scope",
            schema: "justina",
            table: "content_use_authorizations",
            columns: new[] { "meeting_id", "source_id", "purpose" },
            unique: true,
            filter: "revoked_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_meeting_contents_history",
            schema: "justina",
            table: "meeting_contents",
            columns: new[] { "meeting_id", "recorded_at", "id" });

        migrationBuilder.CreateIndex(
            name: "IX_meeting_contents_recorded_by_user_id",
            schema: "justina",
            table: "meeting_contents",
            column: "recorded_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ux_meeting_contents_graph_artifact",
            schema: "justina",
            table: "meeting_contents",
            columns: new[] { "meeting_id", "graph_artifact_id" },
            unique: true,
            filter: "graph_artifact_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_meeting_occurrences_recorded_at",
            schema: "justina",
            table: "meeting_occurrences",
            columns: new[] { "recorded_at", "id" });

        migrationBuilder.CreateIndex(
            name: "IX_meeting_occurrences_recorded_by_user_id",
            schema: "justina",
            table: "meeting_occurrences",
            column: "recorded_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ux_meeting_occurrences_meeting_id",
            schema: "justina",
            table: "meeting_occurrences",
            column: "meeting_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_minute_fields_authored_by_user_id",
            schema: "justina",
            table: "minute_fields",
            column: "authored_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_minute_fields_confirmed_by_user_id",
            schema: "justina",
            table: "minute_fields",
            column: "confirmed_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_minute_fields_minute_version_id_meeting_id",
            schema: "justina",
            table: "minute_fields",
            columns: new[] { "minute_version_id", "meeting_id" });

        migrationBuilder.CreateIndex(
            name: "ix_minute_fields_source_content_id",
            schema: "justina",
            table: "minute_fields",
            column: "source_content_id");

        migrationBuilder.CreateIndex(
            name: "IX_minute_fields_source_content_id_meeting_id",
            schema: "justina",
            table: "minute_fields",
            columns: new[] { "source_content_id", "meeting_id" });

        migrationBuilder.CreateIndex(
            name: "ux_minute_fields_version_name",
            schema: "justina",
            table: "minute_fields",
            columns: new[] { "minute_version_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_minute_versions_attendance_state",
            schema: "justina",
            table: "minute_versions",
            columns: new[] { "attendance_id", "state", "number" });

        migrationBuilder.CreateIndex(
            name: "IX_minute_versions_authored_by_user_id",
            schema: "justina",
            table: "minute_versions",
            column: "authored_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_minute_versions_confirmed_by_user_id",
            schema: "justina",
            table: "minute_versions",
            column: "confirmed_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_minute_versions_minute_id_meeting_id_attendance_id",
            schema: "justina",
            table: "minute_versions",
            columns: new[] { "minute_id", "meeting_id", "attendance_id" });

        migrationBuilder.CreateIndex(
            name: "ux_minute_versions_minute_number",
            schema: "justina",
            table: "minute_versions",
            columns: new[] { "minute_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_minutes_meeting_id_attendance_id",
            schema: "justina",
            table: "minutes",
            columns: new[] { "meeting_id", "attendance_id" });

        migrationBuilder.CreateIndex(
            name: "ux_minutes_attendance_id",
            schema: "justina",
            table: "minutes",
            column: "attendance_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_minutes_meeting_id",
            schema: "justina",
            table: "minutes",
            column: "meeting_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_pre_contract_gaps_version_field",
            schema: "justina",
            table: "pre_contract_gaps",
            columns: new[] { "pre_contract_version_id", "field_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_pre_contract_used_fields_minute_field_id_minute_version_id_~",
            schema: "justina",
            table: "pre_contract_used_fields",
            columns: new[] { "minute_field_id", "minute_version_id", "field_state" });

        migrationBuilder.CreateIndex(
            name: "IX_pre_contract_used_fields_pre_contract_version_id_minute_ver~",
            schema: "justina",
            table: "pre_contract_used_fields",
            columns: new[] { "pre_contract_version_id", "minute_version_id" });

        migrationBuilder.CreateIndex(
            name: "ux_pre_contract_used_fields_version_source",
            schema: "justina",
            table: "pre_contract_used_fields",
            columns: new[] { "pre_contract_version_id", "minute_field_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_pre_contract_versions_generated_by_user_id",
            schema: "justina",
            table: "pre_contract_versions",
            column: "generated_by_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_pre_contract_versions_pre_contract_id_attendance_id_minute_~",
            schema: "justina",
            table: "pre_contract_versions",
            columns: new[] { "pre_contract_id", "attendance_id", "minute_version_id" });

        migrationBuilder.CreateIndex(
            name: "ix_pre_contract_versions_provenance",
            schema: "justina",
            table: "pre_contract_versions",
            columns: new[] { "attendance_id", "minute_version_id", "generated_at" });

        migrationBuilder.CreateIndex(
            name: "IX_pre_contract_versions_template_id_template_version_number",
            schema: "justina",
            table: "pre_contract_versions",
            columns: new[] { "template_id", "template_version_number" });

        migrationBuilder.CreateIndex(
            name: "ux_pre_contract_versions_number",
            schema: "justina",
            table: "pre_contract_versions",
            columns: new[] { "pre_contract_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_pre_contracts_external_operation_id_attendance_id_operation~",
            schema: "justina",
            table: "pre_contracts",
            columns: new[] { "external_operation_id", "attendance_id", "operation_type", "operation_resource_type", "operation_resource_id", "operation_resource_version" });

        migrationBuilder.CreateIndex(
            name: "IX_pre_contracts_minute_version_id_attendance_id_minute_versio~",
            schema: "justina",
            table: "pre_contracts",
            columns: new[] { "minute_version_id", "attendance_id", "minute_version_number", "minute_version_state" });

        migrationBuilder.CreateIndex(
            name: "ix_pre_contracts_state_updated_at",
            schema: "justina",
            table: "pre_contracts",
            columns: new[] { "state", "updated_at" });

        migrationBuilder.CreateIndex(
            name: "ux_pre_contracts_attendance_minute_version",
            schema: "justina",
            table: "pre_contracts",
            columns: new[] { "attendance_id", "minute_version_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_pre_contracts_attendance_version_number",
            schema: "justina",
            table: "pre_contracts",
            columns: new[] { "attendance_id", "minute_version_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_pre_contracts_external_operation_id",
            schema: "justina",
            table: "pre_contracts",
            column: "external_operation_id",
            unique: true);

        migrationBuilder.Sql("""
            CREATE FUNCTION justina.reject_t045_append_only_changes() RETURNS trigger
            LANGUAGE plpgsql AS $function$
            BEGIN
                RAISE EXCEPTION 'Table %.% is append-only.', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = '23514';
                RETURN NULL;
            END;
            $function$;

            CREATE TRIGGER meeting_occurrences_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.meeting_occurrences
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();

            CREATE TRIGGER meeting_contents_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.meeting_contents
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();

            CREATE TRIGGER content_auth_revisions_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.content_use_authorization_revisions
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();

            CREATE TRIGGER minute_versions_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.minute_versions
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();

            CREATE TRIGGER minute_fields_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.minute_fields
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();

            CREATE TRIGGER pre_contract_versions_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.pre_contract_versions
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();

            CREATE TRIGGER pre_contract_used_fields_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.pre_contract_used_fields
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();

            CREATE TRIGGER pre_contract_gaps_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.pre_contract_gaps
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_t045_append_only_changes();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "content_use_authorization_revisions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "meeting_occurrences",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "pre_contract_gaps",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "pre_contract_used_fields",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "content_use_authorizations",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "minute_fields",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "pre_contract_versions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "meeting_contents",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "pre_contracts",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "minute_versions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "minutes",
            schema: "justina");

        migrationBuilder.Sql("DROP FUNCTION justina.reject_t045_append_only_changes();");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_meetings_id_attendance_id",
            schema: "justina",
            table: "meetings");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_external_operations_id_attendance_id_operation_type_resourc~",
            schema: "justina",
            table: "external_operations");
    }
}
