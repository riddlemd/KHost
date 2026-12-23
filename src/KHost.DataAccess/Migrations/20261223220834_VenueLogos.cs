using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KHost.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class VenueLogos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The Venue logo badge drew the placeholder image until it got a setting of its own, so
            // the placeholder becomes the logo wherever one was set: nothing changes on screen.
            migrationBuilder.Sql("""
                UPDATE "Venues"
                SET "Settings" = json_set("Settings", '$.VenueLogoMediaId', json_extract("Settings", '$.BrandingImageMediaId'))
                WHERE "Settings" IS NOT NULL
                  AND json_valid("Settings")
                  AND json_extract("Settings", '$.BrandingImageMediaId') IS NOT NULL
                  AND json_extract("Settings", '$.VenueLogoMediaId') IS NULL;
                """);

            // The same for a host who keeps their own placeholder image. A host's null (no picture,
            // over a venue's) is copied as null too, since it took the logo away as well.
            migrationBuilder.Sql("""
                UPDATE "HostSettings"
                SET "Overrides" = json_set("Overrides", '$.VenueLogoMediaId', json_extract("Overrides", '$.BrandingImageMediaId'))
                WHERE json_valid("Overrides")
                  AND json_type("Overrides", '$.BrandingImageMediaId') IS NOT NULL
                  AND json_type("Overrides", '$.VenueLogoMediaId') IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The older build draws the placeholder image as the logo and has no host logo.
            migrationBuilder.Sql("""
                UPDATE "Venues"
                SET "Settings" = json_remove("Settings", '$.VenueLogoMediaId', '$.HostLogoMediaId')
                WHERE "Settings" IS NOT NULL
                  AND json_valid("Settings");
                """);

            migrationBuilder.Sql("""
                UPDATE "HostSettings"
                SET "Overrides" = json_remove("Overrides", '$.VenueLogoMediaId', '$.HostLogoMediaId')
                WHERE json_valid("Overrides");
                """);
        }
    }
}
