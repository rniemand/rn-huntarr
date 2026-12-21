using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations
{
    /// <inheritdoc />
    public partial class Songs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "songs",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    instance_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    track_id = table.Column<int>(type: "INTEGER", nullable: false),
                    artist_id = table.Column<int>(type: "INTEGER", nullable: false),
                    album_id = table.Column<int>(type: "INTEGER", nullable: false),
                    title = table.Column<string>(type: "TEXT", nullable: false),
                    artist = table.Column<string>(type: "TEXT", nullable: false),
                    album = table.Column<string>(type: "TEXT", nullable: false),
                    genres = table.Column<string>(type: "TEXT", nullable: false),
                    duration_ms = table.Column<int>(type: "INTEGER", nullable: false),
                    year = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_songs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_songs_instance_id_artist_id",
                table: "songs",
                columns: new[] { "instance_id", "artist_id" });

            migrationBuilder.CreateIndex(
                name: "IX_songs_instance_id_track_id",
                table: "songs",
                columns: new[] { "instance_id", "track_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "songs");
        }
    }
}
