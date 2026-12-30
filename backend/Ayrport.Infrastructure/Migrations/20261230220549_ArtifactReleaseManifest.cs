using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ArtifactReleaseManifest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ArtifactJson",
                table: "GameReleases",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameReleases_ArtifactJson",
                table: "GameReleases",
                column: "ArtifactJson",
                filter: "\"ArtifactJson\" IS NOT NULL")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "jsonb_path_ops" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_GameReleases_OneDeclaration",
                table: "GameReleases",
                sql: "\"ArtifactJson\" IS NULL OR (\"NativeJson\" IS NULL AND \"StoryManifestJson\" IS NULL AND jsonb_typeof(\"ArtifactJson\") = 'object')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_GameReleases_ArtifactJson",
                table: "GameReleases");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GameReleases_OneDeclaration",
                table: "GameReleases");

            migrationBuilder.DropColumn(
                name: "ArtifactJson",
                table: "GameReleases");
        }
    }
}
