using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class VideoAutoAndSize : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "video_auto_radarr",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "video_auto_sonarr",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "video_keep_smaller",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true); // on for the existing row too, as for new installs
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "video_auto_radarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_auto_sonarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_keep_smaller",
                table: "general_settings");
        }
    }
}
