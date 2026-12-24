using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemovalParallel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "removal_parallel",
                table: "general_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1); // SUBS-13: existing installs get the default, not 0
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "removal_parallel",
                table: "general_settings");
        }
    }
}
