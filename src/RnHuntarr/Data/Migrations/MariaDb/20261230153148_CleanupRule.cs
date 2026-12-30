using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class CleanupRule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "recovery_codes",
                table: "user",
                type: "longtext",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "auto",
                table: "leaving_titles",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "backup_folder",
                table: "general_settings",
                type: "varchar(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "backup_keep",
                table: "general_settings",
                type: "int",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<bool>(
                name: "cleanup_auto",
                table: "general_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "cleanup_auto_days",
                table: "general_settings",
                type: "int",
                nullable: false,
                defaultValue: 90);

            migrationBuilder.AddColumn<bool>(
                name: "cleanup_auto_low_only",
                table: "general_settings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "cleanup_auto_notice",
                table: "general_settings",
                type: "int",
                nullable: false,
                defaultValue: 14);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "recovery_codes",
                table: "user");

            migrationBuilder.DropColumn(
                name: "auto",
                table: "leaving_titles");

            migrationBuilder.DropColumn(
                name: "backup_folder",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "backup_keep",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "cleanup_auto",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "cleanup_auto_days",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "cleanup_auto_low_only",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "cleanup_auto_notice",
                table: "general_settings");
        }
    }
}
