using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Justina.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(JustinaDbContext))]
[Migration("20261130180000_AddOpenRouter")]
public sealed class AddOpenRouter : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE justina.ai_prompts ("Activity" text PRIMARY KEY, "Model" text NOT NULL,
            "Prompt" text NOT NULL, "Enabled" boolean NOT NULL);
        CREATE TABLE justina.ai_budget ("Id" integer PRIMARY KEY, "AlertBelowUsd" numeric NOT NULL);
        CREATE TABLE justina.ai_usage ("Id" uuid PRIMARY KEY, "Activity" text NOT NULL,
            "Model" text NOT NULL, "At" timestamptz NOT NULL, "CostUsd" numeric, "Status" text NOT NULL);
        CREATE INDEX "IX_ai_usage_At" ON justina.ai_usage ("At");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE justina.ai_usage, justina.ai_budget, justina.ai_prompts;
        """);
}
