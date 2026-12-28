using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class SharingMomentsAndLooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "colour",
                table: "user",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "icon",
                table: "user",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "cover",
                table: "saved_queues",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "shared_with",
                table: "saved_queues",
                type: "longtext",
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "shared_with",
                table: "named_lists",
                type: "longtext",
                nullable: false);

            migrationBuilder.CreateTable(
                name: "saved_moments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    item_id = table.Column<int>(type: "int", nullable: false),
                    series_id = table.Column<int>(type: "int", nullable: false),
                    position = table.Column<double>(type: "double", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    note = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_saved_moments", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_saved_moments_user_id",
                table: "saved_moments",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "saved_moments");

            migrationBuilder.DropColumn(
                name: "colour",
                table: "user");

            migrationBuilder.DropColumn(
                name: "icon",
                table: "user");

            migrationBuilder.DropColumn(
                name: "cover",
                table: "saved_queues");

            migrationBuilder.DropColumn(
                name: "shared_with",
                table: "saved_queues");

            migrationBuilder.DropColumn(
                name: "shared_with",
                table: "named_lists");
        }
    }
}
