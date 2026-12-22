using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class OpenSubtitles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "open_subtitles_api_key",
                table: "general_settings",
                type: "varchar(400)",
                maxLength: 400,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "open_subtitles_password",
                table: "general_settings",
                type: "varchar(400)",
                maxLength: 400,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "open_subtitles_username",
                table: "general_settings",
                type: "varchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "open_subtitles_api_key",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "open_subtitles_password",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "open_subtitles_username",
                table: "general_settings");
        }
    }
}
