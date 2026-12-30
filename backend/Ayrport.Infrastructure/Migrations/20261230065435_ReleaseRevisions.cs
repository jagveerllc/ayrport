using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReleaseRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ReleaseRevision",
                table: "WorkDrafts",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReleaseRevisions",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseRevisions", x => x.GameId);
                    table.ForeignKey(
                        name: "FK_ReleaseRevisions_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Inserts cover editions and both upload workers, regardless of when an upload started.
            // Keep the counter off Games: changing its xmin would conflict with the same writer's listing update.
            // The title lock pairs with DraftStore.LockAsync even before the first counter row exists.
            migrationBuilder.Sql("""
                CREATE FUNCTION ayrport_advance_release_revision() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    title_id uuid := CASE WHEN TG_OP = 'DELETE' THEN OLD."GameId" ELSE NEW."GameId" END;
                BEGIN
                    IF TG_OP = 'UPDATE' AND OLD."IsValidated" = NEW."IsValidated" THEN RETURN NULL; END IF;
                    PERFORM 1 FROM "Games" WHERE "Id" = title_id FOR NO KEY UPDATE;
                    IF FOUND THEN
                        INSERT INTO "ReleaseRevisions" ("GameId", "Revision") VALUES (title_id, 1)
                        ON CONFLICT ("GameId") DO UPDATE SET "Revision" = "ReleaseRevisions"."Revision" + 1;
                    END IF;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER "AdvanceReleaseRevision" AFTER INSERT OR DELETE OR UPDATE OF "IsValidated"
                ON "GameReleases" FOR EACH ROW EXECUTE FUNCTION ayrport_advance_release_revision();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "AdvanceReleaseRevision" ON "GameReleases";
                DROP FUNCTION ayrport_advance_release_revision();
                """);

            migrationBuilder.DropTable(
                name: "ReleaseRevisions");

            migrationBuilder.DropColumn(
                name: "ReleaseRevision",
                table: "WorkDrafts");
        }
    }
}
