using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SharedProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HiddenProfiles");

            migrationBuilder.DropTable(
                name: "PlayerNames");

            migrationBuilder.DropColumn(
                name: "LivePublisherName",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "PublisherName",
                table: "Games");

            migrationBuilder.CreateTable(
                name: "NamedPlayers",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NamedPlayers", x => x.Subject);
                });

            migrationBuilder.CreateTable(
                name: "ProfileRelations",
                columns: table => new
                {
                    SourceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TargetId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MadeHere = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProfileRelations", x => new { x.SourceId, x.Kind, x.TargetId });
                });

            migrationBuilder.CreateTable(
                name: "Profiles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sub = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    TeamId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Handle = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    OldHandles = table.Column<List<string>>(type: "text[]", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Bio = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Links = table.Column<List<string>>(type: "text[]", nullable: false),
                    Picture = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Hidden = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Profiles", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameScores_Subject",
                table: "GameScores",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_ProfileRelations_TargetId_Kind",
                table: "ProfileRelations",
                columns: new[] { "TargetId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_Handle",
                table: "Profiles",
                column: "Handle");

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_Picture",
                table: "Profiles",
                column: "Picture");

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_Sub",
                table: "Profiles",
                column: "Sub");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NamedPlayers");

            migrationBuilder.DropTable(
                name: "ProfileRelations");

            migrationBuilder.DropTable(
                name: "Profiles");

            migrationBuilder.DropIndex(
                name: "IX_GameScores_Subject",
                table: "GameScores");

            migrationBuilder.AddColumn<string>(
                name: "LivePublisherName",
                table: "Games",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PublisherName",
                table: "Games",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "HiddenProfiles",
                columns: table => new
                {
                    WorkspaceId = table.Column<string>(type: "text", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HiddenProfiles", x => x.WorkspaceId);
                });

            migrationBuilder.CreateTable(
                name: "PlayerNames",
                columns: table => new
                {
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerNames", x => x.Subject);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HiddenProfiles_Subject",
                table: "HiddenProfiles",
                column: "Subject");
        }
    }
}
