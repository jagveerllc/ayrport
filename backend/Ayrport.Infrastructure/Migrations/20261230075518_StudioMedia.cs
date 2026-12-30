using System;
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
            migrationBuilder.CreateTable(
                name: "MediaCharges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Request = table.Column<string>(type: "text", nullable: false),
                    Person = table.Column<string>(type: "text", nullable: true),
                    Workspace = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Unconfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    CostMicros = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaCharges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false),
                    WorkspaceId = table.Column<string>(type: "text", nullable: false),
                    GameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    Notice = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Dispatched = table.Column<bool>(type: "boolean", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Prompt = table.Column<string>(type: "text", nullable: true),
                    Source = table.Column<byte[]>(type: "bytea", nullable: true),
                    Mask = table.Column<byte[]>(type: "bytea", nullable: true),
                    Width = table.Column<int>(type: "integer", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: true),
                    Candidate = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaJobs_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceBlobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Stored = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceBlobs", x => new { x.WorkspaceId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceAssets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Rights = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Tags = table.Column<string[]>(type: "text[]", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Dependencies = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    BlobId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceAssets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkspaceAssets_WorkspaceBlobs_WorkspaceId_BlobId",
                        columns: x => new { x.WorkspaceId, x.BlobId },
                        principalTable: "WorkspaceBlobs",
                        principalColumns: new[] { "WorkspaceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MediaCharges_CreatedAt",
                table: "MediaCharges",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaCharges_Request",
                table: "MediaCharges",
                column: "Request",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaCharges_Until",
                table: "MediaCharges",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_ExpiresAt",
                table: "MediaJobs",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_GameId",
                table: "MediaJobs",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_State_CreatedAt",
                table: "MediaJobs",
                columns: new[] { "State", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_Subject_GameId_CreatedAt",
                table: "MediaJobs",
                columns: new[] { "Subject", "GameId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaJobs_WorkspaceId_Bytes",
                table: "MediaJobs",
                columns: new[] { "WorkspaceId", "Bytes" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAssets_ExpiresAt",
                table: "WorkspaceAssets",
                column: "ExpiresAt",
                filter: "\"ExpiresAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAssets_WorkspaceId_AssetId_Version",
                table: "WorkspaceAssets",
                columns: new[] { "WorkspaceId", "AssetId", "Version" },
                unique: true,
                filter: "\"ExpiresAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceAssets_WorkspaceId_BlobId",
                table: "WorkspaceAssets",
                columns: new[] { "WorkspaceId", "BlobId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceBlobs_WorkspaceId_Sha256",
                table: "WorkspaceBlobs",
                columns: new[] { "WorkspaceId", "Sha256" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MediaCharges");

            migrationBuilder.DropTable(
                name: "MediaJobs");

            migrationBuilder.DropTable(
                name: "WorkspaceAssets");

            migrationBuilder.DropTable(
                name: "WorkspaceBlobs");
        }
    }
}
