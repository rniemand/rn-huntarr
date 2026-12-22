using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class PrivateSongLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_liked_tracks_instance_id_track_id",
                table: "liked_tracks");

            migrationBuilder.DropIndex(
                name: "IX_disliked_tracks_instance_id_track_id",
                table: "disliked_tracks");

            migrationBuilder.AddColumn<int>(
                name: "user_id",
                table: "saved_queues",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "user_id",
                table: "liked_tracks",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "user_id",
                table: "disliked_tracks",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "IX_liked_tracks_user_id_instance_id_track_id",
                table: "liked_tracks",
                columns: new[] { "user_id", "instance_id", "track_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_disliked_tracks_user_id_instance_id_track_id",
                table: "disliked_tracks",
                columns: new[] { "user_id", "instance_id", "track_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_liked_tracks_user_id_instance_id_track_id",
                table: "liked_tracks");

            migrationBuilder.DropIndex(
                name: "IX_disliked_tracks_user_id_instance_id_track_id",
                table: "disliked_tracks");

            migrationBuilder.DropColumn(
                name: "user_id",
                table: "saved_queues");

            migrationBuilder.DropColumn(
                name: "user_id",
                table: "liked_tracks");

            migrationBuilder.DropColumn(
                name: "user_id",
                table: "disliked_tracks");

            migrationBuilder.CreateIndex(
                name: "IX_liked_tracks_instance_id_track_id",
                table: "liked_tracks",
                columns: new[] { "instance_id", "track_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_disliked_tracks_instance_id_track_id",
                table: "disliked_tracks",
                columns: new[] { "instance_id", "track_id" },
                unique: true);
        }
    }
}
