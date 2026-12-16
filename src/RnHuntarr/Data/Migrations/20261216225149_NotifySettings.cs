using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class NotifySettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "notify_offline_minutes",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10); // NOTIFY-05: existing installs get the default, not 0

            migrationBuilder.AddColumn<string>(
                name: "public_url",
                table: "general_settings",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "notify_offline_minutes",
                table: "general_settings");

            migrationBuilder.DropColumn(
                name: "public_url",
                table: "general_settings");
        }
    }
}
