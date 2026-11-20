using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261109185049_T135MeetingParticipants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "meeting_participant_user_id",
            schema: "justina",
            table: "attendances",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_attendances_meeting_participant_user_id",
            schema: "justina",
            table: "attendances",
            column: "meeting_participant_user_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_attendances_meeting_participant_state",
            schema: "justina",
            table: "attendances",
            sql: "(meeting_request_status IN ('none', 'needs_options', 'requested') AND meeting_participant_user_id IS NULL) OR meeting_request_status IN ('forwarded', 'scheduled')");

        migrationBuilder.AddForeignKey(
            name: "fk_attendances_admin_users_meeting_participant_user_id",
            schema: "justina",
            table: "attendances",
            column: "meeting_participant_user_id",
            principalSchema: "justina",
            principalTable: "admin_users",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_attendances_admin_users_meeting_participant_user_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropIndex(
            name: "IX_attendances_meeting_participant_user_id",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropCheckConstraint(
            name: "ck_attendances_meeting_participant_state",
            schema: "justina",
            table: "attendances");

        migrationBuilder.DropColumn(
            name: "meeting_participant_user_id",
            schema: "justina",
            table: "attendances");
    }
}
