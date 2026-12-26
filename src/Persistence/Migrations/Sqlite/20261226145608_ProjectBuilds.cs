using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class ProjectBuilds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProjectBuilds",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BaselineId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RequestedBy = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    RequestedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Step = table.Column<int>(type: "INTEGER", nullable: false),
                    OperationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OtherChanges = table.Column<string>(type: "TEXT", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Image = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectBuilds", x => new { x.OrganizationId, x.ProjectId, x.Id });
                    table.ForeignKey(
                        name: "FK_ProjectBuilds_Operations_OrganizationId_ProjectId_Id",
                        columns: x => new { x.OrganizationId, x.ProjectId, x.Id },
                        principalTable: "Operations",
                        principalColumns: new[] { "OrganizationId", "ProjectId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectBuilds_OrganizationId_ProjectId",
                table: "ProjectBuilds",
                columns: new[] { "OrganizationId", "ProjectId" },
                unique: true,
                filter: "[CompletedUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectBuilds_OrganizationId_ProjectId_RequestedUtc",
                table: "ProjectBuilds",
                columns: new[] { "OrganizationId", "ProjectId", "RequestedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectBuilds");
        }
    }
}
