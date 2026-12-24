using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class LeavingProblemsFollows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "kept_by",
                table: "cleanup_keeps",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "followed_shows",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    series_id = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_followed_shows", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "leaving_titles",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    app = table.Column<string>(type: "longtext", nullable: false),
                    item_id = table.Column<int>(type: "int", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    leaves_on = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_leaving_titles", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "problem_reports",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    app = table.Column<string>(type: "longtext", nullable: false),
                    item_id = table.Column<int>(type: "int", nullable: false),
                    group_id = table.Column<int>(type: "int", nullable: false),
                    season = table.Column<int>(type: "int", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    episode = table.Column<string>(type: "longtext", nullable: true),
                    kind = table.Column<string>(type: "longtext", nullable: false),
                    note = table.Column<string>(type: "longtext", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    solved_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    answer = table.Column<string>(type: "longtext", nullable: true),
                    seen = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_problem_reports", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_followed_shows_user_id_instance_id_series_id",
                table: "followed_shows",
                columns: new[] { "user_id", "instance_id", "series_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_leaving_titles_instance_id_item_id",
                table: "leaving_titles",
                columns: new[] { "instance_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_problem_reports_user_id",
                table: "problem_reports",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "followed_shows");

            migrationBuilder.DropTable(
                name: "leaving_titles");

            migrationBuilder.DropTable(
                name: "problem_reports");

            migrationBuilder.DropColumn(
                name: "kept_by",
                table: "cleanup_keeps");
        }
    }
}
