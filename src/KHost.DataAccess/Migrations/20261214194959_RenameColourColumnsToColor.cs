using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KHost.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class RenameColourColumnsToColor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ColourScheme",
                table: "VisualisationEntries",
                newName: "ColorScheme");

            migrationBuilder.RenameColumn(
                name: "Colour",
                table: "VisualisationEntries",
                newName: "Color");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ColorScheme",
                table: "VisualisationEntries",
                newName: "ColourScheme");

            migrationBuilder.RenameColumn(
                name: "Color",
                table: "VisualisationEntries",
                newName: "Colour");
        }
    }
}
