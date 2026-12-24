using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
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
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<TimeOnly>(
                name: "quiet_end",
                table: "user",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "quiet_start",
                table: "user",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "shared",
                table: "saved_queues",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "new_for_admins",
                table: "problem_reports",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "new_for_user",
                table: "problem_reports",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "note",
                table: "media_requests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "held_pushes",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    user_id = table.Column<int>(type: "INTEGER", nullable: false),
                    title = table.Column<string>(type: "TEXT", nullable: false),
                    body = table.Column<string>(type: "TEXT", nullable: false),
                    url = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_held_pushes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "problem_messages",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    report_id = table.Column<long>(type: "INTEGER", nullable: false),
                    user_id = table.Column<int>(type: "INTEGER", nullable: false),
                    text = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_problem_messages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "song_loudness",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    file_id = table.Column<int>(type: "INTEGER", nullable: false),
                    lufs = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_song_loudness", x => new { x.instance_id, x.file_id });
                });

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
