using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <summary>
    /// Genres, players and the fixed story formats become the labels that the operator sets (Catalog:Labels). What titles
    /// have is kept under the names that examples/labels.json uses. A game keeps one genre, a narrower one than arcade or
    /// casual where it has one. The version before still reads the old columns while this one starts, so they stay: the
    /// next release's migration drops Genres, LiveGenres, Players and LivePlayers.
    /// </summary>
    public partial class CatalogLabels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(name: "Labels", table: "Games", type: "text[]", nullable: false,
                defaultValueSql: "'{}'::text[]");
            migrationBuilder.AddColumn<string[]>(name: "LiveLabels", table: "Games", type: "text[]", nullable: false,
                defaultValueSql: "'{}'::text[]");
            migrationBuilder.Sql($"""
                UPDATE "Games" SET
                    "Labels" = {Labels("Genres", "Players", "Story")},
                    "LiveLabels" = {Labels("LiveGenres", "LivePlayers", "LiveStory")};
                """);
        }

        private static string Labels(string genres, string players, string story) => $"""
            ARRAY(SELECT 'genre:' || genre FROM unnest("{genres}") WITH ORDINALITY AS genres(genre, place)
                ORDER BY genre IN ('arcade', 'casual'), place LIMIT 1) ||
            CASE WHEN "{players}" = '{"{}"}' THEN '{"{}"}'::text[]
                ELSE ARRAY['multiplayer:' || ("{players}" && ARRAY['together', 'online'])::text] END ||
            CASE WHEN "{story}" IS NULL THEN '{"{}"}'::text[] ELSE ARRAY[
                'style:' || CASE "{story}"->>'Format' WHEN 'motion-comic' THEN 'motion-comic'
                    WHEN 'cinematic-short' THEN 'animated' ELSE 'illustrated' END,
                'audience-participation:' || coalesce("{story}"->>'Interactive', 'false')] END
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "Labels", table: "Games");
            migrationBuilder.DropColumn(name: "LiveLabels", table: "Games");
        }
    }
}
