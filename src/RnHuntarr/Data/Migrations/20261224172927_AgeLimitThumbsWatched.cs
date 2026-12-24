using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class AgeLimitThumbsWatched : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "max_age",
                table: "user",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "keep_languages",
                table: "general_settings",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "English");

            migrationBuilder.AddColumn<int>(
                name: "removal_keep_days",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "title_ratings",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    user_id = table.Column<int>(type: "INTEGER", nullable: false),
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    item_id = table.Column<int>(type: "INTEGER", nullable: false),
                    up = table.Column<bool>(type: "INTEGER", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_title_ratings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "watched_time",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    user_id = table.Column<int>(type: "INTEGER", nullable: false),
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    item_id = table.Column<int>(type: "INTEGER", nullable: false),
                    series_id = table.Column<int>(type: "INTEGER", nullable: false),
                    day = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    seconds = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_watched_time", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_title_ratings_user_id_instance_id_item_id",
                table: "title_ratings",
                columns: new[] { "user_id", "instance_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_watched_time_user_id_instance_id_item_id_day",
                table: "watched_time",
                columns: new[] { "user_id", "instance_id", "item_id", "day" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "title_ratings");

            migrationBuilder.DropTable(
                name: "watched_time");

            migrationBuilder.DropColumn(
                name: "max_age",
                table: "user");

            migrationBuilder.DropColumn(
                name: "keep_languages",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "removal_keep_days",
                table: "general_settings");
        }
    }
}
