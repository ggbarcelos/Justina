using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261024161348_T106CanonicalOrganizerTenant : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_organizer_schedules_identity",
            schema: "justina",
            table: "organizer_schedules");

        migrationBuilder.AddCheckConstraint(
            name: "ck_organizer_schedules_identity",
            schema: "justina",
            table: "organizer_schedules",
            sql: "tenant_id = btrim(tenant_id, U&'\\0009\\000A\\000B\\000C\\000D\\0020\\0085\\00A0\\1680\\2000\\2001\\2002\\2003\\2004\\2005\\2006\\2007\\2008\\2009\\200A\\2028\\2029\\202F\\205F\\3000') AND length(tenant_id) > 0 AND organizer_mailbox = lower(btrim(organizer_mailbox, U&'\\0009\\000A\\000B\\000C\\000D\\0020\\0085\\00A0\\1680\\2000\\2001\\2002\\2003\\2004\\2005\\2006\\2007\\2008\\2009\\200A\\2028\\2029\\202F\\205F\\3000')) AND length(organizer_mailbox) > 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_organizer_schedules_identity",
            schema: "justina",
            table: "organizer_schedules");

        migrationBuilder.AddCheckConstraint(
            name: "ck_organizer_schedules_identity",
            schema: "justina",
            table: "organizer_schedules",
            sql: "length(btrim(tenant_id)) > 0 AND organizer_mailbox = lower(btrim(organizer_mailbox)) AND length(organizer_mailbox) > 0");
    }
}
