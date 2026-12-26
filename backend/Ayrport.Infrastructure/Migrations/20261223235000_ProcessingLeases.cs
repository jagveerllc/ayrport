using Microsoft.EntityFrameworkCore.Migrations;

namespace Ayrport.Infrastructure.Migrations;

/// <summary>Short-lived coordination rows accessed only with atomic PostgreSQL statements.</summary>
public partial class ProcessingLeases : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "ProcessingLeases" (
            "Resource" text PRIMARY KEY, "Owner" uuid NOT NULL, "ExpiresAt" timestamptz NOT NULL
        );
        CREATE INDEX "IX_ProcessingLeases_ExpiresAt" ON "ProcessingLeases" ("ExpiresAt");
        CREATE TABLE "WithdrawnPostLimits" (
            "RateKey" text NOT NULL, "CreatedAt" timestamptz NOT NULL
        );
        CREATE INDEX "IX_WithdrawnPostLimits_CreatedAt" ON "WithdrawnPostLimits" ("CreatedAt");
        CREATE INDEX "IX_WithdrawnPostLimits_RateKey" ON "WithdrawnPostLimits" ("RateKey");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE "WithdrawnPostLimits";
        DROP TABLE "ProcessingLeases";
        """);
}
