using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioVoiceEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AcceptedAt",
                table: "MediaJobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CandidateSha256",
                table: "MediaJobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "MediaJobs",
                type: "character varying(35)",
                maxLength: 35,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Pace",
                table: "MediaJobs",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RightsApprovedAt",
                table: "MediaJobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Voice",
                table: "MediaJobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AcceptedAt",
                table: "MediaJobs");

            migrationBuilder.DropColumn(
                name: "CandidateSha256",
                table: "MediaJobs");

            migrationBuilder.DropColumn(
                name: "Language",
                table: "MediaJobs");

            migrationBuilder.DropColumn(
                name: "Pace",
                table: "MediaJobs");

            migrationBuilder.DropColumn(
                name: "RightsApprovedAt",
                table: "MediaJobs");

            migrationBuilder.DropColumn(
                name: "Voice",
                table: "MediaJobs");
        }
    }
}
