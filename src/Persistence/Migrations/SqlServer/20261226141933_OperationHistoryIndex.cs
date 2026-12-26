using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class OperationHistoryIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_CloudOperations_OrganizationId_Target_RequestedUtc",
                table: "CloudOperations",
                columns: new[] { "OrganizationId", "Target", "RequestedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CloudOperations_OrganizationId_Target_RequestedUtc",
                table: "CloudOperations");
        }
    }
}
