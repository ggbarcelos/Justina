using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261021180000_InitialJustinaSchema")]
public sealed class InitialJustinaSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(name: JustinaDbContext.SchemaName);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropSchema(name: JustinaDbContext.SchemaName);
    }
}
