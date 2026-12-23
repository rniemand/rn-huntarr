using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlexSend : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "plex_at",
                table: "watch_progress",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "send_from",
                table: "plex_accounts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "plex_sent",
                columns: table => new
                {
                    account_id = table.Column<long>(type: "INTEGER", nullable: false),
                    key = table.Column<long>(type: "INTEGER", nullable: false),
                    at = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plex_sent", x => new { x.account_id, x.key });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plex_sent");

            migrationBuilder.DropColumn(
                name: "plex_at",
                table: "watch_progress");

            migrationBuilder.DropColumn(
                name: "send_from",
                table: "plex_accounts");
        }
    }
}
