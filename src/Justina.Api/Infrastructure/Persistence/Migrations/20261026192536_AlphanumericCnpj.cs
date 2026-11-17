using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261026192536_AlphanumericCnpj : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_partners_kind_identification",
            schema: "justina",
            table: "partners");

        migrationBuilder.AddCheckConstraint(
            name: "ck_partners_kind_identification",
            schema: "justina",
            table: "partners",
            sql: "(kind = 'individual' AND cpf ~ '^[0-9]{11}$' AND cnpj IS NULL) OR (kind = 'company' AND cnpj ~ '^[A-Z0-9]{12}[0-9]{2}$' AND cpf IS NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_partners_kind_identification",
            schema: "justina",
            table: "partners");

        migrationBuilder.AddCheckConstraint(
            name: "ck_partners_kind_identification",
            schema: "justina",
            table: "partners",
            sql: "(kind = 'individual' AND cpf ~ '^[0-9]{11}$' AND cnpj IS NULL) OR (kind = 'company' AND cnpj ~ '^[0-9]{14}$' AND cpf IS NULL)");
    }
}
