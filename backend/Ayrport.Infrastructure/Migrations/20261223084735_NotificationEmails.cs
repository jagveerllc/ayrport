using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class NotificationEmails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "Editing",
                table: "NotificationStates",
                type: "character varying(64)[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MailedAt",
                table: "NotificationStates",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationStates_Editing",
                table: "NotificationStates",
                column: "Editing")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "IX_GameComments_CreatedAt",
                table: "GameComments",
                column: "CreatedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NotificationStates_Editing",
                table: "NotificationStates");

            migrationBuilder.DropIndex(
                name: "IX_GameComments_CreatedAt",
                table: "GameComments");

            migrationBuilder.DropColumn(
                name: "Editing",
                table: "NotificationStates");

            migrationBuilder.DropColumn(
                name: "MailedAt",
                table: "NotificationStates");
        }
    }
}
