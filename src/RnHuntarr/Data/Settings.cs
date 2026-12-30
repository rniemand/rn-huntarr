using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json.Serialization;

namespace RnHuntarr.Data;

public enum ArrApp { Sonarr, Radarr, Lidarr, Readarr }

/// <summary>
/// The apps the API, engine and UI offer. Readarr stays in the enum, and its rows in the DB, but was dropped from v1:
/// no maintained build can add books any more (Q-7, D-20).
/// </summary>
public static class ArrApps
{
    public static readonly ArrApp[] Supported = [ArrApp.Sonarr, ArrApp.Radarr, ArrApp.Lidarr];
}

/// <summary>§5.2 general settings; a single row (Id = 1). Property initialisers are the built-in defaults.</summary>
public sealed class GeneralSettings : IValidatableObject
{
    [JsonIgnore] public int Id { get; set; } = 1;

    [Range(1, 8760, ErrorMessage = RangeMsg)] public int ResearchAfterHours { get; set; } = 168;
    [AllowedValues("login", "local_bypass", "no_login", ErrorMessage = "Must be login, local_bypass or no_login.")]
    public string AuthMode { get; set; } = "login";
    public List<string> TrustedProxies { get; set; } = [];
    public bool SslVerify { get; set; } = true;
    [Range(10, 600, ErrorMessage = RangeMsg)] public int ApiTimeout { get; set; } = 120;
    [Range(1, int.MaxValue, ErrorMessage = MinMsg)] public int CommandWaitDelay { get; set; } = 1;
    [Range(1, int.MaxValue, ErrorMessage = MinMsg)] public int CommandWaitAttempts { get; set; } = 600;
    [Range(-1, int.MaxValue, ErrorMessage = MinMsg)] public int MaxDownloadQueueSize { get; set; } = -1;
    public bool DebugMode { get; set; }
    /// <summary>HEALTH-06: list the apps' notices ("a new version is available") with their errors and warnings.</summary>
    public bool HealthNotices { get; set; }
    /// <summary>DISK-02: warn when a root folder's disk has less than this many GB free; 0 = off.</summary>
    [Range(0, 100000, ErrorMessage = RangeMsg)] public int DiskSpaceLowGb { get; set; } = 50;
    /// <summary>CLEAN-12: Clean up gives a day by itself to what everyone finished at least so many days ago.</summary>
    public bool CleanupAuto { get; set; }
    [Range(7, 3650, ErrorMessage = RangeMsg)] public int CleanupAutoDays { get; set; } = 90;
    /// <summary>How many days ahead that day is.</summary>
    [Range(3, 90, ErrorMessage = RangeMsg)] public int CleanupAutoNotice { get; set; } = 14;
    /// <summary>Only on disks that are low (DISK-02), and no more than makes room.</summary>
    public bool CleanupAutoLowOnly { get; set; } = true;
    /// <summary>OPS-09: how many scheduled backups are kept. OPS-16: a second folder they are copied to; empty: none.</summary>
    [Range(1, 365, ErrorMessage = RangeMsg)] public int BackupKeep { get; set; } = 7;
    [StringLength(500, ErrorMessage = "At most {1} characters.")] public string BackupFolder { get; set => field = value.Trim(); } = "";
    /// <summary>UPD-01: ask Docker Hub once a day whether a newer RnHuntarr is out.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>NOTIFY-06: RnHuntarr's own address as the user reaches it, for links in notifications; empty: no links.</summary>
    [StringLength(500, ErrorMessage = "At most {1} characters.")]
    public string PublicUrl { get; set => field = Instance.NormalizeUrl(value); } = "";
    /// <summary>NOTIFY-05: how long an app must be unreachable before <c>app_offline</c> is sent.</summary>
    [Range(5, 120, ErrorMessage = RangeMsg)] public int NotifyOfflineMinutes { get; set; } = 10;
    /// <summary>NOTIFY-13: the day (0 = Sunday) and hour, local time, of the weekly "new this week" message.</summary>
    [Range(0, 6, ErrorMessage = RangeMsg)] public int WeeklySummaryDay { get; set; } = 5;
    [Range(0, 23, ErrorMessage = RangeMsg)] public int WeeklySummaryHour { get; set; } = 17;
    /// <summary>NOTIFY-13: when the last one was dealt with, so a restart doesn't repeat it.</summary>
    [JsonIgnore] public DateTime? WeeklySummaryAt { get; set; }
    /// <summary>CAL-01: what the calendar link's address holds; empty: there is no link.</summary>
    [JsonIgnore] public string CalendarKey { get; set; } = "";
    /// <summary>SUM-01: the SHA-256 of the key for <c>/api/summary</c>; empty: there is none.</summary>
    [JsonIgnore] public string SummaryKeyHash { get; set; } = "";
    [Range(1, 3650, ErrorMessage = RangeMsg)] public int HistoryRetentionDays { get; set; } = 90;
    /// <summary>LIMIT-01: stop hunting for the day once SABnzbd has downloaded this many GB today; 0 = off.</summary>
    [Range(0, 100000, ErrorMessage = RangeMsg)] public int DailyDownloadLimitGb { get; set; }
    /// <summary>SDISC-01: the TMDB API key (v3 key or v4 read access token) for Sonarr's Discover tab. Write-only (SEC-07), like an *arr key.</summary>
    [JsonIgnore, StringLength(400, ErrorMessage = "At most {1} characters.")] public string TmdbApiKey { get; set; } = "";
    public bool HasTmdbApiKey => TmdbApiKey.Length > 0;
    /// <summary>SUBS-02: the OpenSubtitles.com API key and account for fetching subtitles. The key and password are write-only (SEC-07).</summary>
    [JsonIgnore, StringLength(400, ErrorMessage = "At most {1} characters.")] public string OpenSubtitlesApiKey { get; set; } = "";
    public bool HasOpenSubtitlesApiKey => OpenSubtitlesApiKey.Length > 0;
    [StringLength(200, ErrorMessage = "At most {1} characters.")] public string OpenSubtitlesUsername { get; set => field = value.Trim(); } = "";
    [JsonIgnore, StringLength(400, ErrorMessage = "At most {1} characters.")] public string OpenSubtitlesPassword { get; set; } = "";
    public bool HasOpenSubtitlesPassword => OpenSubtitlesPassword.Length > 0;

