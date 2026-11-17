using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261027185020_T129LeadPartyKind : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "party_kind",
            schema: "justina",
            table: "leads",
            type: "character varying(24)",
            maxLength: 24,
            nullable: false,
            defaultValue: "unknown");

        migrationBuilder.AddCheckConstraint(
            name: "ck_leads_party_kind",
            schema: "justina",
            table: "leads",
            sql: "party_kind IN ('unknown', 'individual', 'company')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_leads_party_kind",
            schema: "justina",
            table: "leads");

        migrationBuilder.DropColumn(
            name: "party_kind",
            schema: "justina",
            table: "leads");
    }
}
