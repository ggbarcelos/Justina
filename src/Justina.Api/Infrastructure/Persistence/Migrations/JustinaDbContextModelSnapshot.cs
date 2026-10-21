using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
public sealed class JustinaDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasDefaultSchema(JustinaDbContext.SchemaName)
            .HasAnnotation("ProductVersion", "11.0.0-rc.2.26504.105")
            .HasAnnotation("Relational:MaxIdentifierLength", 63);

        modelBuilder.Entity("Justina.Api.Infrastructure.Persistence.AttendanceEvent", builder =>
        {
            builder.Property<Guid>("Id").ValueGeneratedNever().HasColumnType("uuid").HasColumnName("id");
            builder.Property<Guid>("AttendanceId").HasColumnType("uuid").HasColumnName("attendance_id");
            builder.Property<Guid>("ActorUserId").HasColumnType("uuid").HasColumnName("actor_user_id");
            builder.Property<string>("Action").IsRequired().HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("action");
            builder.Property<string>("ResourceType").IsRequired().HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("resource_type");
            builder.Property<Guid>("ResourceId").HasColumnType("uuid").HasColumnName("resource_id");
            builder.Property<long>("ResourceVersion").HasColumnType("bigint").HasColumnName("resource_version");
            builder.Property<DateTimeOffset>("OccurredAt").HasColumnType("timestamp with time zone").HasColumnName("occurred_at");
            builder.Property<string>("PreviousState").HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("previous_state");
            builder.Property<string>("NewState").HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("new_state");
            builder.HasKey("Id").HasName("pk_attendance_events");
            builder.HasIndex("AttendanceId", "OccurredAt", "Id").HasDatabaseName("ix_attendance_events_history");
            builder.ToTable("attendance_events", "justina", table =>
            {
                table.HasCheckConstraint("ck_attendance_events_version", "resource_version > 0");
                table.HasCheckConstraint("ck_attendance_events_codes",
                    "action ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND resource_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                    "AND (previous_state IS NULL OR previous_state ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$') " +
                    "AND (new_state IS NULL OR new_state ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
            });
        });

        modelBuilder.Entity("Justina.Api.Infrastructure.Persistence.ExternalOperation", builder =>
        {
            builder.Property<Guid>("Id").ValueGeneratedNever().HasColumnType("uuid").HasColumnName("id");
            builder.Property<Guid>("AttendanceId").HasColumnType("uuid").HasColumnName("attendance_id");
            builder.Property<string>("OperationType").IsRequired().HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("operation_type");
            builder.Property<Guid>("RequestedByUserId").HasColumnType("uuid").HasColumnName("requested_by_user_id");
            builder.Property<string>("Action").IsRequired().HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("action");
            builder.Property<string>("ResourceType").IsRequired().HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("resource_type");
            builder.Property<Guid>("ResourceId").HasColumnType("uuid").HasColumnName("resource_id");
            builder.Property<long>("ResourceVersion").HasColumnType("bigint").HasColumnName("resource_version");
            builder.Property<string>("IdempotencyKeyHash").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("idempotency_key_hash");
            builder.Property<string>("RequestFingerprint").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("request_fingerprint");
            builder.Property<string>("State").IsRequired().HasMaxLength(24).HasColumnType("character varying(24)").HasColumnName("state");
            builder.Property<int>("AttemptCount").HasColumnType("integer").HasColumnName("attempt_count");
            builder.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            builder.Property<DateTimeOffset>("UpdatedAt").HasColumnType("timestamp with time zone").HasColumnName("updated_at");
            builder.Property<DateTimeOffset?>("LastAttemptAt").HasColumnType("timestamp with time zone").HasColumnName("last_attempt_at");
            builder.Property<DateTimeOffset?>("NextAttemptAt").HasColumnType("timestamp with time zone").HasColumnName("next_attempt_at");
            builder.Property<DateTimeOffset?>("FinishedAt").HasColumnType("timestamp with time zone").HasColumnName("finished_at");
            builder.Property<Guid?>("LeaseId").HasColumnType("uuid").HasColumnName("lease_id");
            builder.Property<long>("LeaseGeneration").HasColumnType("bigint").HasColumnName("lease_generation");
            builder.Property<DateTimeOffset?>("LeaseExpiresAt").HasColumnType("timestamp with time zone").HasColumnName("lease_expires_at");
            builder.Property<string>("LastFailureCode").HasMaxLength(100).HasColumnType("character varying(100)").HasColumnName("last_failure_code");
            builder.Property<long>("Version").IsConcurrencyToken().HasColumnType("bigint").HasColumnName("version");
            builder.HasKey("Id").HasName("pk_external_operations");
            builder.HasIndex("OperationType", "ResourceType", "ResourceId", "ResourceVersion").IsUnique().HasDatabaseName("ux_external_operations_business");
            builder.HasIndex("RequestedByUserId", "Action", "IdempotencyKeyHash").IsUnique().HasDatabaseName("ux_external_operations_replay");
            builder.HasIndex("State", "NextAttemptAt").HasDatabaseName("ix_external_operations_due");
            builder.HasIndex("State", "LeaseExpiresAt").HasDatabaseName("ix_external_operations_lease");
            builder.ToTable("external_operations", "justina", table =>
            {
                table.HasCheckConstraint("ck_external_operations_versions", "resource_version > 0 AND version > 0 AND attempt_count >= 0 AND lease_generation >= 0");
                table.HasCheckConstraint("ck_external_operations_fingerprints", "idempotency_key_hash ~ '^[0-9a-f]{64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("ck_external_operations_codes",
                    "operation_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' AND action ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                    "AND resource_type ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$' " +
                    "AND (last_failure_code IS NULL OR last_failure_code ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$')");
                table.HasCheckConstraint("ck_external_operations_state",
                    "(state = 'Processing' AND lease_id IS NOT NULL AND lease_expires_at IS NOT NULL AND next_attempt_at IS NULL AND finished_at IS NULL) " +
                    "OR (state IN ('Pending', 'Unknown') AND lease_id IS NULL AND lease_expires_at IS NULL AND next_attempt_at IS NOT NULL AND finished_at IS NULL) " +
                    "OR (state IN ('Succeeded', 'Failed') AND lease_id IS NULL AND lease_expires_at IS NULL AND next_attempt_at IS NULL AND finished_at IS NOT NULL)");
                table.HasCheckConstraint("ck_external_operations_times",
                    "updated_at >= created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) " +
                    "AND (next_attempt_at IS NULL OR next_attempt_at >= updated_at) " +
                    "AND (lease_expires_at IS NULL OR lease_expires_at > updated_at) " +
                    "AND (finished_at IS NULL OR finished_at >= created_at)");
            });
        });
    }
}
