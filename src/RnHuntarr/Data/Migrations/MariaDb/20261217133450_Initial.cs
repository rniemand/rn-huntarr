using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace RnHuntarr.Data.Migrations.MariaDb
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "app_defaults",
                columns: table => new
                {
                    app = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    sleep_duration = table.Column<int>(type: "int", nullable: false),
                    hourly_cap = table.Column<int>(type: "int", nullable: false),
                    monitored_only = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    missing_count = table.Column<int>(type: "int", nullable: false),
                    upgrade_count = table.Column<int>(type: "int", nullable: false),
                    skip_future = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    max_download_queue_size = table.Column<int>(type: "int", nullable: true),
                    missing_mode = table.Column<string>(type: "longtext", nullable: true),
                    upgrade_mode = table.Column<string>(type: "longtext", nullable: true),
                    release_type = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_app_defaults", x => x.app);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "arr_cache",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    key = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    json = table.Column<string>(type: "longtext", nullable: false),
                    shape = table.Column<int>(type: "int", nullable: false),
                    fetched_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    invalid = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    read_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_arr_cache", x => new { x.instance_id, x.key });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "disliked_tracks",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    track_id = table.Column<int>(type: "int", nullable: false),
                    artist_id = table.Column<int>(type: "int", nullable: false),
                    album_id = table.Column<int>(type: "int", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    artist = table.Column<string>(type: "longtext", nullable: false),
                    album = table.Column<string>(type: "longtext", nullable: false),
                    disliked_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_disliked_tracks", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "encode_jobs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    app = table.Column<string>(type: "longtext", nullable: false),
                    artist_id = table.Column<int>(type: "int", nullable: false),
                    album_id = table.Column<int>(type: "int", nullable: false),
                    track_file_id = table.Column<int>(type: "int", nullable: false),
                    position = table.Column<long>(type: "bigint", nullable: true),
                    source_path = table.Column<string>(type: "longtext", nullable: false),
                    output_path = table.Column<string>(type: "longtext", nullable: true),
                    backup_path = table.Column<string>(type: "longtext", nullable: true),
                    format = table.Column<string>(type: "longtext", nullable: false),
                    quality = table.Column<string>(type: "longtext", nullable: false),
                    options = table.Column<string>(type: "longtext", nullable: true),
                    status = table.Column<int>(type: "int", nullable: false),
                    message = table.Column<string>(type: "longtext", nullable: true),
                    size_before = table.Column<long>(type: "bigint", nullable: true),
                    size_after = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    finished_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    cleared_at = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_encode_jobs", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "favorite_movies",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    movie_id = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_favorite_movies", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "general_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false),
                    research_after_hours = table.Column<int>(type: "int", nullable: false),
                    auth_mode = table.Column<string>(type: "longtext", nullable: false),
                    trusted_proxies = table.Column<string>(type: "longtext", nullable: false),
                    ssl_verify = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    api_timeout = table.Column<int>(type: "int", nullable: false),
                    command_wait_delay = table.Column<int>(type: "int", nullable: false),
                    command_wait_attempts = table.Column<int>(type: "int", nullable: false),
                    max_download_queue_size = table.Column<int>(type: "int", nullable: false),
                    debug_mode = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    health_notices = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    public_url = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    notify_offline_minutes = table.Column<int>(type: "int", nullable: false),
                    history_retention_days = table.Column<int>(type: "int", nullable: false),
                    daily_download_limit_gb = table.Column<int>(type: "int", nullable: false),
                    tmdb_api_key = table.Column<string>(type: "varchar(400)", maxLength: 400, nullable: false),
                    sonarr_status_refresh = table.Column<int>(type: "int", nullable: false),
                    sonarr_stats_refresh = table.Column<int>(type: "int", nullable: false),
                    sonarr_queue_refresh = table.Column<int>(type: "int", nullable: false),
                    radarr_status_refresh = table.Column<int>(type: "int", nullable: false),
                    radarr_stats_refresh = table.Column<int>(type: "int", nullable: false),
                    radarr_queue_refresh = table.Column<int>(type: "int", nullable: false),
                    lidarr_status_refresh = table.Column<int>(type: "int", nullable: false),
                    lidarr_stats_refresh = table.Column<int>(type: "int", nullable: false),
                    lidarr_queue_refresh = table.Column<int>(type: "int", nullable: false),
                    sabnzbd_queue_refresh = table.Column<int>(type: "int", nullable: false),
                    sabnzbd_stats_refresh = table.Column<int>(type: "int", nullable: false),
                    sabnzbd_history_refresh = table.Column<int>(type: "int", nullable: false),
                    prowlarr_status_refresh = table.Column<int>(type: "int", nullable: false),
                    prowlarr_sent_refresh = table.Column<int>(type: "int", nullable: false),
                    profilarr_status_refresh = table.Column<int>(type: "int", nullable: false),
                    encoding_enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    encoding_format = table.Column<string>(type: "longtext", nullable: false),
                    encoding_quality = table.Column<string>(type: "longtext", nullable: false),
                    encoding_backup = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    encoding_auto = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    encoding_parallel = table.Column<int>(type: "int", nullable: false),
                    video_encoding_sonarr = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    video_preset_sonarr = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    video_encoding_radarr = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    video_preset_radarr = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    video_all_audio = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    video_all_subtitles = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    video_keep_smaller = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    video_parallel = table.Column<int>(type: "int", nullable: false),
                    video_auto_sonarr = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    video_auto_radarr = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    video_arr_path_sonarr = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    video_local_path_sonarr = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    video_arr_path_radarr = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    video_local_path_radarr = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_general_settings", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "health_hidden",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    key = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    hidden_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_health_hidden", x => new { x.instance_id, x.key });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "history",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    timestamp = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    display_name = table.Column<string>(type: "longtext", nullable: false),
                    entity_key = table.Column<string>(type: "longtext", nullable: false),
                    link_path = table.Column<string>(type: "longtext", nullable: true),
                    library_path = table.Column<string>(type: "longtext", nullable: true),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    app = table.Column<string>(type: "longtext", nullable: false),
                    operation = table.Column<string>(type: "longtext", nullable: false),
                    items_in_command = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_history", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "hourly_caps",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    hour_start = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    commands = table.Column<int>(type: "int", nullable: false),
                    items = table.Column<int>(type: "int", nullable: false),
                    upgrade_commands = table.Column<int>(type: "int", nullable: false),
                    upgrade_items = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hourly_caps", x => new { x.instance_id, x.hour_start });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "instances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    api_url = table.Column<string>(type: "longtext", nullable: false),
                    api_key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    paused = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    primary = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    cap_override = table.Column<int>(type: "int", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    import_path = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    app = table.Column<string>(type: "longtext", nullable: false),
                    sleep_duration = table.Column<int>(type: "int", nullable: false),
                    hourly_cap = table.Column<int>(type: "int", nullable: false),
                    monitored_only = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    missing_count = table.Column<int>(type: "int", nullable: false),
                    upgrade_count = table.Column<int>(type: "int", nullable: false),
                    skip_future = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    max_download_queue_size = table.Column<int>(type: "int", nullable: true),
                    missing_mode = table.Column<string>(type: "longtext", nullable: true),
                    upgrade_mode = table.Column<string>(type: "longtext", nullable: true),
                    release_type = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_instances", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "liked_tracks",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    track_id = table.Column<int>(type: "int", nullable: false),
                    artist_id = table.Column<int>(type: "int", nullable: false),
                    album_id = table.Column<int>(type: "int", nullable: false),
                    title = table.Column<string>(type: "longtext", nullable: false),
                    artist = table.Column<string>(type: "longtext", nullable: false),
                    album = table.Column<string>(type: "longtext", nullable: false),
                    liked_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_liked_tracks", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "notification_targets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    kind = table.Column<int>(type: "int", nullable: false),
                    url = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: false),
                    token = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    events = table.Column<string>(type: "longtext", nullable: false),
                    quiet_start = table.Column<TimeSpan>(type: "time(6)", nullable: true),
                    quiet_end = table.Column<TimeSpan>(type: "time(6)", nullable: true),
                    last_error = table.Column<string>(type: "longtext", nullable: true),
                    last_error_at = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_targets", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "profilarr_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false),
                    api_url = table.Column<string>(type: "longtext", nullable: false),
                    api_key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_profilarr_settings", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "prowlarr_grabs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    title = table.Column<string>(type: "varchar(700)", maxLength: 700, nullable: false),
                    indexer = table.Column<string>(type: "longtext", nullable: false),
                    category = table.Column<string>(type: "longtext", nullable: false),
                    sabnzbd = table.Column<string>(type: "longtext", nullable: false),
                    sent_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_prowlarr_grabs", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "prowlarr_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false),
                    api_url = table.Column<string>(type: "longtext", nullable: false),
                    api_key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_prowlarr_settings", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "sabnzbd_instances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    api_url = table.Column<string>(type: "longtext", nullable: false),
                    api_key = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    primary = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sabnzbd_instances", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "saved_queues",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    name = table.Column<string>(type: "longtext", nullable: false),
                    tracks_json = table.Column<string>(type: "longtext", nullable: false),
                    track_count = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_saved_queues", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "schedule_runs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    timestamp = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    schedule_id = table.Column<Guid>(type: "char(36)", nullable: true),
                    action = table.Column<string>(type: "longtext", nullable: false),
                    target = table.Column<string>(type: "longtext", nullable: false),
                    status = table.Column<string>(type: "longtext", nullable: false),
                    message = table.Column<string>(type: "longtext", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_schedule_runs", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "schedules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    hour = table.Column<int>(type: "int", nullable: false),
                    minute = table.Column<int>(type: "int", nullable: false),
                    days = table.Column<string>(type: "longtext", nullable: false),
                    action = table.Column<string>(type: "longtext", nullable: false),
                    target = table.Column<string>(type: "longtext", nullable: false),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    last_fired_on = table.Column<DateTime>(type: "date", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_schedules", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "searched_entities",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    entity_type = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    entity_key = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    last_searched_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    search_count = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_searched_entities", x => new { x.instance_id, x.entity_type, x.entity_key });
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "stats",
                columns: table => new
                {
                    instance_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    hunted = table.Column<long>(type: "bigint", nullable: false),
                    upgraded = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stats", x => x.instance_id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateTable(
                name: "user",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false),
                    username = table.Column<string>(type: "longtext", nullable: false),
                    password_hash = table.Column<string>(type: "longtext", nullable: false),
                    security_stamp = table.Column<string>(type: "longtext", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    totp_secret = table.Column<string>(type: "longtext", nullable: true),
                    totp_pending_secret = table.Column<string>(type: "longtext", nullable: true),
                    totp_last_step = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user", x => x.id);
                })
                .Annotation("Relational:Collation", "utf8mb4_bin");

            migrationBuilder.CreateIndex(
                name: "IX_disliked_tracks_instance_id_track_id",
                table: "disliked_tracks",
                columns: new[] { "instance_id", "track_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_encode_jobs_instance_id_album_id",
                table: "encode_jobs",
                columns: new[] { "instance_id", "album_id" });

            migrationBuilder.CreateIndex(
                name: "IX_encode_jobs_status",
                table: "encode_jobs",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_favorite_movies_instance_id_movie_id",
                table: "favorite_movies",
                columns: new[] { "instance_id", "movie_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_history_instance_id",
                table: "history",
                column: "instance_id");

            migrationBuilder.CreateIndex(
                name: "IX_history_timestamp",
                table: "history",
                column: "timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_liked_tracks_instance_id_track_id",
                table: "liked_tracks",
                columns: new[] { "instance_id", "track_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_prowlarr_grabs_sent_at",
                table: "prowlarr_grabs",
                column: "sent_at");

            migrationBuilder.CreateIndex(
                name: "IX_prowlarr_grabs_title",
                table: "prowlarr_grabs",
                column: "title");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "app_defaults");

            migrationBuilder.DropTable(
                name: "arr_cache");

            migrationBuilder.DropTable(
                name: "disliked_tracks");

            migrationBuilder.DropTable(
                name: "encode_jobs");

            migrationBuilder.DropTable(
                name: "favorite_movies");

            migrationBuilder.DropTable(
                name: "general_settings");

            migrationBuilder.DropTable(
                name: "health_hidden");

            migrationBuilder.DropTable(
                name: "history");

            migrationBuilder.DropTable(
                name: "hourly_caps");

            migrationBuilder.DropTable(
                name: "instances");

            migrationBuilder.DropTable(
                name: "liked_tracks");

            migrationBuilder.DropTable(
                name: "notification_targets");

            migrationBuilder.DropTable(
                name: "profilarr_settings");

            migrationBuilder.DropTable(
                name: "prowlarr_grabs");

            migrationBuilder.DropTable(
                name: "prowlarr_settings");

            migrationBuilder.DropTable(
                name: "sabnzbd_instances");

            migrationBuilder.DropTable(
                name: "saved_queues");

            migrationBuilder.DropTable(
                name: "schedule_runs");

            migrationBuilder.DropTable(
                name: "schedules");

            migrationBuilder.DropTable(
                name: "searched_entities");

            migrationBuilder.DropTable(
                name: "stats");

            migrationBuilder.DropTable(
                name: "user");
        }
    }
}
