using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261022004928_PartnerAccessDeliveryCancellation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_identity_message_deliveries_envelope",
            schema: "justina",
            table: "identity_message_deliveries");

        migrationBuilder.DropCheckConstraint(
            name: "ck_identity_message_deliveries_terminal_state",
            schema: "justina",
            table: "identity_message_deliveries");

        migrationBuilder.DropCheckConstraint(
            name: "ck_identity_message_deliveries_times",
            schema: "justina",
            table: "identity_message_deliveries");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "cancelled_at",
            schema: "justina",
            table: "identity_message_deliveries",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_identity_message_deliveries_envelope",
            schema: "justina",
            table: "identity_message_deliveries",
            sql: "(accepted_at IS NULL AND expired_at IS NULL AND cancelled_at IS NULL) OR protected_envelope IS NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_identity_message_deliveries_terminal_state",
            schema: "justina",
            table: "identity_message_deliveries",
            sql: "(accepted_at IS NULL OR expired_at IS NULL) AND (accepted_at IS NULL OR cancelled_at IS NULL) AND (expired_at IS NULL OR cancelled_at IS NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_identity_message_deliveries_times",
            schema: "justina",
            table: "identity_message_deliveries",
            sql: "expires_at > created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) AND (accepted_at IS NULL OR accepted_at >= created_at) AND (expired_at IS NULL OR expired_at >= expires_at) AND (cancelled_at IS NULL OR cancelled_at >= created_at)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_identity_message_deliveries_envelope",
            schema: "justina",
            table: "identity_message_deliveries");

        migrationBuilder.DropCheckConstraint(
            name: "ck_identity_message_deliveries_terminal_state",
            schema: "justina",
            table: "identity_message_deliveries");

        migrationBuilder.DropCheckConstraint(
            name: "ck_identity_message_deliveries_times",
            schema: "justina",
            table: "identity_message_deliveries");

        migrationBuilder.DropColumn(
            name: "cancelled_at",
            schema: "justina",
            table: "identity_message_deliveries");

        migrationBuilder.AddCheckConstraint(
            name: "ck_identity_message_deliveries_envelope",
            schema: "justina",
            table: "identity_message_deliveries",
            sql: "(accepted_at IS NULL AND expired_at IS NULL) OR protected_envelope IS NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_identity_message_deliveries_terminal_state",
            schema: "justina",
            table: "identity_message_deliveries",
            sql: "accepted_at IS NULL OR expired_at IS NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_identity_message_deliveries_times",
            schema: "justina",
            table: "identity_message_deliveries",
            sql: "expires_at > created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) AND (accepted_at IS NULL OR accepted_at >= created_at) AND (expired_at IS NULL OR expired_at >= expires_at)");
    }
}
