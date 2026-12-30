using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LinkTrackOrigins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TranscriptSha256",
                table: "MediaJobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AudioAssetOrigins",
                columns: table => new
                {
                    AudioId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AudioAssetOrigins", x => new { x.AudioId, x.VersionId });
                    table.ForeignKey(
                        name: "FK_AudioAssetOrigins_AudioAssets_AudioId",
                        column: x => x.AudioId,
                        principalTable: "AudioAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AudioAssetOrigins_WorkspaceAssets_VersionId",
                        column: x => x.VersionId,
                        principalTable: "WorkspaceAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AudioAssetOrigins_VersionId",
                table: "AudioAssetOrigins",
                column: "VersionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AudioAssetOrigins");

            migrationBuilder.DropColumn(
                name: "TranscriptSha256",
                table: "MediaJobs");
        }
    }
}
