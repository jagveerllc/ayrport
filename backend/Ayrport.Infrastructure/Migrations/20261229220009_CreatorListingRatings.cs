using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CreatorListingRatings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A new content rating sends every kind of title back to review, not only stories.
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
                        OR (OLD."Kind"='story' AND NEW."LiveSuitability" IS DISTINCT FROM OLD."LiveSuitability")
                        OR NEW."RetiredAt" IS NOT NULL))
                EXECUTE FUNCTION ayrport_withdraw_listing();
                """);
        }
    }
}
