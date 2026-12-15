using Justina.Api.Features.ContractExtraction;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261215200000_UpdateCommercialOpinion")]
public sealed class UpdateCommercialOpinion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
        UPDATE justina.ai_prompts SET "Prompt" = $new${CommercialOpinion.InitialPrompt}$new$
        WHERE "Activity" = 'parecer-comercial' AND "Prompt" = $old${CommercialOpinion.PreviousPrompt}$old$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) { }
}
