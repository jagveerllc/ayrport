using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CollectionCovers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "GameId",
                table: "GameMedia",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "CollectionId",
                table: "GameMedia",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Color",
                table: "Exhibitions",
                type: "character varying(7)",
                maxLength: 7,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string[]>(
                name: "Kinds",
                table: "Exhibitions",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<Guid[]>(
                name: "WorkIds",
                table: "Exhibitions",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'");

            // What is in the collections, which only their JSON says so far.
            migrationBuilder.Sql("""
                UPDATE "Exhibitions" c SET "WorkIds" = i.works, "Kinds" = i.kinds
                FROM (
                    SELECT e."Id", array_agg((item.value ->> 'Id')::uuid ORDER BY item.ordinality) AS works,
                        COALESCE(array_agg(DISTINCT g."Kind") FILTER (WHERE g."Kind" IS NOT NULL), '{}') AS kinds
                    FROM "Exhibitions" e CROSS JOIN LATERAL jsonb_array_elements(e."ItemsJson"::jsonb) WITH ORDINALITY AS item
                        LEFT JOIN "Games" g ON g."Id" = (item.value ->> 'Id')::uuid
                    GROUP BY e."Id"
                ) i
                WHERE i."Id" = c."Id"
                """);

            migrationBuilder.CreateTable(
                name: "SavedCollections",
                columns: table => new
                {
                    Owner = table.Column<string>(type: "text", nullable: false),
                    CollectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SavedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedCollections", x => new { x.Owner, x.CollectionId });
                    table.ForeignKey(
                        name: "FK_SavedCollections_Exhibitions_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "Exhibitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameMedia_CollectionId",
                table: "GameMedia",
                column: "CollectionId",
                filter: "\"CollectionId\" IS NOT NULL AND \"DeletedAt\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GameMedia_Owner",
                table: "GameMedia",
                sql: "(\"GameId\" IS NULL) <> (\"CollectionId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_SavedCollections_CollectionId",
                table: "SavedCollections",
                column: "CollectionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SavedCollections");

            migrationBuilder.DropIndex(
                name: "IX_GameMedia_CollectionId",
                table: "GameMedia");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GameMedia_Owner",
                table: "GameMedia");

            migrationBuilder.DropColumn(
                name: "CollectionId",
                table: "GameMedia");

            migrationBuilder.DropColumn(
                name: "Color",
                table: "Exhibitions");

            migrationBuilder.DropColumn(
                name: "Kinds",
                table: "Exhibitions");

            migrationBuilder.DropColumn(
                name: "WorkIds",
                table: "Exhibitions");

            migrationBuilder.AlterColumn<Guid>(
                name: "GameId",
                table: "GameMedia",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
