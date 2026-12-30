using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RnHuntarr;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Profilarr;
using RnHuntarr.Prowlarr;
using RnHuntarr.Sabnzbd;
using RnHuntarr.Transcode;
using Serilog;
using Serilog.Core;

var builder = WebApplication.CreateBuilder(args);

// ARCH-04: all config/state under one directory; ./config while developing.
var configDir = builder.Configuration["CONFIG_DIR"]
    ?? (builder.Environment.IsDevelopment() ? "config" : "/config");
configDir = Path.GetFullPath(configDir, builder.Environment.ContentRootPath);
Directory.CreateDirectory(configDir);

var port = builder.Configuration.GetValue("PORT", 9705);
builder.WebHost.UseUrls($"http://*:{port}");

var levelSwitch = new LoggingLevelSwitch();
builder.Services.AddSingleton(levelSwitch);
builder.Services.AddSerilog(lc => Logging.Configure(lc, Path.Combine(configDir, "logs"), levelSwitch), preserveStaticLogger: true);

builder.Services.AddSingleton(new AppPaths(configDir));
// ENC-04: originals are moved here before encoding when backups are on; a mount of its own in Docker.
// VENC-04: Sonarr and Radarr files are encoded to VIDEO_DIR's tv and movies folders.
builder.Services.AddSingleton(new RnHuntarr.Transcode.EncodePaths(Path.GetFullPath(builder.Configuration["BACKUP_DIR"]
    ?? (builder.Environment.IsDevelopment() ? Path.Combine(configDir, "backup") : "/backup")),
    Path.GetFullPath(builder.Configuration["VIDEO_DIR"] ?? (builder.Environment.IsDevelopment() ? Path.Combine(configDir, "video") : "/video"))));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new StartupInfo(sp.GetRequiredService<TimeProvider>().GetUtcNow()));
