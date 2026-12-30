using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Ayrport.Infrastructure.Migrations;

[DbContext(typeof(AyrportDbContext))]
[Migration("20261230233700_ProviderSpending")]
public sealed class ProviderSpending : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "ProviderReservations"
            ADD COLUMN "CostMicros" bigint NOT NULL DEFAULT 0 CHECK ("CostMicros" >= 0),
            ADD COLUMN "Unconfirmed" boolean NOT NULL DEFAULT false;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "ProviderReservations" DROP COLUMN "CostMicros", DROP COLUMN "Unconfirmed";
        """);
}