    // REFRESH-01: how often the UI reloads each app's data, in seconds; edited in each app's Refresh section.
    // The *arr status and library counts come from one call for all apps, so Home uses the shortest of them.
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int SonarrStatusRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int SonarrStatsRefresh { get; set; } = 60;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int SonarrQueueRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int RadarrStatusRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int RadarrStatsRefresh { get; set; } = 60;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int RadarrQueueRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int LidarrStatusRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int LidarrStatsRefresh { get; set; } = 60;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int LidarrQueueRefresh { get; set; } = 30;
    [Range(1, 3600, ErrorMessage = RangeMsg)] public int SabnzbdQueueRefresh { get; set; } = 3;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int SabnzbdStatsRefresh { get; set; } = 15;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int SabnzbdHistoryRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int ProwlarrStatusRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int ProwlarrSentRefresh { get; set; } = 30;
    [Range(5, 3600, ErrorMessage = RangeMsg)] public int ProfilarrStatusRefresh { get; set; } = 30;

    // ENC-01: re-encoding Lidarr track files with ffmpeg; every option is off until the user opts in.
    public bool EncodingEnabled { get; set; }
    public string EncodingFormat { get; set; } = "mp3";
    public string EncodingQuality { get; set; } = "v0";
    /// <summary>ENC-04: move each original to the backup folder instead of deleting it.</summary>
    public bool EncodingBackup { get; set; }
    /// <summary>ENC-06: queue newly imported Lidarr tracks automatically.</summary>
    public bool EncodingAuto { get; set; }
    /// <summary>ENC-15: how many audio files encode at once (video stays one at a time).</summary>
    [Range(1, 14, ErrorMessage = RangeMsg)] public int EncodingParallel { get; set; } = 1;

