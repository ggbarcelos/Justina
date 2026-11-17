using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261103165419_IndividualOutlookConnections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "outlook_connections",
            schema: "justina",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                ProtectedRefreshToken = table.Column<string>(type: "text", nullable: true),
                Account = table.Column<string>(type: "text", nullable: true),
                State = table.Column<string>(type: "text", nullable: true),
                ProtectedVerifier = table.Column<string>(type: "text", nullable: true),
                SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_outlook_connections", x => x.UserId);
                table.ForeignKey(
                    name: "FK_outlook_connections_admin_users_UserId",
                    column: x => x.UserId,
                    principalSchema: "justina",
                    principalTable: "admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "outlook_connections",
            schema: "justina");
    }
}
