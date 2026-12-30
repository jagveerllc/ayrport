using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Ayrport.Infrastructure.Migrations;

[DbContext(typeof(AyrportDbContext))]
[Migration("20261230071000_ProviderReservations")]
public sealed class ProviderReservations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "ProviderReservations" (
            "Receipt" varchar(64) PRIMARY KEY,
            "Workspace" varchar(64),
            "Person" varchar(64),
            "Started" timestamptz NOT NULL,
            "Lease" timestamptz,
            "Tokens" bigint NOT NULL CHECK ("Tokens" >= 0)
        );
        CREATE INDEX "IX_ProviderReservations_Started" ON "ProviderReservations" ("Started");
        CREATE INDEX "IX_ProviderReservations_Lease" ON "ProviderReservations" ("Lease") WHERE "Lease" IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("ProviderReservations");
}
