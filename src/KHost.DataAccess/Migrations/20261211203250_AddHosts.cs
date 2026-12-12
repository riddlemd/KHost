using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KHost.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class AddHosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HostSettings",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Overrides = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HostSettings", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_HostSettings_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Group names are unique: a group the host already made called "Hosts" keeps its members
            // under a new name rather than failing the upgrade.
            migrationBuilder.Sql(
                """UPDATE "UserGroups" SET "Name" = 'Hosts (yours)', "NameFolded" = 'hosts (yours)' WHERE "Name" = 'Hosts' AND "Id" <> '00000000-0000-0000-0000-000000000003'""");

            migrationBuilder.InsertData(
                table: "UserGroups",
                columns: new[] { "Id", "Description", "Name", "NameFolded" },
                values: new object[] { new Guid("00000000-0000-0000-0000-000000000003"), "Hosts the show; their own settings win over the venue's", "Hosts", "hosts" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HostSettings");

            migrationBuilder.DeleteData(
                table: "UserGroups",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-0000-0000-000000000003"));
        }
    }
}
