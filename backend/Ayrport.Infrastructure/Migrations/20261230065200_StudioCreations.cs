using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Ayrport.Infrastructure.Migrations;

[DbContext(typeof(AyrportDbContext))]
[Migration("20261230065200_StudioCreations")]
public sealed class StudioCreations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "StudioCreations" (
            "Key" varchar(64) PRIMARY KEY,
            "Request" varchar(64) NOT NULL,
            "GameId" uuid NOT NULL UNIQUE REFERENCES "Games" ("Id") ON DELETE CASCADE
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("StudioCreations");
}
