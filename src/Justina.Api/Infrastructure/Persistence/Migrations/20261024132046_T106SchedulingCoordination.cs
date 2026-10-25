using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261024132046_T106SchedulingCoordination : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "ak_meetings_id_organizer",
            schema: "justina",
            table: "meetings",
            columns: new[] { "id", "organizer_tenant_id", "organizer_mailbox" });

        migrationBuilder.CreateTable(
            name: "organizer_schedules",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                organizer_mailbox = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_organizer_schedules", x => x.id);
                table.UniqueConstraint("ak_organizer_schedules_id_identity", x => new { x.id, x.tenant_id, x.organizer_mailbox });
                table.CheckConstraint("ck_organizer_schedules_identity", "length(btrim(tenant_id)) > 0 AND organizer_mailbox = lower(btrim(organizer_mailbox)) AND length(organizer_mailbox) > 0");
            });

        migrationBuilder.CreateTable(
            name: "scheduling_operations",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                idempotency_key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                graph_transaction_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                graph_marker = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                lease_owner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                lease_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                generation = table.Column<long>(type: "bigint", nullable: false),
                attempt_count = table.Column<int>(type: "integer", nullable: false),
                reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_scheduling_operations", x => x.id);
                table.UniqueConstraint("ak_scheduling_operations_id_meeting_id", x => new { x.id, x.meeting_id });
                table.CheckConstraint("ck_scheduling_operations_attempts_generation", "generation > 0 AND attempt_count >= 0");
                table.CheckConstraint("ck_scheduling_operations_codes", "((type = 'create' AND action = 'meeting.create') OR (type = 'reschedule' AND action = 'meeting.reschedule')) AND state IN ('pending', 'processing', 'reconciling', 'succeeded', 'conflict', 'failed')");
                table.CheckConstraint("ck_scheduling_operations_hash", "payload_hash ~ '^[0-9a-f]{64}$'");
                table.CheckConstraint("ck_scheduling_operations_lease", "(state = 'processing' AND lease_owner IS NOT NULL AND length(btrim(lease_owner)) > 0 AND lease_expires_at IS NOT NULL) OR (state <> 'processing' AND lease_owner IS NULL AND lease_expires_at IS NULL)");
                table.CheckConstraint("ck_scheduling_operations_reason", "reason_code IS NULL OR reason_code IN ('calendar_unavailable', 'external_conflict', 'permission_revoked', 'verification_failed', 'retry_limit_reached', 'external_result_uncertain', 'operation_cancelled')");
                table.ForeignKey(
                    name: "fk_scheduling_operations_identity_users_actor_user_id",
                    column: x => x.actor_user_id,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_scheduling_operations_meetings_business_scope",
                    columns: x => new { x.meeting_id, x.attendance_id },
                    principalSchema: "justina",
                    principalTable: "meetings",
                    principalColumns: new[] { "id", "attendance_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "meeting_reservations",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                organizer_schedule_id = table.Column<Guid>(type: "uuid", nullable: false),
                meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                scheduling_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                organizer_tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                organizer_mailbox = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                schedule_revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_meeting_reservations", x => x.id);
                table.CheckConstraint("ck_meeting_reservations_codes", "kind IN ('current', 'proposed') AND state IN ('active', 'released')");
                table.CheckConstraint("ck_meeting_reservations_interval", "start_at < end_at AND schedule_revision > 0");
                table.CheckConstraint("ck_meeting_reservations_release", "(state = 'active' AND released_at IS NULL) OR (state = 'released' AND released_at IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_meeting_reservations_meetings_meeting_id",
                    columns: x => new { x.meeting_id, x.organizer_tenant_id, x.organizer_mailbox },
                    principalSchema: "justina",
                    principalTable: "meetings",
                    principalColumns: new[] { "id", "organizer_tenant_id", "organizer_mailbox" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_meeting_reservations_organizer_schedules_schedule_id",
                    columns: x => new { x.organizer_schedule_id, x.organizer_tenant_id, x.organizer_mailbox },
                    principalSchema: "justina",
                    principalTable: "organizer_schedules",
                    principalColumns: new[] { "id", "tenant_id", "organizer_mailbox" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_meeting_reservations_scheduling_operations_operation_id",
                    columns: x => new { x.scheduling_operation_id, x.meeting_id },
                    principalSchema: "justina",
                    principalTable: "scheduling_operations",
                    principalColumns: new[] { "id", "meeting_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_meeting_reservations_meeting_id_organizer_tenant_id_organiz~",
            schema: "justina",
            table: "meeting_reservations",
            columns: new[] { "meeting_id", "organizer_tenant_id", "organizer_mailbox" });

        migrationBuilder.CreateIndex(
            name: "IX_meeting_reservations_organizer_schedule_id_organizer_tenant~",
            schema: "justina",
            table: "meeting_reservations",
            columns: new[] { "organizer_schedule_id", "organizer_tenant_id", "organizer_mailbox" });

        migrationBuilder.CreateIndex(
            name: "ix_meeting_reservations_schedule_interval",
            schema: "justina",
            table: "meeting_reservations",
            columns: new[] { "organizer_schedule_id", "state", "start_at", "end_at" });

        migrationBuilder.CreateIndex(
            name: "ix_meeting_reservations_scheduling_operation_id",
            schema: "justina",
            table: "meeting_reservations",
            column: "scheduling_operation_id");

        migrationBuilder.CreateIndex(
            name: "IX_meeting_reservations_scheduling_operation_id_meeting_id",
            schema: "justina",
            table: "meeting_reservations",
            columns: new[] { "scheduling_operation_id", "meeting_id" });

        migrationBuilder.CreateIndex(
            name: "ux_meeting_reservations_active_meeting_kind",
            schema: "justina",
            table: "meeting_reservations",
            columns: new[] { "meeting_id", "kind" },
            unique: true,
            filter: "state = 'active'");

        migrationBuilder.CreateIndex(
            name: "ux_organizer_schedules_tenant_mailbox",
            schema: "justina",
            table: "organizer_schedules",
            columns: new[] { "tenant_id", "organizer_mailbox" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_scheduling_operations_actor_user_id",
            schema: "justina",
            table: "scheduling_operations",
            column: "actor_user_id");

        migrationBuilder.CreateIndex(
            name: "IX_scheduling_operations_meeting_id_attendance_id",
            schema: "justina",
            table: "scheduling_operations",
            columns: new[] { "meeting_id", "attendance_id" });

        migrationBuilder.CreateIndex(
            name: "ix_scheduling_operations_worker_claim",
            schema: "justina",
            table: "scheduling_operations",
            columns: new[] { "state", "lease_expires_at", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ux_scheduling_operations_active_meeting",
            schema: "justina",
            table: "scheduling_operations",
            column: "meeting_id",
            unique: true,
            filter: "state IN ('pending', 'processing', 'reconciling')");

        migrationBuilder.CreateIndex(
            name: "ux_scheduling_operations_attendance_action_idempotency",
            schema: "justina",
            table: "scheduling_operations",
            columns: new[] { "attendance_id", "action", "idempotency_key" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "meeting_reservations",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "organizer_schedules",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "scheduling_operations",
            schema: "justina");

        migrationBuilder.DropUniqueConstraint(
            name: "ak_meetings_id_organizer",
            schema: "justina",
            table: "meetings");
    }
}
