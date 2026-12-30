using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <summary>
    /// The byline, the language and the other details of a poem, graphic or track move from its versions to the title, where a
    /// story has them. <c>Story</c> and <c>LiveStory</c> stay for 0.54.0.
    /// </summary>
    public partial class WorkMetadataOnTitles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "CK_Games_PublicationKind", table: "Games");
            migrationBuilder.AddColumn<string>(name: "Work", table: "Games", type: "jsonb", nullable: true);
            migrationBuilder.AddColumn<string>(name: "LiveWork", table: "Games", type: "jsonb", nullable: true);
            migrationBuilder.Sql("""
                UPDATE "Games" SET
                    "Work" = '{"License": "", "Process": ""}'::jsonb || "Story",
                    "LiveWork" = '{"License": "", "Process": ""}'::jsonb || "LiveStory"
                WHERE "Kind" = 'story';

                -- From the live version, or the newest one. A title without a version gets its workspace's name as the byline.
                UPDATE "Games" g SET
                    "Work" = w.work, "LiveWork" = w.work,
                    "Tags" = CASE WHEN cardinality(g."Tags") = 0 THEN w.tags ELSE g."Tags" END,
                    "LiveTags" = CASE WHEN cardinality(g."LiveTags") = 0 THEN w.tags ELSE g."LiveTags" END,
                    "ContentNotes" = CASE WHEN g."ContentNotes" = '' THEN w.notes ELSE g."ContentNotes" END,
                    "LiveContentNotes" = CASE WHEN g."LiveContentNotes" = '' THEN w.notes ELSE g."LiveContentNotes" END
                FROM (
                    SELECT t."Id",
                        jsonb_build_object(
                            'Author', COALESCE(e.edition ->> 'author',
                                (SELECT COALESCE(p."Name", p."Handle") FROM "Profiles" p WHERE p."Id" = t."WorkspaceId" AND t."RetiredAt" IS NULL), ''),
                            'Language', COALESCE(e.edition ->> 'language', 'en'),
                            'Credits', COALESCE(e.edition ->> 'credits', ''),
                            'License', COALESCE(e.edition ->> 'license', ''),
                            'Process', COALESCE(e.edition ->> 'process', ''),
                            'Accessibility', COALESCE(NULLIF(e.edition -> 'accessibility', 'null'), '[]'),
                            'Minutes', 0, 'Narrated', false) AS work,
                        ARRAY(SELECT tag FROM jsonb_array_elements_text(COALESCE(NULLIF(e.edition -> 'tags', 'null'), '[]'))
                            WITH ORDINALITY AS list(tag, place) WHERE length(tag) <= 30 ORDER BY place LIMIT 10) AS tags,
                        COALESCE(e.edition ->> 'contentNotes', '') AS notes
                    FROM "Games" t
                    LEFT JOIN LATERAL (
                        SELECT r."NativeJson"::jsonb AS edition FROM "GameReleases" r
                        WHERE r."GameId" = t."Id" AND r."NativeJson" IS NOT NULL
                        ORDER BY r."Id" IS NOT DISTINCT FROM t."ActiveReleaseId" DESC, r."CreatedAt" DESC LIMIT 1) e ON true
                    WHERE t."Kind" IN ('poem', 'image', 'track')) w
                WHERE g."Id" = w."Id";
                """);
            migrationBuilder.AddCheckConstraint(
                name: "CK_Games_PublicationKind",
                table: "Games",
                sql: "(\"Kind\" = 'game' AND \"Work\" IS NULL AND \"LiveWork\" IS NULL) OR \"Kind\" IN ('story', 'poem', 'image', 'track')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "CK_Games_PublicationKind", table: "Games");
            migrationBuilder.Sql("""UPDATE "Games" SET "Story" = "Work", "LiveStory" = "LiveWork" WHERE "Kind" = 'story';""");
            migrationBuilder.DropColumn(name: "Work", table: "Games");
            migrationBuilder.DropColumn(name: "LiveWork", table: "Games");
            migrationBuilder.AddCheckConstraint(
                name: "CK_Games_PublicationKind",
                table: "Games",
                sql: "(\"Kind\" IN ('game', 'poem', 'image', 'track') AND \"Story\" IS NULL AND \"LiveStory\" IS NULL) OR (\"Kind\" = 'story' AND \"Story\" IS NOT NULL AND \"LiveStory\" IS NOT NULL)");
        }
    }
}
