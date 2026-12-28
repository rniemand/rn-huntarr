using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class WeekendsAndWaiting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "own_weekend",
                table: "user",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "weekend_bed_end",
                table: "user",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "weekend_bed_start",
                table: "user",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "weekend_minutes",
                table: "user",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "waits_since",
                table: "media_requests",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "own_weekend",
                table: "user");

            migrationBuilder.DropColumn(
                name: "weekend_bed_end",
                table: "user");

            migrationBuilder.DropColumn(
                name: "weekend_bed_start",
                table: "user");

            migrationBuilder.DropColumn(
                name: "weekend_minutes",
                table: "user");

            migrationBuilder.DropColumn(
                name: "waits_since",
                table: "media_requests");
        }
    }
}
