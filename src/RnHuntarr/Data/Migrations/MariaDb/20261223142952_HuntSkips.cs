using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class HuntSkips : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "hunt_skips",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    entity_type = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    entity_key = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hunt_skips", x => new { x.instance_id, x.entity_type, x.entity_key });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "hunt_skips");
        }
    }
}
