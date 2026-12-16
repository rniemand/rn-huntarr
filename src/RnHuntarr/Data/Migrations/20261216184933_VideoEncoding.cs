using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class VideoEncoding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "video_encoding_radarr",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "video_encoding_sonarr",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "video_preset_radarr",
                table: "general_settings",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "Fast 1080p30"); // the existing row gets the built-in default

            migrationBuilder.AddColumn<string>(
                name: "video_preset_sonarr",
                table: "general_settings",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "Fast 1080p30"); // the existing row gets the built-in default

            migrationBuilder.AddColumn<string>(
                name: "app",
                table: "encode_jobs",
                type: "TEXT",
                nullable: false,
                defaultValue: "lidarr"); // every job before this was a Lidarr track

            migrationBuilder.AddColumn<long>(
                name: "position",
                table: "encode_jobs",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "video_encoding_radarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_encoding_sonarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_preset_radarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_preset_sonarr",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "app",
                table: "encode_jobs");

            migrationBuilder.DropColumn(
                name: "position",
                table: "encode_jobs");
        }
    }
}
