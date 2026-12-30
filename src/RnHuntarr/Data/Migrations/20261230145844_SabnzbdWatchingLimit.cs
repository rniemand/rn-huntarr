using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class SabnzbdWatchingLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "slowed_from_kb",
                table: "sabnzbd_instances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "slowed_to_kb",
                table: "sabnzbd_instances",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "watching_limit_kb",
                table: "sabnzbd_instances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "slowed_from_kb",
                table: "sabnzbd_instances");

            migrationBuilder.DropColumn(
                name: "slowed_to_kb",
                table: "sabnzbd_instances");

            migrationBuilder.DropColumn(
                name: "watching_limit_kb",
                table: "sabnzbd_instances");
        }
    }
}
