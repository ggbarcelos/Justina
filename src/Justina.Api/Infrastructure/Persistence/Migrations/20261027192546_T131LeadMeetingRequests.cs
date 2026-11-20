using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261027192546_T131LeadMeetingRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "deleted_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "is_deleted",
            schema: "justina",
            table: "attendances",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "meeting_forwarded_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "meeting_forwarded_by_user_id",
            schema: "justina",
            table: "attendances",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_request_status",
            schema: "justina",
            table: "attendances",
            type: "character varying(24)",
            maxLength: 24,
            nullable: false,
            defaultValue: "none");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "meeting_requested_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "meeting_scheduled_at",
            schema: "justina",
            table: "attendances",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_time_zone_id",
            schema: "justina",
            table: "attendances",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "meeting_url",
            schema: "justina",
            table: "attendances",
            type: "character varying(2048)",
            maxLength: 2048,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_meeting_request",
            schema: "justina",
            table: "attendances",
            sql: "meeting_request_status IN ('none', 'requested', 'forwarded', 'scheduled') AND ((meeting_request_status = 'none' AND meeting_requested_at IS NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'requested' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NULL AND meeting_forwarded_by_user_id IS NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'forwarded' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NULL AND meeting_time_zone_id IS NULL AND meeting_url IS NULL) OR (meeting_request_status = 'scheduled' AND meeting_requested_at IS NOT NULL AND meeting_forwarded_at IS NOT NULL AND meeting_forwarded_by_user_id IS NOT NULL AND meeting_scheduled_at IS NOT NULL AND meeting_time_zone_id IS NOT NULL)) AND (is_deleted = (deleted_at IS NOT NULL))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_meeting_request",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "deleted_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "is_deleted",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_forwarded_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_forwarded_by_user_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_request_status",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_requested_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_scheduled_at",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_time_zone_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_url",
            schema: "justina",
            table: "attendances");
    }
}
