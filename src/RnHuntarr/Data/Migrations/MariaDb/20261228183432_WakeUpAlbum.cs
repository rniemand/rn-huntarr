using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class WakeUpAlbum : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "album_id",
                table: "wake_ups",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "album_instance_id",
                table: "wake_ups",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "album_name",
                table: "wake_ups",
                type: "longtext",
                nullable: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "album_id",
                table: "wake_ups");

            migrationBuilder.DropColumn(
                name: "album_instance_id",
                table: "wake_ups");

            migrationBuilder.DropColumn(
                name: "album_name",
                table: "wake_ups");
        }
    }
}
