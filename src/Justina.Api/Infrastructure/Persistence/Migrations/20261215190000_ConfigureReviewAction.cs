using Justina.Api.Features.ContractExtraction;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261215190000_ConfigureReviewAction")]
public sealed class ConfigureReviewAction : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
        ALTER TABLE justina.ai_prompts ADD COLUMN "DisplayName" text;
        INSERT INTO justina.ai_prompts ("Activity", "Model", "Prompt", "Enabled")
        VALUES ('revisao-propostas-contrato',
            COALESCE((SELECT "Model" FROM justina.ai_prompts WHERE "Activity" = 'extracao-dados-bancarios'), 'openai/gpt-6-luna'),
            $prompt${OpenRouterContractClient.InitialReviewPrompt}$prompt$, false)
        ON CONFLICT ("Activity") DO NOTHING;
        UPDATE justina.ai_prompts SET "DisplayName" = CASE "Activity"
            WHEN 'extracao-dados-bancarios' THEN 'Extração de dados bancários'
            WHEN 'revisao-propostas-contrato' THEN 'Revisão de propostas do contrato'
            WHEN 'parecer-comercial' THEN 'Parecer comercial'
            ELSE "Activity" END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "DisplayName", schema: "justina", table: "ai_prompts");
}
