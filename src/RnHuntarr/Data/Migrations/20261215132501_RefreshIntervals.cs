using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class RefreshIntervals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "lidarr_queue_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "lidarr_stats_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "lidarr_status_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "profilarr_status_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "prowlarr_sent_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "prowlarr_status_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "radarr_queue_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "radarr_stats_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "radarr_status_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "sabnzbd_history_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "sabnzbd_queue_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<int>(
                name: "sabnzbd_stats_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<int>(
                name: "sonarr_queue_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "sonarr_stats_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "sonarr_status_refresh",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "lidarr_queue_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "lidarr_stats_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "lidarr_status_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "profilarr_status_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "prowlarr_sent_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "prowlarr_status_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "radarr_queue_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "radarr_stats_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "radarr_status_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "sabnzbd_history_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "sabnzbd_queue_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "sabnzbd_stats_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "sonarr_queue_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "sonarr_stats_refresh",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "sonarr_status_refresh",
                table: "general_settings");
        }
    }
}