    /// <summary>ENC-47: no file starts to encode while someone watches a video.</summary>
    public bool EncodingHoldWatching { get; set; } = true;
    /// <summary>ENC-07: the queue is paused; by hand or by a schedule (SCHED-19).</summary>
    [JsonIgnore] public bool EncodingPaused { get; set; }

    /// <summary>ENC-25: the highest sample rate (Hz) an encoded file keeps; 0 keeps the original's.</summary>
    public int EncodingMaxRate { get; set; }
    /// <summary>ENC-25: FLAC and ALAC files are written as 16-bit.</summary>
    public bool EncodingSixteenBit { get; set; }
    /// <summary>ENC-25: surround files are mixed down to stereo.</summary>
    public bool EncodingStereo { get; set; }

    // VENC-01: encoding Sonarr and Radarr files to the video folder with HandBrake, each with its own preset (VENC-03).
    public bool VideoEncodingSonarr { get; set; }
    [StringLength(200)] public string VideoPresetSonarr { get; set; } = DefaultVideoPreset;
    public bool VideoEncodingRadarr { get; set; }
    [StringLength(200)] public string VideoPresetRadarr { get; set; } = DefaultVideoPreset;
    public const string DefaultVideoPreset = "Fast 1080p30";
    /// <summary>VENC-09: keep every audio track and every subtitle track (HandBrake's presets keep one audio track and no subtitles).</summary>
    public bool VideoAllAudio { get; set; } = true;
    public bool VideoAllSubtitles { get; set; } = true;
    /// <summary>VENC-11: discard an encode that came out no smaller than its original.</summary>
    public bool VideoKeepSmaller { get; set; } = true;
    /// <summary>VENC-17: how many Sonarr and Radarr files encode at once.</summary>
    [Range(1, 8, ErrorMessage = RangeMsg)] public int VideoParallel { get; set; } = 1;
    /// <summary>SUBS-13: how many files have their subtitles removed at once, their audio, and how many are converted (VENC-24).</summary>
    [Range(1, 4, ErrorMessage = RangeMsg)] public int RemovalSubtitlesParallel { get; set; } = 1;
    [Range(1, 4, ErrorMessage = RangeMsg)] public int RemovalAudioParallel { get; set; } = 1;
    [Range(1, 4, ErrorMessage = RangeMsg)] public int ContainerParallel { get; set; } = 1;
    /// <summary>SUBS-17: the languages whose audio and subtitles stay when the others are removed, by name or code: "English, French".</summary>
    [StringLength(200)] public string KeepLanguages { get; set; } = "English";
    /// <summary>SUBS-20: how many days a file is kept as it was before its audio or subtitles were removed; 0: not at all.</summary>
    [Range(0, 90, ErrorMessage = RangeMsg)] public int RemovalKeepDays { get; set; }
    /// <summary>VENC-24: the container Sonarr and Radarr files should be in: mkv or mp4.</summary>
    [StringLength(10)] public string VideoContainer { get; set; } = "mkv";
    /// <summary>SUBS-21: the audio or subtitles in other languages go from newly imported files by themselves; with RemovalAutoDub also where the original sound would.</summary>
    public bool RemovalAutoAudio { get; set; }
    public bool RemovalAutoSubtitles { get; set; }
    public bool RemovalAutoDub { get; set; }
    /// <summary>WATCH-43, 60: intros and credits are found by comparing the sound of a season's episodes, for files that don't name theirs.</summary>
    public bool FindIntros { get; set; }
    /// <summary>MEDIA-78: the subtitles of every file are read, to find a scene by what is said in it.</summary>
    public bool FindLines { get; set; }
    /// <summary>CAST-02: addresses of Chromecasts that aren't found by themselves: "192.168.1.20, 192.168.1.21".</summary>
    [StringLength(1000)] public string CastDevices { get; set; } = "";
    /// <summary>CAST-09: which device is behind each of them: "192.168.1.20=its id".</summary>
    [JsonIgnore, StringLength(4000)] public string CastIds { get; set; } = "";
    /// <summary>CAST-13: the ids of the devices whose remote everyone has, with commas between them.</summary>
    [JsonIgnore, StringLength(4000)] public string CastShared { get; set; } = "";
    /// <summary>CAST-14: when each device is left alone, as JSON by its id. No length: another wide column is more than a row of MariaDB holds.</summary>
    [JsonIgnore] public string CastRules { get; set; } = "";
    /// <summary>CAST-05: where a TV reaches RnHuntarr; empty: at the address the browser has it open at.</summary>
    [StringLength(500)] public string CastUrl { get; set; } = "";
    /// <summary>REQ-11: the key RnHuntarr signs its messages to browsers with, made when it is first needed.</summary>
    [JsonIgnore] public string PushKey { get; set; } = "";
    /// <summary>WATCH-38: the player's seek bar shows a picture of the place under the pointer; ffmpeg makes each when it's asked for.</summary>
    public bool VideoSeekPictures { get; set; }
    /// <summary>WATCH-44: they are made for every file beforehand and kept, in the background.</summary>
    public bool VideoSeekPicturesAhead { get; set; }
    /// <summary>VENC-12: queue newly imported Sonarr episodes / Radarr movies automatically.</summary>
    public bool VideoAutoSonarr { get; set; }
    public bool VideoAutoRadarr { get; set; }
    /// <summary>
    /// VENC-16: where Sonarr's / Radarr's folder is in RnHuntarr, when they see it at another path (Sonarr's <c>/media/tv</c> mounted
    /// here at <c>/tv</c>). No translation while the app's path is empty.
    /// </summary>
    [StringLength(500)] public string VideoArrPathSonarr { get; set; } = "";
    [StringLength(500)] public string VideoLocalPathSonarr { get; set; } = "/tv";
    [StringLength(500)] public string VideoArrPathRadarr { get; set; } = "";
    [StringLength(500)] public string VideoLocalPathRadarr { get; set; } = "/movies";

