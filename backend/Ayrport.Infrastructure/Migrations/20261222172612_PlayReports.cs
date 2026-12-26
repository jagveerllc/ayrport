using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PlayReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameLoadTimes");

            migrationBuilder.DropColumn(
                name: "LoadMilliseconds",
                table: "GameLaunches");

            migrationBuilder.CreateTable(
                name: "GameErrors",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    File = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    Line = table.Column<int>(type: "integer", nullable: false),
                    Column = table.Column<int>(type: "integer", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameErrors", x => new { x.GameId, x.Day, x.ReleaseId, x.File, x.Line, x.Column, x.Type });
                    table.ForeignKey(
                        name: "FK_GameErrors_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GamePlays",
                columns: table => new
                {
                    LaunchId = table.Column<Guid>(type: "uuid", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Device = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    LoadMilliseconds = table.Column<int>(type: "integer", nullable: true),
                    Seconds = table.Column<int>(type: "integer", nullable: true),
                    Errors = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GamePlays", x => x.LaunchId);
                    table.ForeignKey(
                        name: "FK_GamePlays_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameErrors_Day",
                table: "GameErrors",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_GamePlays_Day",
                table: "GamePlays",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_GamePlays_GameId_Day",
                table: "GamePlays",
                columns: new[] { "GameId", "Day" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameErrors");

            migrationBuilder.DropTable(
                name: "GamePlays");

            migrationBuilder.AddColumn<int>(
                name: "LoadMilliseconds",
                table: "GameLaunches",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GameLoadTimes",
                columns: table => new
                {
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Bucket = table.Column<short>(type: "smallint", nullable: false),
                    Plays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLoadTimes", x => new { x.GameId, x.Day, x.Bucket });
                    table.ForeignKey(
                        name: "FK_GameLoadTimes_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameLoadTimes_Day",
                table: "GameLoadTimes",
                column: "Day");
        }
    }
}
