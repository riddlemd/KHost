using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KHost.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class VenueShowsIdleCountdown : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The queue's idle countdown ships on, but a key missing from a venue's settings reads as
            // off: write it into every venue saved before it existed. A host's overrides are sparse and
            // keep only what the host changed, so they are left alone.
            migrationBuilder.Sql("""
                UPDATE "Venues"
                SET "Settings" = json_insert("Settings", '$.ShowIdleSingerCountdown', json('true'))
                WHERE "Settings" IS NOT NULL
                  AND json_valid("Settings");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "Venues"
                SET "Settings" = json_remove("Settings", '$.ShowIdleSingerCountdown')
                WHERE "Settings" IS NOT NULL
                  AND json_valid("Settings");
                """);
        }
    }
}
