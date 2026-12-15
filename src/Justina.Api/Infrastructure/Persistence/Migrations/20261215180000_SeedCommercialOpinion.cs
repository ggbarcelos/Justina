using Justina.Api.Features.ContractExtraction;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261215180000_SeedCommercialOpinion")]
public sealed class SeedCommercialOpinion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
        INSERT INTO justina.ai_prompts ("Activity", "Model", "Prompt", "Enabled")
        VALUES ('parecer-comercial', 'openai/gpt-6-luna', $prompt${CommercialOpinion.PreviousPrompt}$prompt$, false)
        ON CONFLICT ("Activity") DO NOTHING;
        """);

    // Preserve administrator edits and configurations that predate the migration.
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
