using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class AnswersSeenRulesCalendar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "last_seen_at",
                table: "user",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rules_json",
                table: "saved_queues",
                type: "longtext",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reason",
                table: "media_requests",
                type: "longtext",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "calendar_key",
                table: "general_settings",
                type: "longtext",
                nullable: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_seen_at",
                table: "user");

            migrationBuilder.DropColumn(
                name: "rules_json",
                table: "saved_queues");

            migrationBuilder.DropColumn(
                name: "reason",
                table: "media_requests");

            migrationBuilder.DropColumn(
                name: "calendar_key",
                table: "general_settings");
        }
    }
}
