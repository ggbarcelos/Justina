using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261027190309_T130LeadTaxIdentifier : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "legal_name",
            schema: "justina",
            table: "leads",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "tax_identifier",
            schema: "justina",
            table: "leads",
            type: "character varying(14)",
            maxLength: 14,
            nullable: true);

        // Existing leads may have been classified before tax identifiers were collected.
        // Preserve them while enforcing the rule for all new or changed rows.
        migrationBuilder.Sql("""
            ALTER TABLE justina.leads ADD CONSTRAINT ck_leads_party_identification
            CHECK ((party_kind = 'unknown' AND tax_identifier IS NULL AND legal_name IS NULL)
                OR (party_kind = 'individual' AND tax_identifier ~ '^[0-9]{11}$' AND legal_name IS NULL)
                OR (party_kind = 'company' AND tax_identifier IS NOT NULL AND length(btrim(legal_name)) > 0)) NOT VALID;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_leads_party_identification",
            schema: "justina",
            table: "leads");

        migrationBuilder.DropColumn(
            name: "legal_name",
            schema: "justina",
            table: "leads");

        migrationBuilder.DropColumn(
            name: "tax_identifier",
            schema: "justina",
            table: "leads");
    }
}
