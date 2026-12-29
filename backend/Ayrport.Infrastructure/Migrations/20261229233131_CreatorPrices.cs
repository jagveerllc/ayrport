using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CreatorPrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CreatorPrice",
                table: "Games",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            // A title that becomes free, or stops asking for tips, is off sale at once.
            migrationBuilder.Sql("""
                CREATE OR REPLACE TRIGGER "WithdrawCreatorListing" AFTER UPDATE ON "Games"
                FOR EACH ROW WHEN (OLD."CreatorProduct" IS NOT NULL AND OLD."ActiveReleaseId" IS NOT NULL
                    AND OLD."IsPublished" AND OLD."Audience" = 'Public'
                    AND OLD."HiddenAt" IS NULL AND OLD."RetiredAt" IS NULL
                    AND (NOT NEW."IsPublished" OR NEW."Audience" <> 'Public'
                        OR NEW."ActiveReleaseId" IS DISTINCT FROM OLD."ActiveReleaseId"
                        OR NEW."LiveTitle" <> OLD."LiveTitle" OR NEW."HiddenAt" IS NOT NULL
                        OR NEW."LiveSuitability" IS DISTINCT FROM OLD."LiveSuitability"
                        OR (OLD."CreatorSale" AND NOT NEW."CreatorSale")
                        OR (OLD."CreatorTips" AND NOT NEW."CreatorTips")
                        OR NEW."RetiredAt" IS NOT NULL))
                EXECUTE FUNCTION ayrport_withdraw_listing();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE TRIGGER "WithdrawCreatorListing" AFTER UPDATE ON "Games"
                FOR EACH ROW WHEN (OLD."CreatorProduct" IS NOT NULL AND OLD."ActiveReleaseId" IS NOT NULL
                    AND OLD."IsPublished" AND OLD."Audience" = 'Public'
                    AND OLD."HiddenAt" IS NULL AND OLD."RetiredAt" IS NULL
                    AND (NOT NEW."IsPublished" OR NEW."Audience" <> 'Public'
                        OR NEW."ActiveReleaseId" IS DISTINCT FROM OLD."ActiveReleaseId"
                        OR NEW."LiveTitle" <> OLD."LiveTitle" OR NEW."HiddenAt" IS NOT NULL
                        OR NEW."LiveSuitability" IS DISTINCT FROM OLD."LiveSuitability"
                        OR NEW."RetiredAt" IS NOT NULL))
                EXECUTE FUNCTION ayrport_withdraw_listing();
                """);

            migrationBuilder.DropColumn(
                name: "CreatorPrice",
                table: "Games");
        }
    }
}