var database = DatabaseConfig.From(builder.Configuration, configDir); // DB-01/02: SQLite unless DB_ENGINE=mariadb
var restored = !database.IsMariaDb && Backup.ApplyRestore(configDir); // OPS-10: before the database and keys are opened
database.Register(builder.Services);
builder.Services.AddSingleton<SettingsChanged>();
Auth.Register(builder.Services, configDir);
ArrClientFactory.Register(builder.Services);
builder.Services.AddSingleton<LrcLib>(); // LYR-01
builder.Services.AddSingleton<NewVersion>(); // UPD-01
builder.Services.AddSingleton<RnHuntarr.Subtitles.SubtitleSources>(); // SUBS-02
builder.Services.AddSingleton(Random.Shared);
builder.Services.AddResponseCompression(o => // UI-54: only where Auth.UseAuth says
{
    o.EnableForHttps = true;
    o.MimeTypes = [.. Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes, "image/svg+xml"];
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Optimal);
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Optimal);
builder.Services.AddMemoryCache(); // PSRCH-02: Prowlarr download links stay server-side
builder.Services.AddSingleton<RnHuntarr.Engine.DailyDownloadLimit>();
builder.Services.AddSingleton<IHuntStep, HuntStep>();
builder.Services.AddSingleton<IHuntStrategy, RnHuntarr.Engine.Strategies.RadarrStrategy>();
builder.Services.AddSingleton<IHuntStrategy, RnHuntarr.Engine.Strategies.SonarrStrategy>();
builder.Services.AddSingleton<IHuntStrategy, RnHuntarr.Engine.Strategies.LidarrStrategy>();
builder.Services.AddSingleton<Supervisor>();
builder.Services.AddSingleton<RnHuntarr.Arr.SearchIndex>();
builder.Services.AddSingleton<RnHuntarr.Arr.CoverCache>(); // LIB-45
builder.Services.AddSingleton<RnHuntarr.Arr.ArrCache>(); // CACHE-01
builder.Services.AddHostedService(sp => sp.GetRequiredService<Supervisor>());
builder.Services.AddSingleton<BackgroundJobs>(); // ENC-28
builder.Services.AddHostedService<DailyPruner>();
builder.Services.AddSingleton<SystemLoad>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SystemLoad>());
builder.Services.AddSingleton<SabnzbdSpeedHistory>(); // SAB-15
builder.Services.AddHostedService(sp => sp.GetRequiredService<SabnzbdSpeedHistory>());
builder.Services.AddHostedService<SabnzbdLimits>(); // SAB-27
builder.Services.AddSingleton<RnHuntarr.Engine.Scheduler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Engine.Scheduler>());
builder.Services.AddSingleton<RnHuntarr.Transcode.Ffmpeg>();
builder.Services.AddSingleton<RnHuntarr.Transcode.HandBrake>();
builder.Services.AddSingleton<RnHuntarr.Transcode.EncodeMemory>(); // VENC-21
builder.Services.AddSingleton<RnHuntarr.Watch.WatchSessions>(); // WATCH-13
builder.Services.AddSingleton<RnHuntarr.Watch.PhoneVideos>(); // MEDIA-74
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Watch.PhoneVideos>());
builder.Services.AddSingleton<RnHuntarr.Watch.Together>(); // WATCH-45
builder.Services.AddSingleton<RnHuntarr.Watch.ListenRooms>(); // PLAY-47
builder.Services.AddSingleton<RnHuntarr.Watch.Players>(); // PLAY-49
builder.Services.AddSingleton<RnHuntarr.Media.MovieNights>(); // MEDIA-99
builder.Services.AddSingleton<RnHuntarr.Watch.Guests>(); // PLAY-51
builder.Services.AddSingleton<RnHuntarr.Arr.SpeakerSongs>(); // PLAY-45
builder.Services.AddSingleton<RnHuntarr.Cast.ICastFinder, RnHuntarr.Cast.MdnsFinder>(); // CAST-02
builder.Services.AddSingleton<RnHuntarr.Cast.CastDevices>();
builder.Services.AddSingleton<RnHuntarr.Cast.Caster>(); // CAST-03
builder.Services.AddSingleton<RnHuntarr.Cast.WakeUps>(); // CAST-17
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Cast.WakeUps>());
builder.Services.AddSingleton<RnHuntarr.Media.Picks>(); // MEDIA-77
builder.Services.AddSingleton<RnHuntarr.Media.EpisodePictures>(); // MEDIA-15
builder.Services.AddSingleton<RnHuntarr.Media.RemovedRows>(); // REQ-16, PROB-06
builder.Services.AddSingleton<RnHuntarr.Transcode.Encoder>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Transcode.Encoder>());
builder.Services.AddSingleton<RnHuntarr.Transcode.EncodeWatcher>();
builder.Services.AddSingleton<RnHuntarr.Subtitles.TrackRemover>(); // SUBS-08
builder.Services.AddSingleton<ContainerChanger>(); // VENC-24
builder.Services.AddSingleton<RnHuntarr.Health.HealthChanged>(); // HEALTH-10
builder.Services.AddSingleton<RnHuntarr.Health.HealthMonitor>(); // HEALTH-01
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Health.HealthMonitor>());
builder.Services.AddSingleton<RnHuntarr.Notify.Notifier>(); // NOTIFY-07
builder.Services.AddSingleton<RnHuntarr.Notify.NotifyRules>(); // NOTIFY-04/05
builder.Services.AddHostedService<RnHuntarr.Notify.NotifyWorker>();
builder.Services.AddSingleton<RnHuntarr.Notify.MediaNotices>(); // NOTIFY-12/13
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Notify.MediaNotices>());
builder.Services.AddHostedService<RnHuntarr.Arr.HistoryWatcher>(); // CACHE-05, and the history ENC-06/VENC-12 auto-encode from
builder.Services.AddHostedService<RnHuntarr.Arr.SongIndexer>(); // SONG-02
builder.Services.AddSingleton<ListenBrainzPlays>(); // PLAY-54
builder.Services.AddHostedService(sp => sp.GetRequiredService<ListenBrainzPlays>());
builder.Services.AddSingleton<RnHuntarr.Arr.Loudness>(); // PLAY-40
builder.Services.AddSingleton<RnHuntarr.Arr.LightSongs>(); // PLAY-43
builder.Services.AddSingleton<RnHuntarr.Arr.LyricsFinder>(); // LYR-05
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Arr.LyricsFinder>());
builder.Services.AddHostedService<RnHuntarr.Arr.LibraryWarmer>(); // CACHE-15
builder.Services.AddSingleton<RnHuntarr.Media.MediaScanner>(); // SCAN-02
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Media.MediaScanner>());
builder.Services.AddSingleton<RnHuntarr.Watch.SeekPictures>(); // WATCH-44
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Watch.SeekPictures>());
builder.Services.AddSingleton<RnHuntarr.Watch.IntroFinder>(); // WATCH-43
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Watch.IntroFinder>());
builder.Services.AddSingleton<RnHuntarr.Watch.SpokenLines>(); // MEDIA-78
builder.Services.AddSingleton<RnHuntarr.Watch.LineIndexer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Watch.LineIndexer>());
builder.Services.AddSingleton<RnHuntarr.Media.LeavingTitles>(); // CLEAN-09
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Media.LeavingTitles>());
builder.Services.AddSingleton<Passkeys>(); // AUTH-09
builder.Services.AddSingleton<TvSignIn>(); // AUTH-12
builder.Services.AddSingleton<ApiKeys>(); // AUTH-17
builder.Services.AddSingleton<TitleAges>(); // USERS-37
builder.Services.AddSingleton<RnHuntarr.Notify.WebPush>(); // REQ-11
builder.Services.AddSingleton<RnHuntarr.Plex.PlexGate>(); // PLEX-16
builder.Services.AddSingleton<RnHuntarr.Plex.PlexApi>();
builder.Services.AddSingleton<RnHuntarr.Plex.PlexPlaying>(); // PLEX-17
builder.Services.AddHostedService<RnHuntarr.Plex.PlexWatcher>(); // PLEX-19
builder.Services.AddSingleton<RnHuntarr.Plex.PlexArt>(); // PLEX-09
builder.Services.AddSingleton<RnHuntarr.Plex.PlexSync>(); // PLEX-03
builder.Services.AddHostedService(sp => sp.GetRequiredService<RnHuntarr.Plex.PlexSync>());
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(9)); // ARCH-06: inside Docker's 10 s
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
    o.SerializerOptions.RespectNullableAnnotations = true; // SEC-11: null is not a valid value for a non-nullable field
});

