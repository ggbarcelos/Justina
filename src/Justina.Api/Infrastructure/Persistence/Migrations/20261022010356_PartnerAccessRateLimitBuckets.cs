using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022010356_PartnerAccessRateLimitBuckets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "identity_rate_limit_buckets",
            schema: "justina",
            columns: table => new
            {
                bucket_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                count = table.Column<long>(type: "bigint", nullable: false),
                window_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_identity_rate_limit_buckets", x => x.bucket_key);
                table.CheckConstraint("ck_identity_rate_limit_buckets_count", "count > 0");
            });

        migrationBuilder.CreateIndex(
            name: "ix_identity_rate_limit_buckets_expiry",
            schema: "justina",
            table: "identity_rate_limit_buckets",
            column: "window_ends_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "identity_rate_limit_buckets",
            schema: "justina");
    }
}
