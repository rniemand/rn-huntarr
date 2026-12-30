using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class SummaryKeyAndListens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "summary_key_hash",
                table: "general_settings",
                type: "longtext",
                nullable: false);

            migrationBuilder.CreateTable(
                name: "waiting_listens",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    artist = table.Column<string>(type: "longtext", nullable: false),
                    album = table.Column<string>(type: "longtext", nullable: false),
                    duration_ms = table.Column<int>(type: "int", nullable: false),
                    at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_waiting_listens", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_waiting_listens_user_id",
                table: "waiting_listens",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "waiting_listens");

            migrationBuilder.DropColumn(
                name: "summary_key_hash",
                table: "general_settings");
        }
    }
}
