using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <summary>What titles had before their labels, and the day that a deleted workspace used to wait.</summary>
    public partial class UnusedColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Safe since 0.24.0
            migrationBuilder.DropColumn(name: "Genres", table: "Games");
            // Safe since 0.24.0
            migrationBuilder.DropColumn(name: "LiveGenres", table: "Games");
            // Safe since 0.24.0
            migrationBuilder.DropColumn(name: "Players", table: "Games");
            // Safe since 0.24.0
            migrationBuilder.DropColumn(name: "LivePlayers", table: "Games");
            // Safe since 0.24.0
            migrationBuilder.DropColumn(name: "UnknownSince", table: "WorkspaceRetention");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var column in new[] { "Genres", "LiveGenres", "Players", "LivePlayers" })
                migrationBuilder.AddColumn<string[]>(name: column, table: "Games", type: "text[]", nullable: false,
                    defaultValueSql: "'{}'::text[]");
            migrationBuilder.AddColumn<DateTimeOffset>(name: "UnknownSince", table: "WorkspaceRetention",
                type: "timestamp with time zone", nullable: true);
        }
    }
}
