using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class VideoTracks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "video_all_audio",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true); // on for the existing row too, as for new installs

            migrationBuilder.AddColumn<bool>(
                name: "video_all_subtitles",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true); // on for the existing row too, as for new installs

            migrationBuilder.AddColumn<string>(
                name: "options",
                table: "encode_jobs",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "video_all_audio",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "video_all_subtitles",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "options",
                table: "encode_jobs");
        }
    }
}