// §16: the API description, so it can be scripted. Behind sign-in like the rest of /api.
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info = new() { Title = "RnHuntarr API", Version = SystemEndpoints.Version.Split('+')[0],
        Description = "Session cookie auth (POST /api/auth/login); non-GET requests need the X-CSRF-Token header echoing the XSRF-TOKEN cookie. "
            + $"Or an API key in the {ApiKeys.Header} header, without either. Every key: {string.Join(", ", ApiKeys.Reads)}. One that may control hunting also: {string.Join(", ", ApiKeys.Controls)}. "
            + "Errors are JSON: {\"error\": \"…\"}, or for bad fields {\"errors\": {\"field\": [\"…\"]}}." };
    // API-02: grouped by what they are about: the part after /api, or after an instance's id
    foreach (var (path, item) in doc.Paths)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var tag = parts is ["api", "instances", "{id}", var of, ..] ? of : parts is ["api", var area, ..] ? area : "system";
        (doc.Tags ??= new HashSet<Microsoft.OpenApi.OpenApiTag>()).Add(new() { Name = tag });
        foreach (var operation in (item.Operations ?? []).Values) operation.Tags = new HashSet<Microsoft.OpenApi.OpenApiTagReference> { new(tag, doc) };
    }
    return Task.CompletedTask;
}));

var app = builder.Build();
if (restored) app.Logger.LogWarning("Restored the backup");
app.Services.GetRequiredService<StartupInfo>(); // pin the start time now, not at first request
app.Services.GetRequiredService<RnHuntarr.Watch.WatchSessions>(); // WATCH-12: empties its temporary folder

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
    string? unsaved = null;
    database.Migrate(db, app.Logger, applyRestore: () => app.Services.GetRequiredService<StartupInfo>().RestoreProblem = Backup.ApplyRestore(db, configDir, app.Logger), // OPS-14: before the keys are read
        beforeUpdate: () => unsaved = Backup.BeforeUpdate(database, app.Services.GetRequiredService<AppPaths>(), app.Services.GetRequiredService<TimeProvider>(), app.Logger)); // OPS-15
    db.Seed();
    if (unsaved is not null) app.Services.GetRequiredService<RnHuntarr.Notify.NotifyRules>().BackupFailed(unsaved, "Updated without a backup");
    Auth.ResetIfRequested(app.Configuration, db, app.Logger);
    levelSwitch.ApplyDebugMode(db.GeneralSettings.Single().DebugMode);
}
app.Logger.LogInformation("RnHuntarr {Version} started; config dir {ConfigDir}", SystemEndpoints.Version, configDir);

