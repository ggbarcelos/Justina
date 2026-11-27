using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261127170000_AddContractReviewRevisions")]
public sealed class AddContractReviewRevisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "contract_review_revisions",
            schema: "justina",
            columns: table => new
            {
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                saved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                fields = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contract_review_revisions", item => new { item.document_id, item.revision });
                table.CheckConstraint("ck_contract_review_revision_positive", "revision > 0");
                table.ForeignKey("FK_contract_review_revisions_contract_extractions_document_id",
                    item => item.document_id, principalSchema: "justina", principalTable: "contract_extractions",
                    principalColumn: "document_id", onDelete: ReferentialAction.Restrict);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "contract_review_revisions", schema: "justina");
}
