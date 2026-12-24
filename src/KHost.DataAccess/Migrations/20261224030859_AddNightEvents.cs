using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KHost.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class AddNightEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NightEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    VenueId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SingerId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SingerName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    MediaId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SongTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    SongArtist = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    PlayedSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                    SongSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                    WaitSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                    AmountInCents = table.Column<int>(type: "INTEGER", nullable: true),
                    Places = table.Column<int>(type: "INTEGER", nullable: true),
                    FirstTime = table.Column<bool>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NightEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NightEvents_OccurredAt",
                table: "NightEvents",
                column: "OccurredAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NightEvents");
        }
    }
}
