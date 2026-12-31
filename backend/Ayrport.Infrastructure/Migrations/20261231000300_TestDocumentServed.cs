using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Ayrport.Infrastructure.Migrations;

[DbContext(typeof(AyrportDbContext))]
[Migration("20261231000300_TestDocumentServed")]
public sealed class TestDocumentServed : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<DateTimeOffset>("ServedAt", "ArtifactTests", "timestamp with time zone", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("ServedAt", "ArtifactTests");
}
