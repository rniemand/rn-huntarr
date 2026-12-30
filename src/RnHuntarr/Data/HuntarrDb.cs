using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySql.EntityFrameworkCore.Extensions;

namespace RnHuntarr.Data;

/// <summary>
/// ARCH-08, DB-02: the single database, on MariaDB. Schema changes go through EF Core migrations (Data/Migrations, DB-04). Text is utf8mb4 with
/// binary collation everywhere, for an exact <c>=</c> and ordering (DB-05), and every string in a key or index has a length (DB-06).
/// </summary>
public sealed class HuntarrDb(DbContextOptions<HuntarrDb> options) : DbContext(options)
{
    public const string Collation = "utf8mb4_bin";

    /// <summary>DB-06: InnoDB can't index unbounded text. Checked against what writes them (docs/DATABASE.md §5.4).</summary>
    public static readonly IReadOnlyDictionary<(Type Entity, string Property), int> KeyLengths = new Dictionary<(Type, string), int>
    {
        [(typeof(AppDefaults), nameof(Data.AppDefaults.App))] = 16,
        [(typeof(SearchedEntity), nameof(SearchedEntity.EntityType))] = 32,
        [(typeof(SearchedEntity), nameof(SearchedEntity.EntityKey))] = 255,
        [(typeof(HuntSkip), nameof(HuntSkip.EntityType))] = 32,
        [(typeof(HuntSkip), nameof(HuntSkip.EntityKey))] = 255,
        [(typeof(ArrCacheEntry), nameof(ArrCacheEntry.Key))] = 255, // "movie/42", "tracks/artist/7"
        [(typeof(HealthHidden), nameof(Data.HealthHidden.Key))] = 255, // a SHA-256 in hex: 64
        [(typeof(ProwlarrGrab), nameof(ProwlarrGrab.Title))] = 700, // release names
        [(typeof(MediaRequest), nameof(MediaRequest.Mbid))] = 36, // a guid
        [(typeof(User), nameof(User.Username))] = 64,
        [(typeof(User), nameof(User.Role))] = 16,
    };

