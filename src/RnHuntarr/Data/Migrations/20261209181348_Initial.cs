using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "app_defaults",
                columns: table => new
                {
                    app = table.Column<string>(type: "TEXT", nullable: false),
                    sleep_duration = table.Column<int>(type: "INTEGER", nullable: false),
                    hourly_cap = table.Column<int>(type: "INTEGER", nullable: false),
                    monitored_only = table.Column<bool>(type: "INTEGER", nullable: false),
                    missing_count = table.Column<int>(type: "INTEGER", nullable: false),
                    upgrade_count = table.Column<int>(type: "INTEGER", nullable: false),
                    skip_future = table.Column<bool>(type: "INTEGER", nullable: false),
                    max_download_queue_size = table.Column<int>(type: "INTEGER", nullable: true),
                    swaparr_enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    missing_mode = table.Column<string>(type: "TEXT", nullable: true),
                    upgrade_mode = table.Column<string>(type: "TEXT", nullable: true),
                    release_type = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_app_defaults", x => x.app);
                });

            migrationBuilder.CreateTable(
                name: "general_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false),
                    research_after_hours = table.Column<int>(type: "INTEGER", nullable: false),
                    auth_mode = table.Column<string>(type: "TEXT", nullable: false),
                    trusted_proxies = table.Column<string>(type: "TEXT", nullable: false),
                    ssl_verify = table.Column<bool>(type: "INTEGER", nullable: false),
                    api_timeout = table.Column<int>(type: "INTEGER", nullable: false),
                    command_wait_delay = table.Column<int>(type: "INTEGER", nullable: false),
                    command_wait_attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    max_download_queue_size = table.Column<int>(type: "INTEGER", nullable: false),
                    debug_mode = table.Column<bool>(type: "INTEGER", nullable: false),
                    history_retention_days = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_general_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "instances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    api_url = table.Column<string>(type: "TEXT", nullable: false),
                    api_key = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    paused = table.Column<bool>(type: "INTEGER", nullable: false),
                    cap_override = table.Column<int>(type: "INTEGER", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    app = table.Column<string>(type: "TEXT", nullable: false),
                    sleep_duration = table.Column<int>(type: "INTEGER", nullable: false),
                    hourly_cap = table.Column<int>(type: "INTEGER", nullable: false),
                    monitored_only = table.Column<bool>(type: "INTEGER", nullable: false),
                    missing_count = table.Column<int>(type: "INTEGER", nullable: false),
                    upgrade_count = table.Column<int>(type: "INTEGER", nullable: false),
                    skip_future = table.Column<bool>(type: "INTEGER", nullable: false),
                    max_download_queue_size = table.Column<int>(type: "INTEGER", nullable: true),
                    swaparr_enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    missing_mode = table.Column<string>(type: "TEXT", nullable: true),
                    upgrade_mode = table.Column<string>(type: "TEXT", nullable: true),
                    release_type = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_instances", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "swaparr_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    max_strikes = table.Column<int>(type: "INTEGER", nullable: false),
                    max_download_time = table.Column<string>(type: "TEXT", nullable: false),
                    ignore_above_size = table.Column<string>(type: "TEXT", nullable: false),
                    remove_from_client = table.Column<bool>(type: "INTEGER", nullable: false),
                    dry_run = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_swaparr_settings", x => x.id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "app_defaults");

            migrationBuilder.DropTable(
                name: "general_settings");

            migrationBuilder.DropTable(
                name: "instances");

            migrationBuilder.DropTable(
                name: "swaparr_settings");
        }
    }
}
