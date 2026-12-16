using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class Encoding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "encoding_auto",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "encoding_backup",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "encoding_enabled",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "encoding_format",
                table: "general_settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "mp3"); // the existing row gets the built-in defaults

            migrationBuilder.AddColumn<string>(
                name: "encoding_quality",
                table: "general_settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "v0");

            migrationBuilder.CreateTable(
                name: "encode_jobs",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    artist_id = table.Column<int>(type: "INTEGER", nullable: false),
                    album_id = table.Column<int>(type: "INTEGER", nullable: false),
                    track_file_id = table.Column<int>(type: "INTEGER", nullable: false),
                    source_path = table.Column<string>(type: "TEXT", nullable: false),
                    output_path = table.Column<string>(type: "TEXT", nullable: true),
                    backup_path = table.Column<string>(type: "TEXT", nullable: true),
                    format = table.Column<string>(type: "TEXT", nullable: false),
                    quality = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<int>(type: "INTEGER", nullable: false),
                    message = table.Column<string>(type: "TEXT", nullable: true),
                    size_before = table.Column<long>(type: "INTEGER", nullable: true),
                    size_after = table.Column<long>(type: "INTEGER", nullable: true),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    finished_at = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_encode_jobs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_encode_jobs_instance_id_album_id",
                table: "encode_jobs",
                columns: new[] { "instance_id", "album_id" });

            migrationBuilder.CreateIndex(
                name: "IX_encode_jobs_status",
                table: "encode_jobs",
                column: "status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "encode_jobs");

            migrationBuilder.DropColumn(
                name: "encoding_auto",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "encoding_backup",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "encoding_enabled",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "encoding_format",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "encoding_quality",
                table: "general_settings");
        }
    }
}
