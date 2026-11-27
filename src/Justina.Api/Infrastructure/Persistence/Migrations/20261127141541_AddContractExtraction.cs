using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261127141541_AddContractExtraction : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "contract_extractions",
            schema: "justina",
            columns: table => new
            {
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                attempt = table.Column<int>(type: "integer", nullable: false),
                lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                result = table.Column<string>(type: "jsonb", nullable: true),
                failure_code = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_contract_extractions", x => x.document_id);
                table.CheckConstraint("ck_contract_extractions_status", "attempt >= 0 AND (\n    (status = 'pending' AND lease_until IS NULL AND result IS NULL AND failure_code IS NULL) OR\n    (status = 'processing' AND lease_until IS NOT NULL AND result IS NULL AND failure_code IS NULL) OR\n    (status = 'ready_for_review' AND lease_until IS NULL AND result IS NOT NULL AND failure_code IS NULL) OR\n    (status = 'failed' AND lease_until IS NULL AND result IS NULL AND failure_code IS NOT NULL)\n)");
                table.ForeignKey(
                    name: "FK_contract_extractions_documents_document_id",
                    column: x => x.document_id,
                    principalSchema: "justina",
                    principalTable: "documents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_contract_extractions_status_lease_until",
            schema: "justina",
            table: "contract_extractions",
            columns: new[] { "status", "lease_until" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "contract_extractions",
            schema: "justina");
    }
}
