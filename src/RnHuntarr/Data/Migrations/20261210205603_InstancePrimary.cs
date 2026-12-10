using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class InstancePrimary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "primary",
                table: "instances",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // Existing installs: each app's first live instance by name becomes primary (HOME-01).
            migrationBuilder.Sql("""
                UPDATE instances SET "primary" = 1 WHERE id IN (
                    SELECT (SELECT id FROM instances i WHERE i.app = a.app AND i.deleted_at IS NULL ORDER BY i.name LIMIT 1)
                    FROM (SELECT DISTINCT app FROM instances) a);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "primary",
                table: "instances");
        }
    }
}
