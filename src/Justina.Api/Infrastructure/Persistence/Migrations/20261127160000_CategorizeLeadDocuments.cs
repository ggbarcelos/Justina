using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261127160000_CategorizeLeadDocuments")]
public sealed class CategorizeLeadDocuments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "category", schema: "justina", table: "documents", maxLength: 24,
            nullable: false, defaultValue: "other");
        migrationBuilder.Sql("""
            UPDATE justina.documents document SET category = 'bank_contract'
            WHERE EXISTS (
                SELECT 1 FROM justina.contract_extractions extraction WHERE extraction.document_id = document.id
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "category", schema: "justina", table: "documents");
}
