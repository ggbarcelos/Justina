using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261209110000_BootstrapSuperadmin")]
public sealed class BootstrapSuperadmin : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO justina.identity_roles ("Id", "Name", "NormalizedName", "ConcurrencyStamp")
        SELECT gen_random_uuid(), 'superadmin', 'SUPERADMIN', gen_random_uuid()::text
        WHERE NOT EXISTS (SELECT 1 FROM justina.identity_roles WHERE "NormalizedName" = 'SUPERADMIN');

        INSERT INTO justina.identity_user_roles ("UserId", "RoleId")
        SELECT identity_user."Id", identity_role."Id"
        FROM justina.bootstrap_state bootstrap
        JOIN justina.admin_users admin_user ON admin_user.id = bootstrap.admin_user_id
        JOIN justina.identity_users identity_user ON identity_user.admin_user_id = admin_user.id
        JOIN justina.identity_roles identity_role ON identity_role."NormalizedName" = 'SUPERADMIN'
        WHERE bootstrap.id = 1 AND admin_user.audience = 'internal' AND admin_user.partner_contact_id IS NULL
        ON CONFLICT ("UserId", "RoleId") DO NOTHING;
        """);

    // Never remove an assigned administrative privilege automatically on rollback.
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
