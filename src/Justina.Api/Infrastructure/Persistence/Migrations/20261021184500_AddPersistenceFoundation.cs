using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261021184500_AddPersistenceFoundation")]
public sealed class AddPersistenceFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "attendance_events",
            schema: JustinaDbContext.SchemaName,
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                resource_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                resource_id = table.Column<Guid>(type: "uuid", nullable: false),
                resource_version = table.Column<long>(type: "bigint", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                previous_state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                new_state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_attendance_events", item => item.id);
                table.CheckConstraint("ck_attendance_events_version", "resource_version > 0");
                table.CheckConstraint("ck_attendance_events_codes",
                    "action ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND resource_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                    "AND (previous_state IS NULL OR previous_state ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$') " +
                    "AND (new_state IS NULL OR new_state ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
            });

        migrationBuilder.CreateTable(
            name: "external_operations",
            schema: JustinaDbContext.SchemaName,
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendance_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                resource_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                resource_id = table.Column<Guid>(type: "uuid", nullable: false),
                resource_version = table.Column<long>(type: "bigint", nullable: false),
                idempotency_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                request_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                attempt_count = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lease_id = table.Column<Guid>(type: "uuid", nullable: true),
                lease_generation = table.Column<long>(type: "bigint", nullable: false),
                lease_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_failure_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_external_operations", item => item.id);
                table.CheckConstraint("ck_external_operations_versions", "resource_version > 0 AND version > 0 AND attempt_count >= 0 AND lease_generation >= 0");
                table.CheckConstraint("ck_external_operations_fingerprints", "idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$'");
                table.CheckConstraint("ck_external_operations_codes",
                    "operation_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND action ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                    "AND resource_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                    "AND (last_failure_code IS NULL OR last_failure_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
                table.CheckConstraint("ck_external_operations_state",
                    "(state = 'Processing' AND lease_id IS NOT NULL AND lease_expires_at IS NOT NULL AND next_attempt_at IS NULL AND finished_at IS NULL) " +
                    "OR (state IN ('Pending', 'Unknown') AND lease_id IS NULL AND lease_expires_at IS NULL AND next_attempt_at IS NOT NULL AND finished_at IS NULL) " +
                    "OR (state IN ('Succeeded', 'Failed') AND lease_id IS NULL AND lease_expires_at IS NULL AND next_attempt_at IS NULL AND finished_at IS NOT NULL)");
                table.CheckConstraint("ck_external_operations_times",
                    "updated_at >= created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) " +
                    "AND (next_attempt_at IS NULL OR next_attempt_at >= updated_at) " +
                    "AND (lease_expires_at IS NULL OR lease_expires_at > updated_at) " +
                    "AND (finished_at IS NULL OR finished_at >= created_at)");
            });

        migrationBuilder.CreateIndex(
            name: "ix_attendance_events_history", schema: JustinaDbContext.SchemaName, table: "attendance_events",
            columns: ["attendance_id", "occurred_at", "id"]);
        migrationBuilder.CreateIndex(
            name: "ux_external_operations_business", schema: JustinaDbContext.SchemaName, table: "external_operations",
            columns: ["operation_type", "resource_type", "resource_id", "resource_version"], unique: true);
        migrationBuilder.CreateIndex(
            name: "ux_external_operations_replay", schema: JustinaDbContext.SchemaName, table: "external_operations",
            columns: ["requested_by_user_id", "action", "idempotency_key_hash"], unique: true);
        migrationBuilder.CreateIndex(
            name: "ix_external_operations_due", schema: JustinaDbContext.SchemaName, table: "external_operations",
            columns: ["state", "next_attempt_at"]);
        migrationBuilder.CreateIndex(
            name: "ix_external_operations_lease", schema: JustinaDbContext.SchemaName, table: "external_operations",
            columns: ["state", "lease_expires_at"]);

        migrationBuilder.Sql("""
            CREATE FUNCTION justina.reject_attendance_event_changes() RETURNS trigger
            LANGUAGE plpgsql AS $function$
            BEGIN
                RAISE EXCEPTION 'Attendance history is append-only.' USING ERRCODE = '23514';
                RETURN NULL;
            END;
            $function$;

            CREATE TRIGGER attendance_events_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON justina.attendance_events
            FOR EACH STATEMENT EXECUTE FUNCTION justina.reject_attendance_event_changes();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "external_operations", schema: JustinaDbContext.SchemaName);
        migrationBuilder.DropTable(name: "attendance_events", schema: JustinaDbContext.SchemaName);
        migrationBuilder.Sql("DROP FUNCTION justina.reject_attendance_event_changes();");
    }
}
