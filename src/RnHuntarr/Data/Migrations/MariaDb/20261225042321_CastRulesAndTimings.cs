using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class CastRulesAndTimings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cast_rules",
                table: "general_settings",
                type: "longtext",
                nullable: false);

            migrationBuilder.CreateTable(
                name: "subtitle_timings",
                columns: table => new
                {
                    mark = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    late = table.Column<double>(type: "double", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subtitle_timings", x => x.mark);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "subtitle_timings");

            migrationBuilder.DropColumn(
                name: "cast_rules",
                table: "general_settings");
        }
    }
}