    public DbSet<GeneralSettings> GeneralSettings => Set<GeneralSettings>();
    public DbSet<AppDefaults> AppDefaults => Set<AppDefaults>();
    public DbSet<Instance> Instances => Set<Instance>();
    public DbSet<SearchedEntity> SearchedEntities => Set<SearchedEntity>();
    public DbSet<HuntSkip> HuntSkips => Set<HuntSkip>();
    public DbSet<HourlyCap> HourlyCaps => Set<HourlyCap>();
    public DbSet<HistoryEntry> History => Set<HistoryEntry>();
    public DbSet<InstanceStats> Stats => Set<InstanceStats>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Schedule> Schedules => Set<Schedule>();
    public DbSet<ScheduleRun> ScheduleRuns => Set<ScheduleRun>();
    public DbSet<SabnzbdInstance> SabnzbdInstances => Set<SabnzbdInstance>();
    public DbSet<ProfilarrSettings> ProfilarrSettings => Set<ProfilarrSettings>();
    public DbSet<ProwlarrSettings> ProwlarrSettings => Set<ProwlarrSettings>();
    public DbSet<PlexSettings> PlexSettings => Set<PlexSettings>();
    public DbSet<PlexAccount> PlexAccounts => Set<PlexAccount>();
    public DbSet<PlexSent> PlexSent => Set<PlexSent>();
    public DbSet<ProwlarrGrab> ProwlarrGrabs => Set<ProwlarrGrab>();
    public DbSet<LikedTrack> LikedTracks => Set<LikedTrack>();
    public DbSet<DislikedTrack> DislikedTracks => Set<DislikedTrack>();
    public DbSet<TrackLyrics> TrackLyrics => Set<TrackLyrics>();
    public DbSet<TrackRating> TrackRatings => Set<TrackRating>();
    public DbSet<TrackPlay> TrackPlays => Set<TrackPlay>();
    public DbSet<WatchProgress> WatchProgress => Set<WatchProgress>();
    public DbSet<PastViewing> PastViewings => Set<PastViewing>();
    public DbSet<MediaListItem> MediaList => Set<MediaListItem>();
    public DbSet<TitleRating> TitleRatings => Set<TitleRating>();
    public DbSet<HiddenTitle> HiddenTitles => Set<HiddenTitle>();
    public DbSet<WakeUp> WakeUps => Set<WakeUp>();
    public DbSet<MovieNight> MovieNights => Set<MovieNight>();
    public DbSet<MovieNightGuest> MovieNightGuests => Set<MovieNightGuest>();
    public DbSet<WatchedTime> WatchedTimes => Set<WatchedTime>();
    public DbSet<ListenedDay> ListenedDays => Set<ListenedDay>();
    public DbSet<MediaRequest> MediaRequests => Set<MediaRequest>();
    public DbSet<SkippedArtist> SkippedArtists => Set<SkippedArtist>();
    public DbSet<SkippedAlbum> SkippedAlbums => Set<SkippedAlbum>();
    public DbSet<Song> Songs => Set<Song>();
    public DbSet<SongLoudness> SongLoudness => Set<SongLoudness>();
    public DbSet<UserPref> UserPrefs => Set<UserPref>();
    public DbSet<SavedQueue> SavedQueues => Set<SavedQueue>();
    public DbSet<EncodeJob> EncodeJobs => Set<EncodeJob>();
    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();
    public DbSet<EpisodeIntro> EpisodeIntros => Set<EpisodeIntro>();
    public DbSet<TitleAge> TitleAges => Set<TitleAge>();
    public DbSet<SubtitleTiming> SubtitleTimings => Set<SubtitleTiming>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<HeldPush> HeldPushes => Set<HeldPush>();
    public DbSet<WaitingListen> WaitingListens => Set<WaitingListen>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
    public DbSet<ScreenDay> ScreenDays => Set<ScreenDay>();
    public DbSet<FavoriteMovie> FavoriteMovies => Set<FavoriteMovie>();
    public DbSet<CleanupKeep> CleanupKeeps => Set<CleanupKeep>();
    public DbSet<LeavingTitle> LeavingTitles => Set<LeavingTitle>();
    public DbSet<ProblemReport> ProblemReports => Set<ProblemReport>();
    public DbSet<ProblemMessage> ProblemMessages => Set<ProblemMessage>();
    public DbSet<FollowedShow> FollowedShows => Set<FollowedShow>();
    public DbSet<DiskSample> DiskSamples => Set<DiskSample>();
    public DbSet<NamedList> NamedLists => Set<NamedList>();
    public DbSet<NamedListItem> NamedListItems => Set<NamedListItem>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<PhoneVideo> PhoneVideos => Set<PhoneVideo>();
    public DbSet<SavedMoment> SavedMoments => Set<SavedMoment>();
    public DbSet<ListNews> ListNews => Set<ListNews>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<Passkey> Passkeys => Set<Passkey>();
    public DbSet<ArrCacheEntry> ArrCache => Set<ArrCacheEntry>();
    public DbSet<HealthHidden> HealthHidden => Set<HealthHidden>();
    public DbSet<NotificationTarget> NotificationTargets => Set<NotificationTarget>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // The Oracle provider has no primitive collections: store List<string> as JSON text.
        // First, so the loop below snake-cases these columns like the rest.
        foreach (var (type, name) in new[] { (typeof(GeneralSettings), nameof(Data.GeneralSettings.TrustedProxies)),
                     (typeof(Schedule), nameof(Schedule.Days)), (typeof(NotificationTarget), nameof(NotificationTarget.Events)) })
            b.Entity(type).Property(typeof(List<string>), name).HasConversion(new ValueConverter<List<string>, string>(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null), v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new()),
                new ValueComparer<List<string>>((x, y) => x!.SequenceEqual(y!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s)), v => v.ToList()));
        b.Ignore<List<string>>(); // discovered as an entity before the lines above made them properties

        b.Entity<GeneralSettings>().ToTable("general_settings").Property(s => s.Id).ValueGeneratedNever();
        b.Entity<AppDefaults>().ToTable("app_defaults").HasKey(d => d.App);
        b.Entity<Instance>().ToTable("instances");
        b.Entity<SearchedEntity>().ToTable("searched_entities").HasKey(s => new { s.InstanceId, s.EntityType, s.EntityKey });
        b.Entity<HuntSkip>().ToTable("hunt_skips").HasKey(s => new { s.InstanceId, s.EntityType, s.EntityKey });
        b.Entity<HourlyCap>().ToTable("hourly_caps").HasKey(c => new { c.InstanceId, c.HourStart });
        b.Entity<HistoryEntry>().ToTable("history");
        b.Entity<HistoryEntry>().HasIndex(h => h.Timestamp); // HIST-02 ordering, HIST-05 prune
        b.Entity<HistoryEntry>().HasIndex(h => h.InstanceId);
        b.Entity<InstanceStats>().ToTable("stats").HasKey(s => s.InstanceId);
        b.Entity<Schedule>().ToTable("schedules");
        b.Entity<ScheduleRun>().ToTable("schedule_runs");
        b.Entity<SabnzbdInstance>().ToTable("sabnzbd_instances");
        b.Entity<ProfilarrSettings>().ToTable("profilarr_settings").Property(s => s.Id).ValueGeneratedNever();
        b.Entity<ProwlarrSettings>().ToTable("prowlarr_settings").Property(s => s.Id).ValueGeneratedNever();
        b.Entity<PlexSettings>().ToTable("plex_settings").Property(s => s.Id).ValueGeneratedNever();
        b.Entity<PlexAccount>(e =>
        {
            e.ToTable("plex_accounts").HasKey(a => a.AccountId);
            e.Property(a => a.AccountId).ValueGeneratedNever();
        });
        b.Entity<PlexSent>().ToTable("plex_sent").HasKey(s => new { s.AccountId, s.Key });
        b.Entity<ProwlarrGrab>().ToTable("prowlarr_grabs").HasIndex(g => g.Title);
        b.Entity<ProwlarrGrab>().HasIndex(g => g.SentAt);
        b.Entity<LikedTrack>().ToTable("liked_tracks").HasIndex(l => new { l.UserId, l.InstanceId, l.TrackId }).IsUnique();
        b.Entity<DislikedTrack>().ToTable("disliked_tracks").HasIndex(l => new { l.UserId, l.InstanceId, l.TrackId }).IsUnique();
        b.Entity<TrackLyrics>().ToTable("track_lyrics").HasIndex(l => new { l.InstanceId, l.TrackId }).IsUnique();
        b.Entity<TrackRating>().ToTable("track_ratings").HasIndex(r => new { r.UserId, r.InstanceId, r.TrackId }).IsUnique();
        b.Entity<TrackPlay>().ToTable("track_plays").HasIndex(p => new { p.UserId, p.InstanceId, p.TrackId }).IsUnique();
        b.Entity<ListenedDay>().ToTable("listened_days").HasIndex(p => new { p.UserId, p.InstanceId, p.TrackId, p.Day }).IsUnique();
        b.Entity<WatchProgress>().ToTable("watch_progress").HasIndex(p => new { p.UserId, p.InstanceId, p.ItemId }).IsUnique();
        b.Entity<PastViewing>().ToTable("past_viewings").HasIndex(v => new { v.UserId, v.InstanceId, v.ItemId, v.At }).IsUnique();
        b.Entity<MediaListItem>().ToTable("media_list").HasIndex(l => new { l.UserId, l.InstanceId, l.ItemId }).IsUnique();
        b.Entity<TitleRating>().ToTable("title_ratings").HasIndex(r => new { r.UserId, r.InstanceId, r.ItemId }).IsUnique();
        b.Entity<HiddenTitle>().ToTable("hidden_titles").HasIndex(h => new { h.UserId, h.InstanceId, h.ItemId }).IsUnique();
        b.Entity<WakeUp>().ToTable("wake_ups").HasIndex(w => w.UserId);
        b.Entity<MovieNight>().ToTable("movie_nights").HasIndex(n => n.At);
        b.Entity<MovieNightGuest>().ToTable("movie_night_guests").HasIndex(g => new { g.NightId, g.UserId }).IsUnique();
        b.Entity<WatchedTime>().ToTable("watched_time").HasIndex(t => new { t.UserId, t.InstanceId, t.ItemId, t.Day }).IsUnique();
        b.Entity<MediaRequest>().ToTable("media_requests").HasIndex(r => new { r.UserId, r.InstanceId, r.Key, r.Mbid }).IsUnique();
        b.Entity<SkippedArtist>().ToTable("skipped_artists").HasIndex(a => new { a.UserId, a.InstanceId, a.ArtistId }).IsUnique();
        b.Entity<SkippedAlbum>().ToTable("skipped_albums").HasIndex(a => new { a.UserId, a.InstanceId, a.AlbumId }).IsUnique();
        b.Entity<Song>().ToTable("songs").HasIndex(s => new { s.InstanceId, s.TrackId }).IsUnique();
        b.Entity<Song>().HasIndex(s => new { s.InstanceId, s.ArtistId });
        b.Entity<SongLoudness>().ToTable("song_loudness").HasKey(l => new { l.InstanceId, l.FileId });
        b.Entity<UserPref>(e =>
        {
            e.ToTable("user_prefs");
            e.Property(p => p.Key).HasMaxLength(PrefEndpoints.MaxKeyLength);
            e.HasIndex(p => new { p.UserId, p.Key }).IsUnique();
        });
        b.Entity<SavedQueue>().ToTable("saved_queues");
        b.Entity<FavoriteMovie>().ToTable("favorite_movies").HasIndex(f => new { f.InstanceId, f.MovieId }).IsUnique();
        b.Entity<CleanupKeep>().ToTable("cleanup_keeps").HasIndex(k => new { k.InstanceId, k.ItemId }).IsUnique();
        b.Entity<LeavingTitle>().ToTable("leaving_titles").HasIndex(l => new { l.InstanceId, l.ItemId }).IsUnique();
        b.Entity<ProblemReport>().ToTable("problem_reports").HasIndex(p => p.UserId);
        b.Entity<ProblemMessage>().ToTable("problem_messages").HasIndex(m => m.ReportId);
        b.Entity<FollowedShow>().ToTable("followed_shows").HasIndex(f => new { f.UserId, f.InstanceId, f.SeriesId }).IsUnique();
        b.Entity<DiskSample>().ToTable("disk_samples").HasIndex(s => new { s.InstanceId, s.Day });
        b.Entity<NamedList>().ToTable("named_lists").HasIndex(l => l.UserId);
        b.Entity<NamedListItem>().ToTable("named_list_items").HasIndex(l => new { l.ListId, l.InstanceId, l.ItemId }).IsUnique();
        b.Entity<SavedMoment>().ToTable("saved_moments").HasIndex(m => m.UserId);
        b.Entity<ListNews>().ToTable("list_news").HasIndex(n => n.UserId);
        b.Entity<UserSession>().ToTable("user_sessions").HasIndex(s => s.UserId);
        b.Entity<UserSession>().Property(s => s.Id).ValueGeneratedNever();
        b.Entity<PhoneVideo>().ToTable("phone_videos").HasIndex(v => v.UserId);
        b.Entity<Invitation>(e =>
        {
            e.ToTable("invitations").HasIndex(i => i.TokenHash).IsUnique();
            e.Property(i => i.TokenHash).HasMaxLength(64);
        });
        b.Entity<ApiKey>(e =>
        {
            e.ToTable("api_keys").HasIndex(k => k.KeyHash).IsUnique();
            e.Property(k => k.KeyHash).HasMaxLength(64);
        });
        b.Entity<Passkey>(e =>
        {
            e.ToTable("passkeys").HasIndex(p => p.CredentialHash).IsUnique();
            e.Property(p => p.CredentialHash).HasMaxLength(64);
            e.HasIndex(p => p.UserId);
        });
        b.Entity<EncodeJob>().ToTable("encode_jobs").HasIndex(j => j.Status);
        b.Entity<EncodeJob>().HasIndex(j => new { j.InstanceId, j.AlbumId });
        b.Entity<MediaFile>(e =>
        {
            e.ToTable("media_files").HasKey(f => new { f.InstanceId, f.FileId });
            e.HasIndex(f => new { f.InstanceId, f.MediaId });
        });
        b.Entity<EpisodeIntro>().ToTable("episode_intros").HasKey(i => new { i.InstanceId, i.FileId });
        b.Entity<SubtitleTiming>(e =>
        {
            e.ToTable("subtitle_timings").HasKey(t => t.Mark);
            e.Property(t => t.Mark).HasMaxLength(32);
        });
        b.Entity<TitleAge>().ToTable("title_ages").HasKey(t => new { t.InstanceId, t.ItemId });
        b.Entity<PushSubscription>(e =>
        {
            e.ToTable("push_subscriptions").HasIndex(p => p.EndpointHash).IsUnique();
            e.Property(p => p.EndpointHash).HasMaxLength(64);
        });
        b.Entity<HeldPush>().ToTable("held_pushes").HasIndex(p => p.UserId);
        b.Entity<WaitingListen>().ToTable("waiting_listens").HasIndex(l => l.UserId);
        b.Entity<InboxMessage>().ToTable("inbox_messages").HasIndex(m => m.UserId);
        b.Entity<ScreenDay>().ToTable("screen_days").HasIndex(d => new { d.UserId, d.Day }).IsUnique();
        b.Entity<ArrCacheEntry>().ToTable("arr_cache").HasKey(e => new { e.InstanceId, e.Key });
        b.Entity<HealthHidden>().ToTable("health_hidden").HasKey(h => new { h.InstanceId, h.Key });
        b.Entity<NotificationTarget>().ToTable("notification_targets");
        b.Entity<User>().ToTable("user").HasIndex(u => u.Username).IsUnique();
        b.Entity<User>().Property(u => u.CalendarKey).HasMaxLength(64);
        b.Entity<User>().Property(u => u.ListenBrainzToken).HasMaxLength(100);
        b.Entity<User>().Property(u => u.Colour).HasMaxLength(20);
        b.Entity<User>().Property(u => u.Icon).HasMaxLength(20);
        b.Entity<SavedQueue>().Property(q => q.Cover).HasMaxLength(64);

        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var p in entity.GetProperties())
            {
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
                if (p.ClrType == typeof(DateTime))
                    p.SetValueConverter(new ValueConverter<DateTime, DateTime>(
                        v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc)));
                if (p.ClrType == typeof(ArrApp))
                    p.SetValueConverter(new ValueConverter<ArrApp, string>(
                        v => v.ToString().ToLowerInvariant(), v => Enum.Parse<ArrApp>(v, true)));
                if (p.ClrType == typeof(UserRole))
                    p.SetValueConverter(new ValueConverter<UserRole, string>(
                        v => v.ToString().ToLowerInvariant(), v => Enum.Parse<UserRole>(v, true)));
            }
        }

        MySQLModelBuilderExtensions.UseCollation(b, Collation);
        foreach (var entity in b.Model.GetEntityTypes().ToList())
        {
            // Collation only (here and on the model): utf8mb4_bin implies utf8mb4, and a charset makes the provider generate
            // migration code that calls its extension classes without importing them (or internal ones): it doesn't compile.
            b.Entity(entity.ClrType).ForMySQLHasCollation(Collation);
            foreach (var p in entity.GetProperties())
            {
                if (KeyLengths.TryGetValue((entity.ClrType, p.Name), out var max)) p.SetMaxLength(max);
                // The provider stores DateTimeOffset to the whole second; stored as a UTC DateTime it keeps microseconds.
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset))
                    p.SetValueConverter(new ValueConverter<DateTimeOffset, DateTime>(v => v.UtcDateTime, v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc))));
                // It reads time and date columns back as TimeSpan and DateTime, and can't make a TimeOnly or DateOnly of them.
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(TimeOnly))
                    p.SetValueConverter(new ValueConverter<TimeOnly, TimeSpan>(v => v.ToTimeSpan(), v => TimeOnly.FromTimeSpan(v)));
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateOnly))
                {
                    p.SetValueConverter(new ValueConverter<DateOnly, DateTime>(v => v.ToDateTime(TimeOnly.MinValue), v => DateOnly.FromDateTime(v)));
                    p.SetColumnType("date");
                }
            }
        }
    }

    /// <summary>Applies pending migrations and seeds any missing settings rows with built-in defaults (CFG-02).</summary>
    public void Initialize()
    {
        Database.Migrate();
        Seed();
    }

    /// <summary>CFG-02: adds any missing settings rows with built-in defaults.</summary>
    public void Seed()
    {
        if (!GeneralSettings.Any()) GeneralSettings.Add(new());
        if (!ProfilarrSettings.Any()) ProfilarrSettings.Add(new());
        if (!ProwlarrSettings.Any()) ProwlarrSettings.Add(new());
        if (!PlexSettings.Any()) PlexSettings.Add(new());
        var existing = AppDefaults.Select(d => d.App).ToHashSet();
        AppDefaults.AddRange(Enum.GetValues<ArrApp>().Where(a => !existing.Contains(a)).Select(Data.AppDefaults.BuiltIn));
        SaveChanges();
    }
}
