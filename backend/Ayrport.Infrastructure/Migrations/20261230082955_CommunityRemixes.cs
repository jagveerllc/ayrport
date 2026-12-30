using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CommunityRemixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RemixCopies",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Recipient = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    GrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Grantor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SourceGameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Credit = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TermsVersion = table.Column<string>(type: "text", nullable: false),
                    Terms = table.Column<string>(type: "text", nullable: false),
                    Components = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemixCopies", x => x.GameId);
                    table.ForeignKey(
                        name: "FK_RemixCopies_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RemixGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceGameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Grantor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Credit = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    TermsVersion = table.Column<string>(type: "text", nullable: false),
                    Terms = table.Column<string>(type: "text", nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Components = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WithdrawnAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemixGrants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RemixGrants_Games_SourceGameId",
                        column: x => x.SourceGameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RemixCopies_Recipient_RequestId",
                table: "RemixCopies",
                columns: new[] { "Recipient", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RemixCopies_SourceGameId_ReleaseId",
                table: "RemixCopies",
                columns: new[] { "SourceGameId", "ReleaseId" });

            migrationBuilder.CreateIndex(
                name: "IX_RemixGrants_CreatedAt",
                table: "RemixGrants",
                column: "CreatedAt",
                filter: "\"WithdrawnAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RemixGrants_SourceGameId",
                table: "RemixGrants",
                column: "SourceGameId",
                unique: true,
                filter: "\"WithdrawnAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RemixCopies");

            migrationBuilder.DropTable(
                name: "RemixGrants");
        }
    }
}
