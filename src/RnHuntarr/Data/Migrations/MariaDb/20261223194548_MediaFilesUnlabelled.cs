using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class MediaFilesUnlabelled : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Languages without a two-letter code were kept as "und"; those files are read again.
            migrationBuilder.Sql("DELETE FROM media_files WHERE audio_languages LIKE '%und%' OR subtitle_languages LIKE '%und%'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
