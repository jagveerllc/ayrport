using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StudioMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nothing uses these two any more, and what people wrote there goes now. The version before still reads them while this runs, so a
            // later release drops the tables.
            migrationBuilder.Sql("""DELETE FROM "MediaJobs"; DELETE FROM "MediaCharges";""");

            migrationBuilder.AddColumn<string>(
                name: "Made",
                table: "WorkAsks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Picture",
                table: "WorkAsks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Voice",
                table: "WorkAsks",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Made",
                table: "WorkAsks");

            migrationBuilder.DropColumn(
                name: "Picture",
                table: "WorkAsks");

            migrationBuilder.DropColumn(
                name: "Voice",
                table: "WorkAsks");
        }
    }
}
