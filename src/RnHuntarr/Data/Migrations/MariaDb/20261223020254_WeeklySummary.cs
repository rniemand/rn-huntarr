using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class WeeklySummary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "weekly_summary_at",
                table: "general_settings",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "weekly_summary_day",
                table: "general_settings",
                type: "int",
                nullable: false,
                defaultValue: 5);

            migrationBuilder.AddColumn<int>(
                name: "weekly_summary_hour",
                table: "general_settings",
                type: "int",
                nullable: false,
                defaultValue: 17);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "weekly_summary_at",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "weekly_summary_day",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "weekly_summary_hour",
                table: "general_settings");
        }
    }
}
