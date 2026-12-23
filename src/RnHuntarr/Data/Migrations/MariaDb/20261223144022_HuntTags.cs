using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class HuntTags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "only_tag_id",
                table: "instances",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "skip_tag_id",
                table: "instances",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "only_tag_id",
                table: "instances");

            migrationBuilder.DropColumn(
                name: "skip_tag_id",
                table: "instances");
        }
    }
}
