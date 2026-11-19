using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261119151206_AttendanceChecklists : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AttendanceChecklists",
            schema: "justina",
            columns: table => new
            {
                AttendanceId = table.Column<Guid>(type: "uuid", nullable: false),
                TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                Version = table.Column<long>(type: "bigint", nullable: false),
                SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                SendKeyHash = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AttendanceChecklists", x => x.AttendanceId);
                table.ForeignKey(
                    name: "FK_AttendanceChecklists_ChecklistTemplates_TemplateId",
                    column: x => x.TemplateId,
                    principalSchema: "justina",
                    principalTable: "ChecklistTemplates",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AttendanceChecklists_attendances_AttendanceId",
                    column: x => x.AttendanceId,
                    principalSchema: "justina",
                    principalTable: "attendances",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "AttendanceChecklistItem",
            schema: "justina",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                AttendanceChecklistId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                Adjustment = table.Column<string>(type: "text", nullable: true),
                Reason = table.Column<string>(type: "text", nullable: true),
                AdjustedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AttendanceChecklistItem", x => x.Id);
                table.ForeignKey(
                    name: "FK_AttendanceChecklistItem_AttendanceChecklists_AttendanceChec~",
                    column: x => x.AttendanceChecklistId,
                    principalSchema: "justina",
                    principalTable: "AttendanceChecklists",
                    principalColumn: "AttendanceId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AttendanceChecklistItem_AttendanceChecklistId",
            schema: "justina",
            table: "AttendanceChecklistItem",
            column: "AttendanceChecklistId");

        migrationBuilder.CreateIndex(
            name: "IX_AttendanceChecklists_TemplateId",
            schema: "justina",
            table: "AttendanceChecklists",
            column: "TemplateId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AttendanceChecklistItem",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "AttendanceChecklists",
            schema: "justina");
    }
}
