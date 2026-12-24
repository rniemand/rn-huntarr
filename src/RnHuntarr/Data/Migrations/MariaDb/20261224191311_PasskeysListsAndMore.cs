using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class PasskeysListsAndMore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "auto_movie_profile",
                table: "user",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "auto_show_profile",
                table: "user",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "requests_per_month",
                table: "user",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "replacing_since",
                table: "problem_reports",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "removed",
                table: "media_requests",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "told",
                table: "leaving_titles",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "video_seek_pictures_ahead",
                table: "general_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "disk_samples",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    day = table.Column<DateTime>(type: "date", nullable: false),
                    path = table.Column<string>(type: "longtext", nullable: false),
                    free = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_disk_samples", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "named_list_items",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    list_id = table.Column<long>(type: "bigint", nullable: false),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    item_id = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_named_list_items", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "named_lists",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    name = table.Column<string>(type: "longtext", nullable: false),
                    shared = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_named_lists", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "passkeys",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    credential_id = table.Column<string>(type: "longtext", nullable: false),
                    credential_hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    host = table.Column<string>(type: "longtext", nullable: false),
                    public_key = table.Column<string>(type: "longtext", nullable: false),
                    counter = table.Column<long>(type: "bigint", nullable: false),
                    name = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    last_used_at = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_passkeys", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "user_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    stamp = table.Column<string>(type: "longtext", nullable: false),
                    device = table.Column<string>(type: "longtext", nullable: false),
                    address = table.Column<string>(type: "longtext", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    last_seen_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_sessions", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_disk_samples_instance_id_day",
                table: "disk_samples",
                columns: new[] { "instance_id", "day" });

            migrationBuilder.CreateIndex(
                name: "IX_named_list_items_list_id_instance_id_item_id",
                table: "named_list_items",
                columns: new[] { "list_id", "instance_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_named_lists_user_id",
                table: "named_lists",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_passkeys_credential_hash",
                table: "passkeys",
                column: "credential_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_passkeys_user_id",
                table: "passkeys",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_sessions_user_id",
                table: "user_sessions",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "disk_samples");

            migrationBuilder.DropTable(
                name: "named_list_items");

            migrationBuilder.DropTable(
                name: "named_lists");

            migrationBuilder.DropTable(
                name: "passkeys");

            migrationBuilder.DropTable(
                name: "user_sessions");

            migrationBuilder.DropColumn(
                name: "auto_movie_profile",
                table: "user");

            migrationBuilder.DropColumn(
                name: "auto_show_profile",
                table: "user");

            migrationBuilder.DropColumn(
                name: "requests_per_month",
                table: "user");

            migrationBuilder.DropColumn(
                name: "replacing_since",
                table: "problem_reports");

            migrationBuilder.DropColumn(
                name: "removed",
                table: "media_requests");

            migrationBuilder.DropColumn(
                name: "told",
                table: "leaving_titles");

            migrationBuilder.DropColumn(
                name: "video_seek_pictures_ahead",
                table: "general_settings");
        }
    }
}
