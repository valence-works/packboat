using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class Roles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Groups",
                table: "Memberships",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "Permissions",
                table: "Memberships",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "Roles",
                table: "Memberships",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "Roles",
                table: "Invitations",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "NotForRegistration",
                table: "Invitations",
                type: "nvarchar(max)",
                nullable: true);

            // What the two switches of before allowed stays exactly the same. The permissions are here too, because the worker can look before the new portal does.
            foreach (var (role, permissions, condition) in new[]
            {
                ("owner", """["applications:read","applications:edit","applications:deploy","settings:edit","projects:read","projects:manage","projects:maintain","images:build","images:publish","infrastructure:read","infrastructure:manage","access:manage"]""", "Role = 1"),
                ("developer", """["applications:read","applications:edit","applications:deploy","settings:edit","projects:read","images:build","images:publish","infrastructure:read"]""", "Role = 0 AND CanBuild = 1 AND CanPublish = 1"),
                ("builder", """["applications:read","applications:edit","applications:deploy","settings:edit","projects:read","images:build","infrastructure:read"]""", "Role = 0 AND CanBuild = 1 AND CanPublish = 0"),
                ("publisher", """["applications:read","projects:read","images:publish","infrastructure:read"]""", "Role = 0 AND CanBuild = 0 AND CanPublish = 1"),
                ("reader", """["applications:read","projects:read","infrastructure:read"]""", "Role = 0 AND CanBuild = 0 AND CanPublish = 0")
            }) migrationBuilder.Sql($"UPDATE Memberships SET Roles = '[\"{role}\"]', Permissions = '{permissions}' WHERE {condition}");
            migrationBuilder.Sql("UPDATE Invitations SET Roles = CASE Role WHEN 1 THEN '[\"owner\"]' ELSE '[\"developer\"]' END");

            migrationBuilder.DropColumn(
                name: "CanBuild",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "CanPublish",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "Invitations");

            migrationBuilder.CreateTable(
                name: "GroupRoles",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Group = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Roles = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupRoles", x => new { x.OrganizationId, x.Group });
                    table.ForeignKey(
                        name: "FK_GroupRoles_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Roles",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Permissions = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Projects = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Environments = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Roles", x => new { x.OrganizationId, x.Name });
                    table.ForeignKey(
                        name: "FK_Roles_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GroupRoles");

            migrationBuilder.DropTable(
                name: "Roles");

            migrationBuilder.AddColumn<bool>(
                name: "CanBuild",
                table: "Memberships",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanPublish",
                table: "Memberships",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Role",
                table: "Memberships",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Role",
                table: "Invitations",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // The old switches can say less. Whoever doesn't fit gets fewer rights, and never more, except that everybody could always read.
            // They don't know groups either. What the provider gave would then stay after it ended there, so only the roles that somebody has without a group go back.
            static string Has(params string[] permissions) => string.Join(" AND ", permissions.Select(permission => $"Permissions LIKE '%\"{permission}\"%'"));
            static string Fits(string permissions, params string[] roles) =>
                $"(\"Groups\" = '[]' AND {permissions} OR \"Groups\" <> '[]' AND ({string.Join(" OR ", roles.Select(role => $"Roles LIKE '%\"{role}\"%'"))}))";
            var build = Has("applications:edit", "applications:deploy", "settings:edit", "images:build");
            var owner = Fits($"{build} AND {Has("projects:manage", "projects:maintain", "images:publish", "infrastructure:manage", "access:manage")}", "owner", "administrator");
            migrationBuilder.Sql("DELETE FROM Memberships WHERE Roles = '[]'");
            // What somebody approved for the infrastructure ends with the right to do that.
            migrationBuilder.Sql($"UPDATE Memberships SET OwnerGeneration = OwnerGeneration + 1 WHERE {Has("infrastructure:manage")} AND NOT {owner}");
            migrationBuilder.Sql($"UPDATE Memberships SET Role = CASE WHEN {owner} THEN 1 ELSE 0 END, CanBuild = CASE WHEN {Fits(build, "owner", "administrator", "developer", "builder")} THEN 1 ELSE 0 END, " +
                $"CanPublish = CASE WHEN {Fits(Has("images:publish"), "owner", "administrator", "developer", "publisher")} THEN 1 ELSE 0 END");
            migrationBuilder.Sql("UPDATE Invitations SET Role = CASE WHEN Roles = '[\"owner\"]' THEN 1 ELSE 0 END, " +
                "RevokedUtc = CASE WHEN Roles IN ('[\"owner\"]', '[\"developer\"]') THEN RevokedUtc ELSE COALESCE(RevokedUtc, CreatedUtc) END WHERE RedeemedUtc IS NULL");

            // The version before would let somebody in with these at the provider of now.
            migrationBuilder.Sql("UPDATE Invitations SET RevokedUtc = COALESCE(RevokedUtc, CreatedUtc) WHERE NotForRegistration IS NOT NULL AND RedeemedUtc IS NULL");

            migrationBuilder.DropColumn(
                name: "NotForRegistration",
                table: "Invitations");

            migrationBuilder.DropColumn(
                name: "Groups",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "Permissions",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "Roles",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "Roles",
                table: "Invitations");
        }
    }
}
