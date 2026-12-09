using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261209120000_InternalAccessCodes")]
public sealed class InternalAccessCodes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE justina.partner_access_codes
            ALTER COLUMN partner_id DROP NOT NULL,
            ALTER COLUMN contact_id DROP NOT NULL,
            ADD CONSTRAINT ck_access_codes_scope CHECK ((partner_id IS NULL) = (contact_id IS NULL));
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM justina.partner_access_codes WHERE partner_id IS NULL;
        ALTER TABLE justina.partner_access_codes
            DROP CONSTRAINT ck_access_codes_scope,
            ALTER COLUMN partner_id SET NOT NULL,
            ALTER COLUMN contact_id SET NOT NULL;
        """);
}
