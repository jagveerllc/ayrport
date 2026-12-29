using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CreatorListings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CreatorProduct",
                table: "Games",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CreatorSale",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CreatorTips",
                table: "Games",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Bulk moderation, deletion and lost-rights updates do not all go through Studio.
            // Store the old release atomically, even when a takedown removes its identity.
            migrationBuilder.Sql("""
                CREATE TABLE "CreatorWithdrawals" (
                    "Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    "Product" varchar(128) NOT NULL,
                    "Title" uuid NOT NULL,
                    "Release" uuid NOT NULL,
                    "Ready" timestamptz NOT NULL DEFAULT now()
                );
                CREATE INDEX "IX_CreatorWithdrawals_Title" ON "CreatorWithdrawals" ("Title");
                CREATE INDEX "IX_CreatorWithdrawals_Ready" ON "CreatorWithdrawals" ("Ready");
                CREATE FUNCTION ayrport_withdraw_listing() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO "CreatorWithdrawals" ("Product", "Title", "Release")
                    VALUES (OLD."CreatorProduct", OLD."Id", OLD."ActiveReleaseId");
                    RETURN NEW;
                END $$;
                CREATE TRIGGER "WithdrawCreatorListing" AFTER UPDATE ON "Games"
                FOR EACH ROW WHEN (OLD."CreatorProduct" IS NOT NULL AND OLD."ActiveReleaseId" IS NOT NULL
                    AND OLD."IsPublished" AND OLD."Audience" = 'Public'
                    AND OLD."HiddenAt" IS NULL AND OLD."RetiredAt" IS NULL
                    AND (NOT NEW."IsPublished" OR NEW."Audience" <> 'Public'
                        OR NEW."ActiveReleaseId" IS DISTINCT FROM OLD."ActiveReleaseId"
                        OR NEW."LiveTitle" <> OLD."LiveTitle" OR NEW."HiddenAt" IS NOT NULL
                        OR (OLD."Kind"='story' AND NEW."LiveSuitability" IS DISTINCT FROM OLD."LiveSuitability")
                        OR NEW."RetiredAt" IS NOT NULL))
                EXECUTE FUNCTION ayrport_withdraw_listing();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "WithdrawCreatorListing" ON "Games";
                DROP FUNCTION ayrport_withdraw_listing();
                DROP TABLE "CreatorWithdrawals";
                """);

            migrationBuilder.DropColumn(
                name: "CreatorProduct",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "CreatorSale",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "CreatorTips",
                table: "Games");
        }
    }
}
