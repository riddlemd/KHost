using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KHost.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class VenueForgetsRemoteSignups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Remote sign-ups became the queue's lock, open at every launch: a venue no longer keeps
            // them, so a closed room can't carry into the next night.
            migrationBuilder.Sql("""
                UPDATE "Venues"
                SET "Settings" = json_remove("Settings", '$.AllowGuestRemote')
                WHERE "Settings" IS NOT NULL
                  AND json_valid("Settings");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Open, which is what every launch starts with now.
            migrationBuilder.Sql("""
                UPDATE "Venues"
                SET "Settings" = json_set("Settings", '$.AllowGuestRemote', json('true'))
                WHERE "Settings" IS NOT NULL
                  AND json_valid("Settings");
                """);
        }
    }
}