    /// <summary>VENC-16: a Sonarr or Radarr file path as RnHuntarr sees it.</summary>
    public string? LocalPath(ArrApp app, string? path) => app switch
    {
        ArrApp.Sonarr => Transcode.EncodePaths.Map(path, VideoArrPathSonarr, VideoLocalPathSonarr),
        ArrApp.Radarr => Transcode.EncodePaths.Map(path, VideoArrPathRadarr, VideoLocalPathRadarr),
        _ => path,
    };

    internal const string RangeMsg = "Must be between {1} and {2}.";
    internal const string MinMsg = "Must be at least {1}.";

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (PublicUrl.Length > 0 && !Instance.IsHttpUrl(PublicUrl)) yield return new("Must be an http:// or https:// URL.", [nameof(PublicUrl)]);
        if (CastUrl.Length > 0 && !Instance.IsHttpUrl(CastUrl)) yield return new("Must be an http:// or https:// URL.", [nameof(CastUrl)]);
        if (Cast.CastDevices.Parse(CastDevices).Contains(null)) yield return new("Must be IP addresses, with commas between them: 192.168.1.20, 192.168.1.21.", [nameof(CastDevices)]);
        foreach (var p in TrustedProxies.Where(p => !IPAddress.TryParse(p, out _) && !IPNetwork.TryParse(p, out _)))
            yield return new($"'{p}' is not an IP address or CIDR.", [nameof(TrustedProxies)]);
        if (!Transcode.EncodeFormats.All.TryGetValue(EncodingFormat, out var format))
            yield return new($"Must be one of: {string.Join(", ", Transcode.EncodeFormats.All.Keys)}.", [nameof(EncodingFormat)]);
        else if (!format.Qualities.ContainsKey(EncodingQuality))
            yield return new($"Must be one of: {string.Join(", ", format.Qualities.Keys)}.", [nameof(EncodingQuality)]);
        var keep = KeepLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (keep.Length == 0) yield return new("Name at least one language.", [nameof(KeepLanguages)]);
        foreach (var language in keep.Where(l => Subtitles.SubtitleFiles.Code(l) is null))
            yield return new($"'{language}' isn't a language RnHuntarr knows. Write them as English, French.", [nameof(KeepLanguages)]);
        if (!Transcode.ContainerChanger.Targets.Contains(VideoContainer)) yield return new($"Must be one of: {string.Join(", ", Transcode.ContainerChanger.Targets)}.", [nameof(VideoContainer)]);
        if (EncodingMaxRate is not (0 or 44100 or 48000)) yield return new("Must be one of: 0, 44100, 48000.", [nameof(EncodingMaxRate)]);
        if (string.IsNullOrWhiteSpace(VideoPresetSonarr)) yield return new("Pick a preset.", [nameof(VideoPresetSonarr)]);
        if (string.IsNullOrWhiteSpace(VideoPresetRadarr)) yield return new("Pick a preset.", [nameof(VideoPresetRadarr)]);
        foreach (var (arr, local, name) in new[] { (VideoArrPathSonarr, VideoLocalPathSonarr, nameof(VideoLocalPathSonarr)),
                     (VideoArrPathRadarr, VideoLocalPathRadarr, nameof(VideoLocalPathRadarr)) })
            if (arr.Trim().Length > 0 && !Path.IsPathFullyQualified(local.Trim()))
                yield return new("Must be a full path in RnHuntarr's container, such as /tv.", [name]);
    }
}

