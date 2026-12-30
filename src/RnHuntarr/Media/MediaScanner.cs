using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;

namespace RnHuntarr.Media;

/// <summary>
/// SCAN-02/03: keeps <see cref="HuntarrDb.MediaFiles"/> equal to the video files of every Sonarr and Radarr instance. Soon after the start and
/// then daily it goes through all of them, one at a time with a pause after each it reads; a file that hasn't changed is only looked at.
/// In between, a show or movie whose files changed (<see cref="ArrCache.FilesChanged"/>) is gone through at once.
/// </summary>
public sealed class MediaScanner : BackgroundService
{
    private static readonly TimeSpan After = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>After each file read, and a tenth of it after each show or movie looked at: a whole library takes hours, and nothing else notices.</summary>
    public TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly ArrClientFactory _arr;
    private readonly Ffmpeg _ffmpeg;
    private readonly TimeProvider _clock;
    private readonly IConfiguration _config;
    private readonly BackgroundJobs _jobs;
    private readonly ILogger<MediaScanner> _log;
    private readonly HashSet<(Guid Instance, int Media)> _changed = [];
    private readonly SemaphoreSlim _wake = new(0);
    private readonly HashSet<Guid> _failing = [];

    public MediaScanner(IServiceScopeFactory scopes, ArrClientFactory arr, ArrCache cache, Ffmpeg ffmpeg, TimeProvider clock, IConfiguration config, BackgroundJobs jobs, ILogger<MediaScanner> log)
    {
        _jobs = jobs;
        (_scopes, _arr, _ffmpeg, _clock, _config, _log) = (scopes, arr, ffmpeg, clock, config, log);
        if (Enabled) cache.FilesChanged += Changed;
    }

    /// <summary>As SONGS_BACKGROUND: the test host turns this off.</summary>
    public bool Enabled => _config.GetValue("MEDIA_SCAN_BACKGROUND", true);

    /// <summary>SCAN-05: how far the pass is, in shows and movies; the files that weren't where the *arr says; and when the last pass ended.</summary>
    public sealed record State(bool Running, int Done, int Total, int Unseen, DateTimeOffset? FinishedAt);
    public State Status { get; private set; } = new(false, 0, 0, 0, null);

    private sealed record Item(int Id, int Season, string? Path);

