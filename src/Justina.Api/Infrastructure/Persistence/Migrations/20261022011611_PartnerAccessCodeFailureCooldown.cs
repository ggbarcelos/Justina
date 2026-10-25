using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022011611_PartnerAccessCodeFailureCooldown : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_partner_access_codes_attempts",
            schema: "justina",
            table: "partner_access_codes");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "last_failed_at",
            schema: "justina",
            table: "partner_access_codes",
            type: "timestamp with time zone",
            nullable: true);

        // Historical rows do not contain the last failure time. Start their cooldown at
        // migration time so an existing failure streak does not lose protection immediately.
        migrationBuilder.Sql("""
            UPDATE justina.partner_access_codes
            SET last_failed_at = CURRENT_TIMESTAMP
            WHERE failed_attempts > 0
            """);

        migrationBuilder.AddCheckConstraint(
            name: "ck_partner_access_codes_attempts",
            schema: "justina",
            table: "partner_access_codes",
            sql: "max_failed_attempts > 0 AND failed_attempts >= 0 AND failed_attempts <= max_failed_attempts AND ((failed_attempts = 0 AND last_failed_at IS NULL) OR (failed_attempts > 0 AND last_failed_at IS NOT NULL)) AND version > 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_partner_access_codes_attempts",
            schema: "justina",
            table: "partner_access_codes");

        migrationBuilder.DropColumn(
            name: "last_failed_at",
            schema: "justina",
            table: "partner_access_codes");

        migrationBuilder.AddCheckConstraint(
            name: "ck_partner_access_codes_attempts",
            schema: "justina",
            table: "partner_access_codes",
            sql: "max_failed_attempts > 0 AND failed_attempts >= 0 AND failed_attempts <= max_failed_attempts AND version > 0");
    }
}
