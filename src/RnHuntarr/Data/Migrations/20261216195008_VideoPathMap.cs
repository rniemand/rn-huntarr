using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class VideoPathMap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "video_arr_path_radarr",
                table: "general_settings",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "video_arr_path_sonarr",
                table: "general_settings",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "video_local_path_radarr",
                table: "general_settings",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "/movies");

            migrationBuilder.AddColumn<string>(
                name: "video_local_path_sonarr",
                table: "general_settings",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "/tv");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "video_arr_path_radarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_arr_path_sonarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_local_path_radarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_local_path_sonarr",
                table: "general_settings");
        }
    }
}
