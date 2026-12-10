using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class SabnzbdPrimary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "primary",
                table: "sabnzbd_instances",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // Existing installs: the first instance by name becomes primary (SAB-06).
            migrationBuilder.Sql("""UPDATE sabnzbd_instances SET "primary" = 1 WHERE id = (SELECT id FROM sabnzbd_instances ORDER BY name LIMIT 1);""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "primary",
                table: "sabnzbd_instances");
        }
    }
}
