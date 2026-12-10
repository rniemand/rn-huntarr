using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveSwaparr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "swaparr_removed");

            migrationBuilder.DropTable(
                name: "swaparr_settings");

            migrationBuilder.DropTable(
                name: "swaparr_strikes");

            migrationBuilder.DropColumn(
                name: "swaparr_removed",
                table: "stats");

            migrationBuilder.DropColumn(
                name: "swaparr_enabled",
                table: "instances");

            migrationBuilder.DropColumn(
                name: "swaparr_enabled",
                table: "app_defaults");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "swaparr_removed",
                table: "stats",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<bool>(
                name: "swaparr_enabled",
                table: "instances",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "swaparr_enabled",
                table: "app_defaults",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "swaparr_removed",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    hash = table.Column<string>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    reason = table.Column<string>(type: "TEXT", nullable: false),
                    removed_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    size = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_swaparr_removed", x => new { x.instance_id, x.hash });
                });

            migrationBuilder.CreateTable(
                name: "swaparr_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false),
                    dry_run = table.Column<bool>(type: "INTEGER", nullable: false),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ignore_above_size = table.Column<string>(type: "TEXT", nullable: false),
                    max_download_time = table.Column<string>(type: "TEXT", nullable: false),
                    max_strikes = table.Column<int>(type: "INTEGER", nullable: false),
                    remove_from_client = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_swaparr_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "swaparr_strikes",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    queue_id = table.Column<long>(type: "INTEGER", nullable: false),
                    first_strike_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_strike_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    queued_since = table.Column<DateTime>(type: "TEXT", nullable: true),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    strikes = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_swaparr_strikes", x => new { x.instance_id, x.queue_id });
                });
        }
    }
}