/// <summary>§5.1 search settings shared by app defaults and instances (D-5).</summary>
public abstract class SearchSettings : IValidatableObject
{
    public ArrApp App { get; set; }

    [Range(60, 604800, ErrorMessage = GeneralSettings.RangeMsg)] public int SleepDuration { get; set; } = 900;
    [Range(1, 500, ErrorMessage = GeneralSettings.RangeMsg)] public int HourlyCap { get; set; } = 20;
    public bool MonitoredOnly { get; set; } = true;
    [Range(0, 100, ErrorMessage = GeneralSettings.RangeMsg)] public int MissingCount { get; set; } = 1;
    [Range(0, 100, ErrorMessage = GeneralSettings.RangeMsg)] public int UpgradeCount { get; set; }
    public bool SkipFuture { get; set; } = true;
    /// <summary>HUNT-30: search the latest releases first instead of a random pick.</summary>
    public bool NewestFirst { get; set; }
    [Range(-1, int.MaxValue, ErrorMessage = GeneralSettings.MinMsg)] public int? MaxDownloadQueueSize { get; set; }

    // App-specific (§5.1); null for apps that don't have the key. The first allowed value is the default.
    public string? MissingMode { get; set; }
    public string? UpgradeMode { get; set; }
    public string? ReleaseType { get; set; }

    private static readonly Dictionary<ArrApp, (string[]? Missing, string[]? Upgrade, string[]? Release)> Modes = new()
    {
        [ArrApp.Sonarr] = (["episodes", "season_packs", "shows"], ["episodes", "season_packs"], null),
        [ArrApp.Radarr] = (null, null, ["physical", "digital", "cinema"]),
        [ArrApp.Lidarr] = (["artist", "album"], null, null),
        [ArrApp.Readarr] = (null, null, null),
    };

    protected void ApplyAppModeDefaults()
    {
        var m = Modes[App];
        (MissingMode, UpgradeMode, ReleaseType) = (m.Missing?[0], m.Upgrade?[0], m.Release?[0]);
    }

    /// <summary>Copies every search setting (and the app) onto <paramref name="target"/>.</summary>
    public void CopySearchSettingsTo(SearchSettings target)
    {
        foreach (var p in typeof(SearchSettings).GetProperties())
            p.SetValue(target, p.GetValue(this));
    }

    public virtual IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (!Modes.TryGetValue(App, out var m))
        {
            yield return new("Unknown app.", [nameof(App)]);
            yield break;
        }
        foreach (var (value, allowed, field) in new[] {
            (MissingMode, m.Missing, nameof(MissingMode)),
            (UpgradeMode, m.Upgrade, nameof(UpgradeMode)),
            (ReleaseType, m.Release, nameof(ReleaseType)) })
        {
            if (allowed is null && value is not null)
                yield return new($"Not used by {App}; leave empty.", [field]);
            else if (allowed is not null && !allowed.Contains(value))
                yield return new($"Must be one of: {string.Join(", ", allowed)}.", [field]);
        }
    }
}

