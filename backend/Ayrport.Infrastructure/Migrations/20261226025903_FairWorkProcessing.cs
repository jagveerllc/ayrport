using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FairWorkProcessing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PendingWorkId",
                table: "GameMedia",
                type: "uuid",
                nullable: true);

            // Only mark uploads explicitly identified by a surviving assistant plan.
            // Ordinary studio pictures can also be unreferenced between edits.
            migrationBuilder.Sql("""
                UPDATE "GameMedia" AS media
                SET "PendingWorkId" = pending."Id"
                FROM "PendingWorks" AS pending
                CROSS JOIN LATERAL jsonb_array_elements(pending."PlanJson"::jsonb -> 'files') AS file
                WHERE pending."GameId" = media."GameId" AND file->>'kind' = 'picture'
                  AND file->>'id' = media."Id"::text AND media."PendingWorkId" IS NULL
                  AND media."DeletedAt" IS NULL
                """);

            migrationBuilder.CreateIndex(
                name: "IX_PendingWorks_CreatedAt_Id",
                table: "PendingWorks",
                columns: new[] { "CreatedAt", "Id" },
                filter: "\"State\" = 'Checking'");

            migrationBuilder.CreateIndex(
                name: "IX_GameMedia_PendingWorkId",
                table: "GameMedia",
                column: "PendingWorkId",
                filter: "\"PendingWorkId\" IS NOT NULL AND \"DeletedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PendingWorks_CreatedAt_Id",
                table: "PendingWorks");

            migrationBuilder.DropIndex(
                name: "IX_GameMedia_PendingWorkId",
                table: "GameMedia");

            migrationBuilder.DropColumn(
                name: "PendingWorkId",
                table: "GameMedia");
        }
    }
}
