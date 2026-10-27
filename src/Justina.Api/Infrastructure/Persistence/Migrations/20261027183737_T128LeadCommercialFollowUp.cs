using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261027183737_T128LeadCommercialFollowUp : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "source",
            schema: "justina",
            table: "leads",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "unspecified");

        migrationBuilder.AddColumn<string>(
            name: "next_action",
            schema: "justina",
            table: "attendances",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "none");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "next_action_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "temperature",
            schema: "justina",
            table: "attendances",
            type: "character varying(24)",
            maxLength: 24,
            nullable: false,
            defaultValue: "unclassified");

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_next_action",
            schema: "justina",
            table: "attendances",
            sql: "next_action IN ('none', 'contact', 'schedule_meeting', 'request_documents', 'follow_up') AND ((next_action = 'none' AND next_action_at IS NULL) OR (next_action <> 'none' AND next_action_at IS NOT NULL))");

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_temperature",
            schema: "justina",
            table: "attendances",
            sql: "temperature IN ('unclassified', 'cold', 'warm', 'hot')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_next_action",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_temperature",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "source",
            schema: "justina",
            table: "leads");

        migrationBuilder.DropColumn(
            name: "next_action",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "next_action_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "temperature",
            schema: "justina",
            table: "attendances");
    }
}
