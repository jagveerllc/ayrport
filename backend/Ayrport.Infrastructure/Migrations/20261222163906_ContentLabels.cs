using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ContentLabels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ApprovedStory",
                table: "GameLaunches",
                newName: "ApprovedNotice");

            migrationBuilder.AddColumn<string>(
                name: "ContentNotes",
                table: "Games",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LiveContentNotes",
                table: "Games",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LiveSuitability",
                table: "Games",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "general");

            migrationBuilder.AddColumn<string>(
                name: "Suitability",
                table: "Games",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "general");

            // Stories kept their label among their details.
            migrationBuilder.Sql("""
                UPDATE "Games" SET
                    "Suitability" = COALESCE("Story" ->> 'Suitability', 'general'),
                    "ContentNotes" = COALESCE("Story" ->> 'ContentNotes', ''),
                    "LiveSuitability" = COALESCE("LiveStory" ->> 'Suitability', 'general'),
                    "LiveContentNotes" = COALESCE("LiveStory" ->> 'ContentNotes', ''),
                    "Story" = "Story" - 'Suitability' - 'ContentNotes',
                    "LiveStory" = "LiveStory" - 'Suitability' - 'ContentNotes'
                WHERE "Kind" = 'story';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentNotes",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "LiveContentNotes",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "LiveSuitability",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "Suitability",
                table: "Games");

            migrationBuilder.RenameColumn(
                name: "ApprovedNotice",
                table: "GameLaunches",
                newName: "ApprovedStory");
        }
    }
}
