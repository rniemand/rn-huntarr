using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class Swaparr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "swaparr_removed",
                table: "stats",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "swaparr_removed",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    hash = table.Column<string>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    size = table.Column<long>(type: "INTEGER", nullable: false),
                    removed_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    reason = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_swaparr_removed", x => new { x.instance_id, x.hash });
                });

            migrationBuilder.CreateTable(
                name: "swaparr_strikes",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    queue_id = table.Column<long>(type: "INTEGER", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    strikes = table.Column<int>(type: "INTEGER", nullable: false),
                    queued_since = table.Column<DateTime>(type: "TEXT", nullable: true),
                    first_strike_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_strike_at = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_swaparr_strikes", x => new { x.instance_id, x.queue_id });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "swaparr_removed");

            migrationBuilder.DropTable(
                name: "swaparr_strikes");

            migrationBuilder.DropColumn(
                name: "swaparr_removed",
                table: "stats");
        }
    }
}
