using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class JobsParallel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "removal_parallel",
                table: "general_settings",
                newName: "removal_subtitles_parallel");

            migrationBuilder.AddColumn<int>(
                name: "container_parallel",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "removal_audio_parallel",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            // SUBS-13: each kind starts with what was set for all of them
            migrationBuilder.Sql("UPDATE general_settings SET container_parallel = removal_subtitles_parallel, removal_audio_parallel = removal_subtitles_parallel");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "container_parallel",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "removal_audio_parallel",
                table: "general_settings");

            migrationBuilder.RenameColumn(
                name: "removal_subtitles_parallel",
                table: "general_settings",
                newName: "removal_parallel");
        }
    }
}
