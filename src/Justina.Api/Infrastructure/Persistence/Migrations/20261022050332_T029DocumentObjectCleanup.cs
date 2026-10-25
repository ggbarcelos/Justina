using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022050332_T029DocumentObjectCleanup : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "document_object_cleanup_intents",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                bucket_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                object_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                attempt_count = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                last_failure_category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_object_cleanup_intents", x => x.id);
                table.CheckConstraint("ck_document_object_cleanup_attempts_revision", "attempt_count >= 0 AND revision > 0");
                table.CheckConstraint("ck_document_object_cleanup_failure_category", "last_failure_category IS NULL OR last_failure_category IN ('upload_failed', 'metadata_write_failed', 'metadata_check_failed', 'delete_failed', 'storage_bucket_mismatch', 'retry_limit_reached')");
                table.CheckConstraint("ck_document_object_cleanup_schedule", "(state IN ('reserved', 'pending', 'processing') AND next_attempt_at IS NOT NULL) OR (state IN ('completed', 'exhausted') AND next_attempt_at IS NULL)");
                table.CheckConstraint("ck_document_object_cleanup_state", "state IN ('reserved', 'pending', 'processing', 'completed', 'exhausted')");
                table.CheckConstraint("ck_document_object_cleanup_storage_reference", "length(btrim(bucket_name)) > 0 AND length(btrim(object_key)) > 0 AND object_key !~ '(^/|(^|/)\\.\\.?(/|$))'");
            });

        migrationBuilder.CreateIndex(
            name: "ix_document_object_cleanup_due",
            schema: "justina",
            table: "document_object_cleanup_intents",
            columns: new[] { "state", "next_attempt_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ux_document_object_cleanup_storage_object",
            schema: "justina",
            table: "document_object_cleanup_intents",
            columns: new[] { "bucket_name", "object_key" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "document_object_cleanup_intents",
            schema: "justina");
    }
}
