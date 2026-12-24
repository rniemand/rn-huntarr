using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class IntrosAgesPush : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "seasons",
                table: "media_requests",
                type: "longtext",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "told",
                table: "media_requests",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "find_intros",
                table: "general_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "push_key",
                table: "general_settings",
                type: "longtext",
                nullable: false);

            migrationBuilder.AddColumn<bool>(
                name: "removal_auto_audio",
                table: "general_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "removal_auto_dub",
                table: "general_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "removal_auto_subtitles",
                table: "general_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            // those answered before this are no news
            migrationBuilder.Sql("UPDATE media_requests SET told = 1 WHERE approved = 1");

            migrationBuilder.CreateTable(
                name: "episode_intros",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    file_id = table.Column<int>(type: "int", nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    modified_ms = table.Column<long>(type: "bigint", nullable: false),
                    from = table.Column<double>(type: "double", nullable: false),
                    to = table.Column<double>(type: "double", nullable: false),
                    tried = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_episode_intros", x => new { x.instance_id, x.file_id });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "push_subscriptions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    endpoint = table.Column<string>(type: "longtext", nullable: false),
                    endpoint_hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    p256dh = table.Column<string>(type: "longtext", nullable: false),
                    auth = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_push_subscriptions", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "title_ages",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    item_id = table.Column<int>(type: "int", nullable: false),
                    age = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_title_ages", x => new { x.instance_id, x.item_id });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_push_subscriptions_endpoint_hash",
                table: "push_subscriptions",
                column: "endpoint_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "episode_intros");

            migrationBuilder.DropTable(
                name: "push_subscriptions");

            migrationBuilder.DropTable(
                name: "title_ages");

            migrationBuilder.DropColumn(
                name: "seasons",
                table: "media_requests");

            migrationBuilder.DropColumn(
                name: "told",
                table: "media_requests");

            migrationBuilder.DropColumn(
                name: "find_intros",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "push_key",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "removal_auto_audio",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "removal_auto_dub",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "removal_auto_subtitles",
                table: "general_settings");
        }
    }
}
