using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class MediaFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "media_files",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    file_id = table.Column<int>(type: "int", nullable: false),
                    media_id = table.Column<int>(type: "int", nullable: false),
                    season = table.Column<int>(type: "int", nullable: false),
                    path = table.Column<string>(type: "longtext", nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    modified_ms = table.Column<long>(type: "bigint", nullable: false),
                    details = table.Column<string>(type: "longtext", nullable: true),
                    error = table.Column<string>(type: "longtext", nullable: true),
                    audio_languages = table.Column<string>(type: "longtext", nullable: false),
                    subtitle_languages = table.Column<string>(type: "longtext", nullable: false),
                    subtitle_files = table.Column<string>(type: "longtext", nullable: false),
                    scanned_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_media_files", x => new { x.instance_id, x.file_id });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_media_files_instance_id_media_id",
                table: "media_files",
                columns: new[] { "instance_id", "media_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "media_files");
        }
    }
}
