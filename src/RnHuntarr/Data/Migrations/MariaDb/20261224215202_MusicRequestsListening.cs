using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class MusicRequestsListening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_media_requests_user_id_instance_id_key",
                table: "media_requests");

            migrationBuilder.AddColumn<string>(
                name: "artist",
                table: "media_requests",
                type: "longtext",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "mbid",
                table: "media_requests",
                type: "varchar(36)",
                maxLength: 36,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "rest",
                table: "media_requests",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "listened_days",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    track_id = table.Column<int>(type: "int", nullable: false),
                    day = table.Column<DateTime>(type: "date", nullable: false),
                    count = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_listened_days", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_media_requests_user_id_instance_id_key_mbid",
                table: "media_requests",
                columns: new[] { "user_id", "instance_id", "key", "mbid" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_listened_days_user_id_instance_id_track_id_day",
                table: "listened_days",
                columns: new[] { "user_id", "instance_id", "track_id", "day" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listened_days");

            migrationBuilder.DropIndex(
                name: "IX_media_requests_user_id_instance_id_key_mbid",
                table: "media_requests");

            migrationBuilder.DropColumn(
                name: "artist",
                table: "media_requests");

            migrationBuilder.DropColumn(
                name: "mbid",
                table: "media_requests");

            migrationBuilder.DropColumn(
                name: "rest",
                table: "media_requests");

            migrationBuilder.CreateIndex(
                name: "IX_media_requests_user_id_instance_id_key",
                table: "media_requests",
                columns: new[] { "user_id", "instance_id", "key" },
                unique: true);
        }
    }
}
