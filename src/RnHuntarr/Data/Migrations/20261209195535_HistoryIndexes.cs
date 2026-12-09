using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class HistoryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_history_instance_id",
                table: "history",
                column: "instance_id");

            migrationBuilder.CreateIndex(
                name: "IX_history_timestamp",
                table: "history",
                column: "timestamp");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_history_instance_id",
                table: "history");

            migrationBuilder.DropIndex(
                name: "IX_history_timestamp",
                table: "history");
        }
    }
}