Auth.UseAuth(app);
app.MapOpenApi("/api/openapi.json");
app.MapAuthEndpoints();
app.MapUserEndpoints();
Passkeys.Map(app);
app.MapUsersEndpoints();
ApiKeys.Map(app); // AUTH-17
TvSignIn.Map(app); // AUTH-12
app.MapScreenTimeEndpoints();
app.MapSystemEndpoints();
app.MapSettingsEndpoints();
app.MapEngineEndpoints();
RnHuntarr.Health.HealthEndpoints.MapHealthEndpoints(app);
RnHuntarr.Notify.NotifyEndpoints.MapNotifyEndpoints(app);
RnHuntarr.Notify.WebPush.MapPushEndpoints(app);
RnHuntarr.Notify.Inbox.MapInboxEndpoints(app);
app.MapStatsEndpoints();
app.MapSummaryEndpoints();
app.MapLogEndpoints();
app.MapArrLogEndpoints();
app.MapArrQueueEndpoints();
app.MapManualImportEndpoints();
app.MapLibraryEndpoints();
app.MapLikeEndpoints();
app.MapSongEndpoints();
app.MapPrefEndpoints();
app.MapLyricsEndpoints();
app.MapSavedQueueEndpoints();
app.MapCalendarFeed();
app.MapSearchEndpoints();
app.MapUpgradeEndpoints();
app.MapHistoryEndpoints();
app.MapStateEndpoints();
app.MapScheduleEndpoints();
app.MapSabnzbdEndpoints();
app.MapProfilarrEndpoints();
app.MapProwlarrEndpoints();
RnHuntarr.Plex.PlexEndpoints.MapPlexEndpoints(app);
app.MapEncodingEndpoints();
app.MapVideoEndpoints();
app.MapContainerEndpoints();
RnHuntarr.Watch.PhoneVideoEndpoints.MapPhoneVideoEndpoints(app);
RnHuntarr.Subtitles.SubtitleEndpoints.MapSubtitleEndpoints(app);
RnHuntarr.Watch.WatchEndpoints.MapWatchEndpoints(app);
RnHuntarr.Cast.CastEndpoints.MapCastEndpoints(app);
RnHuntarr.Watch.TogetherEndpoints.MapTogetherEndpoints(app);
RnHuntarr.Watch.MomentEndpoints.MapMomentEndpoints(app);
RnHuntarr.Media.HistoryImport.MapHistoryImport(app);
RnHuntarr.Watch.ListenEndpoints.MapListenEndpoints(app);
RnHuntarr.Media.PickEndpoints.MapPickEndpoints(app);
RnHuntarr.Media.MovieNights.MapNightEndpoints(app);
RnHuntarr.Watch.Players.MapPlayerEndpoints(app);
RnHuntarr.Watch.Guests.MapGuestEndpoints(app);
RnHuntarr.Cast.WakeUps.MapWakeUpEndpoints(app);
RnHuntarr.AccountData.MapDataEndpoints(app);
RnHuntarr.Media.MediaEndpoints.MapMediaEndpoints(app);
RnHuntarr.Media.Viewing.MapViewingEndpoints(app);
RnHuntarr.Media.Listening.MapListeningEndpoints(app);
RnHuntarr.Media.Mixes.MapMixEndpoints(app);
RnHuntarr.Media.RequestEndpoints.MapRequestEndpoints(app);
RnHuntarr.Media.CleanupEndpoints.MapCleanupEndpoints(app);
RnHuntarr.Media.LeavingTitles.MapLeavingEndpoints(app);
RnHuntarr.Media.ProblemEndpoints.MapProblemEndpoints(app);
RnHuntarr.Media.ListEndpoints.MapListEndpoints(app);
RnHuntarr.Watch.LineEndpoints.MapLineEndpoints(app);
app.MapPages();

app.Run();

public partial class Program;
