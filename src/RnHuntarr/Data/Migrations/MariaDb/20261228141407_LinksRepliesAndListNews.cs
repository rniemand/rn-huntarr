using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class LinksRepliesAndListNews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "calendar_key",
                table: "user",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "reset_for",
                table: "invitations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "answered",
                table: "inbox_messages",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "subject",
                table: "inbox_messages",
                type: "longtext",
                nullable: false);

            migrationBuilder.CreateTable(
                name: "list_news",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    playlist = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    list_id = table.Column<long>(type: "bigint", nullable: false),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    item_id = table.Column<int>(type: "int", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_list_news", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_list_news_user_id",
                table: "list_news",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "list_news");

            migrationBuilder.DropColumn(
                name: "calendar_key",
                table: "user");

            migrationBuilder.DropColumn(
                name: "reset_for",
                table: "invitations");

            migrationBuilder.DropColumn(
                name: "answered",
                table: "inbox_messages");

            migrationBuilder.DropColumn(
                name: "subject",
                table: "inbox_messages");
        }
    }
}
