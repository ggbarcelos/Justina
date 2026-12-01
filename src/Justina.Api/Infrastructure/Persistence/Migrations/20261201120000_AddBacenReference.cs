using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261201120000_AddBacenReference")]
public sealed class AddBacenReference : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name: "bacen_reference", schema: "justina", table: "contract_extractions", type: "jsonb", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "bacen_reference", schema: "justina", table: "contract_extractions");
}
