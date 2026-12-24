using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class NotesRepliesAndSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "muted_pushes",
                table: "user",
                type: "longtext",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<TimeSpan>(
                name: "quiet_end",
                table: "user",
                type: "time(6)",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "quiet_start",
                table: "user",
                type: "time(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "shared",
                table: "saved_queues",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "new_for_admins",
                table: "problem_reports",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "new_for_user",
                table: "problem_reports",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "note",
                table: "media_requests",
                type: "longtext",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "held_pushes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    body = table.Column<string>(type: "longtext", nullable: false),
                    url = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_held_pushes", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "problem_messages",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    report_id = table.Column<long>(type: "bigint", nullable: false),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    text = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_problem_messages", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "song_loudness",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    file_id = table.Column<int>(type: "int", nullable: false),
                    lufs = table.Column<double>(type: "double", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_song_loudness", x => new { x.instance_id, x.file_id });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_held_pushes_user_id",
                table: "held_pushes",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_problem_messages_report_id",
                table: "problem_messages",
                column: "report_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "held_pushes");

            migrationBuilder.DropTable(
                name: "problem_messages");

            migrationBuilder.DropTable(
                name: "song_loudness");

            migrationBuilder.DropColumn(
                name: "muted_pushes",
                table: "user");

            migrationBuilder.DropColumn(
                name: "quiet_end",
                table: "user");

            migrationBuilder.DropColumn(
                name: "quiet_start",
                table: "user");

            migrationBuilder.DropColumn(
                name: "shared",
                table: "saved_queues");

            migrationBuilder.DropColumn(
                name: "new_for_admins",
                table: "problem_reports");

            migrationBuilder.DropColumn(
                name: "new_for_user",
                table: "problem_reports");

            migrationBuilder.DropColumn(
                name: "note",
                table: "media_requests");
        }
    }
}
