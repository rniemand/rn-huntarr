using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class PinsMixesAndWakeUps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "pin_hash",
                table: "user",
                type: "longtext",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "mix",
                table: "named_lists",
                type: "longtext",
                nullable: false);

            migrationBuilder.CreateTable(
                name: "wake_ups",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    playlist_id = table.Column<long>(type: "bigint", nullable: false),
                    device_id = table.Column<string>(type: "longtext", nullable: false),
                    device_name = table.Column<string>(type: "longtext", nullable: false),
                    at = table.Column<TimeSpan>(type: "time(6)", nullable: false),
                    days = table.Column<int>(type: "int", nullable: false),
                    volume = table.Column<int>(type: "int", nullable: false),
                    shuffle = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    address = table.Column<string>(type: "longtext", nullable: false),
                    done = table.Column<DateTime>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wake_ups", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_wake_ups_user_id",
                table: "wake_ups",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "wake_ups");

            migrationBuilder.DropColumn(
                name: "pin_hash",
                table: "user");

            migrationBuilder.DropColumn(
                name: "mix",
                table: "named_lists");
        }
    }
}
