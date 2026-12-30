using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ProjectSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProjectSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseRevision = table.Column<long>(type: "bigint", nullable: false),
                    BaseReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<int>(type: "integer", nullable: false),
                    Compiler = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InputSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OutputSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectSources_GameReleases_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "GameReleases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProjectSources_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectSourceFiles",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectSourceFiles", x => new { x.SourceId, x.FileId });
                    table.ForeignKey(
                        name: "FK_ProjectSourceFiles_ProjectSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "ProjectSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProjectSourceFiles_WorkDraftFiles_FileId",
                        column: x => x.FileId,
                        principalTable: "WorkDraftFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSourceFiles_FileId",
                table: "ProjectSourceFiles",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSources_ExpiresAt",
                table: "ProjectSources",
                column: "ExpiresAt",
                filter: "\"ExpiresAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSources_GameId_Revision_ReleaseRevision",
                table: "ProjectSources",
                columns: new[] { "GameId", "Revision", "ReleaseRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSources_ReleaseId",
                table: "ProjectSources",
                column: "ReleaseId",
                unique: true);

            // Bind in the verifier's transaction, including a retry or an older worker during a rolling deployment.
            // Bulk expiration and deletion have the same cleanup semantics as single-item requests.
            migrationBuilder.Sql("""
                CREATE FUNCTION ayrport_bind_project_source() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NOT NEW."IsValidated" THEN
                        DELETE FROM "ProjectSources" WHERE "ReleaseId" = NEW."Id";
                    ELSIF TG_OP = 'INSERT' THEN
                        UPDATE "ProjectSources" SET "ReleaseId" = NEW."Id"
                        WHERE "Id" = NEW."Id" AND "GameId" = NEW."GameId" AND "OutputSha256" = NEW."Sha256"
                            AND "ExpiresAt" IS NULL AND "ReleaseId" IS NULL;
                        IF NOT FOUND AND EXISTS (SELECT 1 FROM "ProjectSources" WHERE "Id" = NEW."Id") THEN
                            RAISE EXCEPTION 'Project reservation does not match the verified output';
                        END IF;
                    END IF;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER "BindProjectSource" AFTER INSERT OR UPDATE OF "IsValidated"
                ON "GameReleases" FOR EACH ROW EXECUTE FUNCTION ayrport_bind_project_source();

                CREATE FUNCTION ayrport_release_project_reservation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    DELETE FROM "ProjectSources" WHERE "Id" = NEW."Id" AND "ReleaseId" IS NULL;
                    RETURN NULL;
                END $$;
                CREATE TRIGGER "ReleaseProjectReservation" AFTER UPDATE OF "Status" ON "GameUploads"
                FOR EACH ROW WHEN (NEW."Status" = 'Failed') EXECUTE FUNCTION ayrport_release_project_reservation();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "ReleaseProjectReservation" ON "GameUploads";
                DROP FUNCTION ayrport_release_project_reservation();
                DROP TRIGGER "BindProjectSource" ON "GameReleases";
                DROP FUNCTION ayrport_bind_project_source();
                """);
            migrationBuilder.DropTable(
                name: "ProjectSourceFiles");

            migrationBuilder.DropTable(
                name: "ProjectSources");
        }
    }
}
