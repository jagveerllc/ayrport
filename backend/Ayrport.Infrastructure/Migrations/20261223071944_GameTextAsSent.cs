using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <summary>
    /// What games save and send stays exactly the text they sent. jsonb refuses a zero character and half an emoji,
    /// which JavaScript writes when a text is cut, and changes numbers and the order of keys. The version before keeps
    /// working: PostgreSQL turns the jsonb it writes into json.
    /// </summary>
    public partial class GameTextAsSent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Safe since 0.24.0
            migrationBuilder.AlterColumn<string>(
                name: "DataJson",
                table: "GameSaves",
                type: "json",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "jsonb");

            // Safe since 0.24.0
            migrationBuilder.AlterColumn<string>(
                name: "DataJson",
                table: "GameRoomMessages",
                type: "json",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "jsonb");

            // Safe since 0.24.0
            migrationBuilder.AlterColumn<string>(
                name: "DataJson",
                table: "GamePreferences",
                type: "json",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "jsonb");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "DataJson",
                table: "GameSaves",
                type: "jsonb",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "json");

            migrationBuilder.AlterColumn<string>(
                name: "DataJson",
                table: "GameRoomMessages",
                type: "jsonb",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "json");

            migrationBuilder.AlterColumn<string>(
                name: "DataJson",
                table: "GamePreferences",
                type: "jsonb",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "json");
        }
    }
}
