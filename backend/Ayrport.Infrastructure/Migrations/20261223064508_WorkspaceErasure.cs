using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ayrport.Infrastructure.Migrations
{
    /// <summary>
    /// A deleted workspace no longer waits a day, so WorkspaceRetention.UnknownSince isn't used. The version before still
    /// writes it while this one starts, so it stays: the next release's migration drops it.
    /// </summary>
    public partial class WorkspaceErasure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