/// <summary>Per-app defaults a new instance is created from (D-5, CFG-02).</summary>
public sealed class AppDefaults : SearchSettings
{
    public static AppDefaults BuiltIn(ArrApp app)
    {
        var d = new AppDefaults { App = app };
        d.ApplyAppModeDefaults();
        return d;
    }

    public Instance NewInstance(string name)
    {
        var i = new Instance { Name = name };
        CopySearchSettingsTo(i);
        return i;
    }
}

public sealed class Instance : SearchSettings, IHasApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required(ErrorMessage = "Required."), StringLength(100, ErrorMessage = "At most {1} characters.")]
    public string Name { get; set; } = "";
    /// <summary>Trimmed, trailing / and \ stripped (§5.1).</summary>
    public string ApiUrl { get; set => field = NormalizeUrl(value); } = "";
    /// <summary>Write-only over the API (SEC-07): never serialised, only <see cref="HasApiKey"/>.</summary>
    [JsonIgnore, StringLength(200, ErrorMessage = "At most {1} characters.")] public string ApiKey { get; set; } = "";
    public bool HasApiKey => ApiKey.Length > 0;
    public bool Enabled { get; set; } = true;
    public bool Paused { get; set; }
    /// <summary>HOME-25: when a pause ends by itself; null: it doesn't.</summary>
    [JsonIgnore] public DateTime? PausedUntil { get; set; }
    /// <summary>HOME-01: the one each Home app card shows. Set only by POST .../primary, never by a save.</summary>
    public bool Primary { get; set; }
    [Range(1, 500, ErrorMessage = GeneralSettings.RangeMsg)] public int? CapOverride { get; set; }
    [JsonIgnore] public DateTimeOffset? DeletedAt { get; set; }
    /// <summary>IMPORT-01: the folder an automatic import scans, as the *arr sees it; null = no import.</summary>
    [StringLength(500, ErrorMessage = "At most {1} characters.")]
    public string? ImportPath { get; set => field = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }
    /// <summary>LPROF-01: the quality profile a show, movie or artist is moved to before a search; null = each keeps its own.</summary>
    [Range(1, int.MaxValue, ErrorMessage = "Not a quality profile.")] public int? QualityProfileId { get; set; }
    /// <summary>HUNT-29: hunt only shows, movies or artists with this tag (the *arr's id), and never those with the other; null = no limit.</summary>
    [Range(1, int.MaxValue, ErrorMessage = "Not a tag.")] public int? OnlyTagId { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Not a tag.")] public int? SkipTagId { get; set; }

    /// <summary>HUNT-29: whether the hunts may search something with these tags; with a limit set, not when they are unknown.</summary>
    public bool AllowsTags(IReadOnlyCollection<int>? tags) => OnlyTagId is null && SkipTagId is null
        || tags is not null && (OnlyTagId is not { } only || tags.Contains(only)) && (SkipTagId is not { } skip || !tags.Contains(skip));

    public override IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        foreach (var r in base.Validate(context)) yield return r;
        if (ImportPath is not null && !ImportCommands.ContainsKey(App))
            yield return new($"Not used by {App}; leave empty.", [nameof(ImportPath)]);
        if (QualityProfileId is not null && App is not (ArrApp.Sonarr or ArrApp.Radarr or ArrApp.Lidarr))
            yield return new($"Not used by {App}; leave empty.", [nameof(QualityProfileId)]);
        if (SkipTagId is not null && SkipTagId == OnlyTagId)
            yield return new("Pick another tag than the one to search, or nothing would be searched.", [nameof(SkipTagId)]);
        if (ApiUrl.Length > 0 && !IsHttpUrl(ApiUrl))
            yield return new("Must be an http:// or https:// URL.", [nameof(ApiUrl)]);
    }

    /// <summary>IMPORT-02: each app's "scan this folder and import what you find" command.</summary>
    public static readonly Dictionary<ArrApp, string> ImportCommands = new()
    {
        [ArrApp.Sonarr] = "DownloadedEpisodesScan",
        [ArrApp.Radarr] = "DownloadedMoviesScan",
        [ArrApp.Lidarr] = "DownloadedAlbumsScan",
    };

    public static string NormalizeUrl(string url) => url.Trim().TrimEnd('/', '\\');

    public static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}