    private void Changed(Guid instance, int media)
    {
        lock (_changed) _changed.Add((instance, media));
        _wake.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        try
        {
            await _jobs.Wait(BackgroundJobs.MediaScan, After, ct);
            while (true)
            {
                try { await _jobs.Run(BackgroundJobs.MediaScan, () => Pass(ct), ct); }
                catch (Win32Exception) { _log.LogWarning("ffprobe isn't installed, so media files can't be scanned. RnHuntarr's Docker image has it."); }
                catch (Exception e) when (!ct.IsCancellationRequested) { _log.LogError(e, "Scanning the media files failed; trying again soon"); }
                using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var next = _jobs.Wait(BackgroundJobs.MediaScan, Interval, ct);
                while (await Task.WhenAny(next, _wake.WaitAsync(over.Token)) != next)
                {
                    try { await ScanChanged(ct); }
                    catch (Exception e) when (DatabaseOutage.Is(e)) // DB-14: they are still to be scanned
                    {
                        _log.LogError(e, "Scanning the changed media files failed; trying again in a minute");
                        await Task.Delay(TimeSpan.FromMinutes(1), _clock, ct);
                        _wake.Release();
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested) { _log.LogError(e, "Scanning the changed media files failed; the next daily scan reads them"); } // DB-14: thrown on, it would stop RnHuntarr
                }
                await over.CancelAsync();
                await next;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>SCAN-02: every file of every instance.</summary>
    public async Task Pass(CancellationToken ct)
    {
        Status = Status with { Running = true, Done = 0, Total = 0, Unseen = 0 };
        try
        {
            var (settings, instances) = await Use(async db => (await db.GeneralSettings.AsNoTracking().SingleAsync(ct),
                await db.Instances.AsNoTracking().Where(i => (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr) && i.DeletedAt == null).ToListAsync(ct)));
            var live = instances.ConvertAll(i => i.Id);
            await Use(db => db.MediaFiles.Where(f => !live.Contains(f.InstanceId)).ExecuteDeleteAsync(ct));
            var read = 0;
            foreach (var instance in instances.Where(i => i.Enabled && i.ApiUrl != "" && i.HasApiKey))
                try
                {
                    read += await Pass(instance, _arr.Create(instance, settings), settings, ct);
                    _failing.Remove(instance.Id);
                }
                catch (Exception e) when (e is not Win32Exception && !DatabaseOutage.Is(e) && !ct.IsCancellationRequested)
                {
                    _jobs.Problem(BackgroundJobs.MediaScan, $"{instance.Name}: {ArrErrors.Describe(e, instance.App)}");
                    if (_failing.Add(instance.Id)) // once per outage
                        _log.LogWarning("Couldn't scan all of {Instance}'s files, trying again in a day: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
                }
            Status = Status with { FinishedAt = _clock.GetUtcNow() };
            _log.LogInformation("Scanned the media files: {Read} read, the rest unchanged, {Unseen} not found", read, Status.Unseen);
        }
        finally { Status = Status with { Running = false }; }
    }

    private async Task<int> Pass(Instance instance, ArrClient client, GeneralSettings settings, CancellationToken ct)
    {
        // Straight from the *arr, not the cache: what it doesn't list is deleted here.
        List<(int Id, List<Item>? Files)> titles = instance.App == ArrApp.Radarr
            ? (await client.Get<List<RadarrMovieIn>>("movie", ct)).ConvertAll(m => (m.Id, (List<Item>?)FilesOf(m)))
            : (await client.Get<List<SonarrSeries>>("series", ct)).ConvertAll(s => (s.Id, (List<Item>?)null)); // its files are asked per show
        var ids = titles.Select(t => t.Id).ToHashSet();
        foreach (var gone in (await Use(db => db.MediaFiles.Where(f => f.InstanceId == instance.Id).Select(f => f.MediaId).Distinct().ToListAsync(ct))).Where(id => !ids.Contains(id)))
            await Use(db => db.MediaFiles.Where(f => f.InstanceId == instance.Id && f.MediaId == gone).ExecuteDeleteAsync(ct));
        Status = Status with { Total = Status.Total + titles.Count };
        var read = 0;
        foreach (var (id, files) in titles)
        {
            // a movie that changed since the list was made is in _changed, and gone through again
            read += await Scan(instance, settings, id, files ?? await FilesOf(client, instance.App, id, ct), () => ScanChanged(ct), ct);
            Status = Status with { Done = Status.Done + 1 };
            await ScanChanged(ct);
            await Task.Delay(Pause / 10, _clock, ct);
        }
        return read;
    }

    /// <summary>SCAN-03: the shows and movies whose files changed. One that can't be read now waits for the next pass.</summary>
    public async Task ScanChanged(CancellationToken ct)
    {
        List<(Guid Instance, int Media)> changed;
        lock (_changed)
        {
            if (_changed.Count == 0) return;
            changed = [.. _changed];
            _changed.Clear();
        }
        try
        {
            var (settings, instances) = await Use(async db => (await db.GeneralSettings.AsNoTracking().SingleAsync(ct),
                await db.Instances.AsNoTracking().Where(i => i.DeletedAt == null && i.Enabled).ToListAsync(ct)));
            foreach (var (id, media) in changed)
                if (instances.Find(i => i.Id == id) is { App: ArrApp.Sonarr or ArrApp.Radarr, HasApiKey: true } instance)
                    try { await Scan(instance, settings, media, await FilesOf(_arr.Create(instance, settings), instance.App, media, ct), null, ct); }
                    catch (Exception e) when (!DatabaseOutage.Is(e) && !ct.IsCancellationRequested)
                    {
                        _log.LogDebug(e, "Couldn't scan {Media} of {Instance} again", media, instance.Name);
                    }
        }
        catch (Exception e) when (DatabaseOutage.Is(e))
        {
            lock (_changed) _changed.UnionWith(changed); // the ones done are only looked at again
            throw;
        }
    }

    private static List<Item> FilesOf(RadarrMovieIn movie) => movie.MovieFile is { } f ? [new(f.Id, 0, f.Path)] : [];

    private static async Task<List<Item>> FilesOf(ArrClient client, ArrApp app, int media, CancellationToken ct)
    {
        try
        {
            return app == ArrApp.Radarr ? FilesOf(await client.Get<RadarrMovieIn>($"movie/{media}", ct))
                : (await client.Get<List<SonarrEpisodeFile>>($"episodefile?seriesId={media}", ct)).ConvertAll(f => new Item(f.Id, f.SeasonNumber, f.Path));
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { return []; } // it left the library
    }

    /// <summary>Makes the table equal to a show's or movie's files; <paramref name="between"/> runs after each file read. Returns how many were read.</summary>
    private async Task<int> Scan(Instance instance, GeneralSettings settings, int media, List<Item> files, Func<Task>? between, CancellationToken ct)
    {
        var rows = await Use(db => db.MediaFiles.AsNoTracking().Where(f => f.InstanceId == instance.Id && f.MediaId == media).ToDictionaryAsync(f => f.FileId, ct));
        var gone = rows.Keys.Except(files.Select(f => f.Id)).ToList();
        foreach (var some in gone.Chunk(500))
        {
            var ids = some.ToList();
            await Use(db => db.MediaFiles.Where(f => f.InstanceId == instance.Id && ids.Contains(f.FileId)).ExecuteDeleteAsync(ct));
        }
        var read = 0;
        // a season's files share a folder: it's listed once
        // shortcut: a folder with every movie loose in it is listed once per movie; keep the last listing if that takes too long somewhere.
        foreach (var folder in files.Select(f => (File: f, Path: settings.LocalPath(instance.App, f.Path))).Where(f => !string.IsNullOrEmpty(f.Path))
            .Select(f => (f.File, Path: Path.GetFullPath(f.Path!))).GroupBy(f => Path.GetDirectoryName(f.Path) ?? ""))
        {
            var names = SubtitleFiles.In(folder.Key);
            foreach (var (file, path) in folder)
            {
                // Not there now, perhaps only a disk that isn't mounted: what is known of it stays.
                if (names is null || new FileInfo(path) is not { Exists: true } info)
                {
                    if (between is not null) Status = Status with { Unseen = Status.Unseen + 1 }; // a pass counts them
                    continue;
                }
                if (!await Look(instance.Id, new(file.Id, media, file.Season, path), rows.GetValueOrDefault(file.Id), info, names, ct)) continue;
                read++;
                await Task.Delay(Pause, _clock, ct);
                if (between is not null) await between();
            }
        }
        return read;
    }

    /// <summary>Makes a file's entry true: read again if it changed (true), else only its subtitle files.</summary>
    private async Task<bool> Look(Guid instance, VideoFile file, MediaFile? row, FileInfo info, List<string> names, CancellationToken ct)
    {
        var beside = SubtitleFiles.For(file.Path!, names);
        if (row is null || !Same(row, info))
        {
            try { await ReadFile(instance, file, info, JsonSerializer.Serialize(beside, Json), ct); }
            catch (EncodeException) { } // recorded
            return true;
        }
        if (row.SubtitleFiles != JsonSerializer.Serialize(beside, Json)) await PutBeside(instance, file.Id, beside, ct);
        return false;
    }

    /// <summary>SCAN-03: a file RnHuntarr itself just changed, or put a subtitle beside: its entry is true when this returns.</summary>
    public async Task Rescan(Guid instance, VideoFile file)
    {
        if (!Enabled) return;
        try
        {
            file = file with { Path = Path.GetFullPath(file.Path!) };
            var row = await Use(db => db.MediaFiles.AsNoTracking().SingleOrDefaultAsync(f => f.InstanceId == instance && f.FileId == file.Id));
            if (SubtitleFiles.In(Path.GetDirectoryName(file.Path!)!) is { } names && new FileInfo(file.Path!) is { Exists: true } info)
                await Look(instance, file, row, info, names, CancellationToken.None);
        }
        catch (Exception e) { _log.LogWarning("Couldn't scan {Path} again: {Error}", file.Path, e.Message); } // what was done to it is done all the same
    }

    /// <summary>SCAN-06: what the subtitle and audio lists need of a file. Audio leaves out what only a commentary or description is in, which is in Extra.
    /// Audio and Subtitles are null when ffprobe couldn't read it.</summary>
    public sealed record Known(int FileId, int MediaId, long Size, string? Audio, string? Subtitles, List<string> Extra, List<SubtitleFiles.Local> Beside);

    /// <summary>SUBS-16: the audio tracks of these files, in the file's order.</summary>
    public async Task<Dictionary<int, List<AudioTrack>>> AudioTracks(Guid instance, List<int> files, CancellationToken ct)
    {
        var found = new Dictionary<int, List<AudioTrack>>();
        foreach (var some in files.Chunk(500).Select(c => c.ToList()))
            foreach (var row in await Use(db => db.MediaFiles.Where(f => f.InstanceId == instance && some.Contains(f.FileId) && f.Details != null).Select(f => new { f.FileId, f.Details }).ToListAsync(ct)))
                {
                var details = JsonSerializer.Deserialize<MediaDetails>(row.Details!, Json)!;
                found[row.FileId] = [.. details.Tracks.Where(t => t.Type == "audio")
                    .Select(t => new AudioTrack(t.Language, t.Codec, t.Profile, t.Layout, t.Channels, t.Title, t.Extra, (long)(t.BitRate / 8.0 * details.Duration)))];
            }
        return found;
    }

    /// <summary>SCAN-06: every known file of an instance; none while the scan is off, as nothing would keep them true.</summary>
    public async Task<Dictionary<int, Known>> All(Guid instance, CancellationToken ct)
    {
        if (!Enabled) return [];
        var rows = await Use(db => db.MediaFiles.Where(f => f.InstanceId == instance).Select(f => new
        {
            f.FileId, f.MediaId, f.Size, f.AudioLanguages, f.SubtitleLanguages, f.SubtitleFiles, Read = f.Error == null,
            Details = f.Details!.Contains("\"extra\":true") ? f.Details : null, // few have one, and the details are most of the table
        }).ToListAsync(ct));
        return rows.ToDictionary(f => f.FileId, f => new Known(f.FileId, f.MediaId, f.Size, f.Read ? f.AudioLanguages : null, f.Read ? f.SubtitleLanguages : null,
            f.Details is null ? [] : [.. JsonSerializer.Deserialize<MediaDetails>(f.Details, Json)!.Tracks.Where(t => t is { Type: "audio", Extra: true, Language: not null }).Select(t => t.Language!).Distinct()],
            f.SubtitleFiles == "[]" ? [] : JsonSerializer.Deserialize<List<SubtitleFiles.Local>>(f.SubtitleFiles, Json)!));
    }

    /// <summary>The subtitle files found beside a known file.</summary>
    public Task PutBeside(Guid instance, int file, List<SubtitleFiles.Local> beside, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(beside, Json);
        return Use(db => db.MediaFiles.Where(f => f.InstanceId == instance && f.FileId == file).ExecuteUpdateAsync(s => s.SetProperty(f => f.SubtitleFiles, json), ct));
    }

    /// <summary>SCAN-04: a file's media info, from the table when it's still true, else from the file (and then recorded). Throws as <see cref="Ffmpeg.Details"/>.</summary>
    public async Task<MediaDetails> Details(Guid instance, VideoFile file, CancellationToken ct)
    {
        var info = new FileInfo(file.Path!);
        var row = await Use(db => db.MediaFiles.AsNoTracking().SingleOrDefaultAsync(f => f.InstanceId == instance && f.FileId == file.Id, ct));
        if (row?.Details is { } known && Same(row, info)) return JsonSerializer.Deserialize<MediaDetails>(known, Json)!;
        return await ReadFile(instance, file, info, JsonSerializer.Serialize(SubtitleFiles.For(file.Path!, SubtitleFiles.In(Path.GetDirectoryName(file.Path!)!) ?? []), Json), ct);
    }

    private static bool Same(MediaFile row, FileInfo file) => row.Path == file.FullName && row.Size == file.Length && row.ModifiedMs == Modified(file);
    internal static long Modified(FileInfo file) => new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds();

    /// <summary>Reads a file with ffprobe and records what it found, or why it couldn't be read: that isn't tried again until the file changes.</summary>
    private async Task<MediaDetails> ReadFile(Guid instance, VideoFile file, FileInfo info, string beside, CancellationToken ct)
    {
        var (size, modified) = (info.Length, Modified(info)); // from before it's read: if it changes meanwhile, it's read again
        MediaDetails? details = null;
        EncodeException? error = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try { details = await _ffmpeg.Details(file.Path!, limit.Token); }
        catch (EncodeException e) { error = e; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new EncodeException("ffprobe took too long to read the file."); } // a slow disk, not the file: not recorded
        string Languages(string type) => string.Join('/', (details?.Tracks ?? []).Where(t => t.Type == type && !(type == "audio" && t.Extra)).Select(t => t.Language ?? "und").Distinct());
        try
        {
            await Use(async db =>
            {
                if (await db.MediaFiles.FindAsync([instance, file.Id], ct) is not { } row) db.MediaFiles.Add(row = new MediaFile { InstanceId = instance, FileId = file.Id });
                (row.MediaId, row.Season, row.Path, row.Size, row.ModifiedMs, row.ScannedAt) = (file.MediaId, file.Season, info.FullName, size, modified, _clock.GetUtcNow().UtcDateTime);
                (row.Details, row.Error) = (details is null ? null : JsonSerializer.Serialize(details, Json), error?.Message);
                (row.AudioLanguages, row.SubtitleLanguages, row.SubtitleFiles) = (Languages("audio"), Languages("subtitle"), beside);
                return await db.SaveChangesAsync(ct);
            });
        }
        catch (DbUpdateException e) { _log.LogDebug(e, "Couldn't record {Path}", file.Path); } // someone opened its media info at the same moment
        return details ?? throw error!;
    }

    private async Task<T> Use<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = _scopes.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
}
