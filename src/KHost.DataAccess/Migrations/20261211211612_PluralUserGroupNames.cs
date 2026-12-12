using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KHost.DataAccess.Migrations
{
    /// <summary>The built-in groups take plural names, like Hosts: Admin → Admins, Regular → Regulars.</summary>
    /// <remarks>Hand-written, not the scaffolded <c>UpdateData</c>: the built-in groups can be renamed,
    /// so only a group still holding its original name is changed, and a name some other group already
    /// has (in any case) is left alone so the upgrade never fails on the unique name.</remarks>
    public partial class PluralUserGroupNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Rename(migrationBuilder, "00000000-0000-0000-0000-000000000001", from: "Admin", to: "Admins");
            Rename(migrationBuilder, "00000000-0000-0000-0000-000000000002", from: "Regular", to: "Regulars");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Rename(migrationBuilder, "00000000-0000-0000-0000-000000000001", from: "Admins", to: "Admin");
            Rename(migrationBuilder, "00000000-0000-0000-0000-000000000002", from: "Regulars", to: "Regular");
        }

        private static void Rename(MigrationBuilder migrationBuilder, string id, string from, string to)
        {
            var folded = to.ToLowerInvariant();

            migrationBuilder.Sql(
                $"""
                UPDATE "UserGroups" SET "Name" = '{to}', "NameFolded" = '{folded}'
                WHERE "Id" = '{id}' AND "Name" = '{from}'
                  AND NOT EXISTS (
                      SELECT 1 FROM "UserGroups" AS other
                      WHERE other."Id" <> '{id}'
                        AND (lower(other."Name") = '{folded}' OR other."NameFolded" = '{folded}'))
                """);
        }
    }
}
