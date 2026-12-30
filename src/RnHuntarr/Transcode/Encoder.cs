using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

/// <summary>ENC-04: where originals are kept: the same path below the backup folder (BACKUP_DIR, /backup in Docker).</summary>
/// <summary>VENC-04: and where Sonarr and Radarr files are encoded to (VIDEO_DIR, /video in Docker): its tv and movies folders.</summary>
public sealed record EncodePaths(string BackupDir, string VideoDir = "")
{
    public static readonly string[] Containers = ["mp4", "mkv"];

    public string BackupFor(string source)
    {
        var full = Path.GetFullPath(source);
        return Path.Combine(BackupDir, Path.GetRelativePath(Path.GetPathRoot(full)!, full));
    }

    public string VideoRoot(ArrApp app) => Path.Combine(VideoDir, app == ArrApp.Sonarr ? "tv" : "movies");

    /// <summary>
    /// VENC-04: where a file's encoded copy goes, without its extension: the file's whole path mirrored below the app's folder
    /// (<c>/tv/Show/Season 1/x.mkv</c> → <c>/video/tv/tv/Show/Season 1/x</c>), so shows in different root folders or instances
    /// never share a copy. Null when it would land outside. VENC-18: with <paramref name="version"/> (a preset's name), that version's:
    /// <c>x - [Fast 1080p30]</c>, beside the plain copy.
    /// </summary>
    public string? VideoBase(ArrApp app, string? path, string? version = null)
    {
        if (string.IsNullOrEmpty(path) || VideoDir.Length == 0) return null;
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(VideoRoot(app));
        var target = Path.GetFullPath(Path.Combine(root, Path.ChangeExtension(Path.GetRelativePath(Path.GetPathRoot(full)!, full), null)));
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
        return version is null ? target : $"{target} - [{string.Join('_', version.Split(Path.GetInvalidFileNameChars()))}]";
    }

    /// <summary>
    /// VENC-05: the encoded copy of a file, if there is one (in any container a preset writes). A copy older than its file is
    /// of an earlier file at that path (Sonarr or Radarr upgraded it under the same name), so it doesn't count (VENC-15).
    /// </summary>
    public string? EncodedFor(ArrApp app, string? path, string? version = null) =>
        VideoBase(app, path, version) is { } b ? Current(b, path!) : null;

    /// <summary>The copy at <paramref name="copyBase"/> (a path without its extension) made from the file as it is now, if there is one.</summary>
    internal static string? Current(string copyBase, string original) =>
        Containers.Select(c => $"{copyBase}.{c}").FirstOrDefault(c => File.Exists(c) && !Stale(c, original));

    /// <summary>VENC-18: a movie copy's name without its version (<c>x - [Fast 1080p30]</c> → <c>x</c>, <c>Fast 1080p30</c>); null when it has none.
    /// A movie's own name can end like that too, so look for an original with the whole name first.</summary>
    private static (string Name, string Version)? SplitVersion(string name) =>
        name.EndsWith(']') && name.LastIndexOf(" - [", StringComparison.Ordinal) is > 0 and var at ? (name[..at], name[(at + 4)..^1]) : null;

    /// <summary>VENC-18: a movie file's current copies: the plain one (no version) first, then the versions made with Encode as, by name.</summary>
    public List<(string? Version, string Path)> Versions(string? path)
    {
        var copies = new List<(string? Version, string Path)>();
        if (VideoBase(ArrApp.Radarr, path) is not { } b) return copies;
        if (Current(b, path!) is { } plain) copies.Add((null, plain));
        var dir = Path.GetDirectoryName(b)!;
        if (!Directory.Exists(dir)) return copies;
        copies.AddRange(Directory.EnumerateFiles(dir).Where(IsCopy)
            .Select(c => (Split: SplitVersion(Path.GetFileNameWithoutExtension(c)), Path: c))
            .Where(c => c.Split?.Name == Path.GetFileName(b) && !Stale(c.Path, path!)
                && Original(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(c.Path)) is null) // else it's another movie's plain copy
            .Select(c => ((string?)c.Split!.Value.Version, c.Path)).OrderBy(c => c.Item1, StringComparer.OrdinalIgnoreCase));
        return copies;
    }

    /// <summary>Every current copy of a file.</summary>
    public List<string> Copies(ArrApp app, string path) =>
        app == ArrApp.Radarr ? [.. Versions(path).Select(v => v.Path)] : EncodedFor(app, path) is { } copy ? [copy] : [];

    private static bool IsCopy(string file) =>
        !Path.GetFileName(file).StartsWith('.') && Containers.Any(c => file.EndsWith("." + c, StringComparison.OrdinalIgnoreCase));

    /// <summary>The video file called <paramref name="name"/>, whatever its extension, in <paramref name="dir"/>.</summary>
    private static string? Original(string dir, string name) => Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir, name + ".*").FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) == name && VideoExtensions.Contains(Path.GetExtension(f)))
        : null;

    /// <summary>
    /// VENC-16: <paramref name="path"/> with the folder <paramref name="from"/> (as Sonarr or Radarr sees it) swapped for
    /// <paramref name="to"/> (as RnHuntarr sees it). Unchanged when it isn't under <paramref name="from"/> or that's empty.
    /// A Windows *arr's path (<c>D:\TV</c>) matches case-insensitively, and its backslashes become slashes.
    /// </summary>
    public static string? Map(string? path, string? from, string? to)
    {
        from = from?.Trim().TrimEnd('/', '\\');
        if (path is null || string.IsNullOrEmpty(from) || string.IsNullOrWhiteSpace(to)) return path;
        var windows = from.Contains('\\') || from.Contains(':');
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.StartsWith(from, comparison) || (path.Length > from.Length && path[from.Length] is not ('/' or '\\'))) return path;
        var rest = path[from.Length..];
        return to.Trim().TrimEnd('/') + (windows ? rest.Replace('\\', '/') : rest);
    }

    // shortcut: a file's import time is its newest of birth and modified time; an upgrade imported with an old date
    // (Sonarr's "Change File Date") and no birth time on that filesystem isn't seen. Store each copy's source size if that bites.
    private static bool Stale(string copy, string original) =>
        File.Exists(original) && File.GetLastWriteTimeUtc(copy) < Max(File.GetCreationTimeUtc(original), File.GetLastWriteTimeUtc(original));

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    /// <summary>
    /// VENC-14: encoded copies whose original is gone (Sonarr or Radarr upgraded, renamed or deleted it): no video file of the
    /// same name is left in the original's folder. A copy is never counted while the top folder its original lived in
    /// (<c>/tv</c>, <c>/movies</c>) is missing or empty: that's a mount that's down, not a library that's gone.
    /// </summary>
    public List<string> Leftovers()
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return VideoDir.Length == 0 ? [] : [.. new[] { ArrApp.Sonarr, ArrApp.Radarr }
            .Where(app => Directory.Exists(VideoRoot(app)))
            .SelectMany(app => Directory.EnumerateFiles(Path.GetFullPath(VideoRoot(app)), "*", options).Where(c => IsLeftover(app, c, stale: true)))];
    }

    /// <summary>
    /// VENC-15: after a copy is made, the copies beside it whose original is gone (an upgrade under a new name leaves the old one),
    /// with any older copy of that same file and version in another container.
    /// </summary>
    internal List<string> LeftoversBeside(ArrApp app, string copy)
    {
        copy = Path.GetFullPath(copy);
        var dir = Path.GetDirectoryName(copy)!;
        return [.. Directory.EnumerateFiles(dir).Where(c => IsLeftover(app, c, stale: false))
            .Concat(Containers.Select(c => Path.ChangeExtension(copy, c)).Where(c => c != copy && File.Exists(c))).Distinct()];
    }

    /// <summary>
    /// A copy with no video file of its name left in its original's folder; with <paramref name="stale"/>, also one older than
    /// that file. Never while the top folder its original lived in is missing or empty (a mount that's down).
    /// </summary>
    private bool IsLeftover(ArrApp app, string copy, bool stale)
    {
        if (!IsCopy(copy)) return false;
        var root = Path.GetFullPath(VideoRoot(app));
        var fsRoot = Path.GetPathRoot(root)!;
        var rel = Path.GetRelativePath(root, copy);
        var top = Path.Combine(fsRoot, rel.Split(Path.DirectorySeparatorChar)[0]);
        if (!Directory.Exists(top) || !Directory.EnumerateFileSystemEntries(top).Any()) return false; // not mounted
        var dir = Path.Combine(fsRoot, Path.GetDirectoryName(rel)!);
        var stem = Path.GetFileNameWithoutExtension(copy);
        var original = Original(dir, stem) ?? (app == ArrApp.Radarr && SplitVersion(stem) is { } v ? Original(dir, v.Name) : null); // VENC-18
        return original is null || (stale && Stale(copy, original));
    }

    /// <summary>Removes <paramref name="dir"/> and its parents while they're empty, up to (not including) the app's folder.</summary>
    public void PruneEmpty(ArrApp app, string? dir) => PruneEmpty(VideoRoot(app), dir);

    /// <summary>ENC-30: the same, up to (not including) <paramref name="root"/>.</summary>
    public static void PruneEmpty(string root, string? dir)
    {
        root = Path.GetFullPath(root);
        try
        {
            for (var d = dir is null ? null : Path.GetFullPath(dir);
                 d is not null && d.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) && Directory.Exists(d)
                 && !Directory.EnumerateFileSystemEntries(d).Any();
                 d = Path.GetDirectoryName(d))
                Directory.Delete(d);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* left for next time */ }
    }

    /// <summary>The extensions Sonarr and Radarr files have.</summary>
    public static readonly HashSet<string> VideoExtensions = new([".mkv", ".mp4", ".m4v", ".avi", ".webm", ".mov", ".ts", ".m2ts", ".wmv",
        ".mpg", ".mpeg", ".flv", ".ogm", ".divx"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// VENC-05: every encoded copy of an app, as <see cref="VideoBase"/> paths, read in one pass of its folder: for a whole library
    /// (the movie list) instead of looking up each file. VENC-18: a movie's version counts as its movie's too.
    /// </summary>
    public HashSet<string> EncodedCopies(ArrApp app)
    {
        var copies = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var root = VideoRoot(app);
        if (VideoDir.Length == 0 || !Directory.Exists(root)) return copies;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(root), "*", options))
            if (IsCopy(file))
            {
                copies.Add(Path.ChangeExtension(file, null));
                if (app == ArrApp.Radarr && SplitVersion(Path.GetFileNameWithoutExtension(file)) is { } v)
                    copies.Add(Path.Combine(Path.GetDirectoryName(file)!, v.Name));
            }
        return copies;
    }
}

/// <summary>
/// ENC-02: works through the encode queue one file at a time while encoding is on and the queue isn't paused (ENC-07).
/// Each file is encoded to a hidden temp file beside it; only once that succeeded is the original moved to the backup
/// folder (or deleted) and the temp file put in its place. When an album has nothing left queued, Lidarr rescans its folders.
/// </summary>
public sealed class Encoder(IServiceScopeFactory scopes, Ffmpeg ffmpeg, HandBrake handBrake, ArrClientFactory arr, EncodePaths paths, TimeProvider clock,
    ILogger<Encoder> log, ArrCache cache, EncodeMemory memory, Subtitles.TrackRemover remover, ContainerChanger changer, Notify.NotifyRules? notify = null, Watch.WatchSessions? sessions = null) : BackgroundService
{
    /// <summary>
    /// VENC-10: one worker and the file it's encoding: Lidarr audio, or Sonarr and Radarr video, so a long movie doesn't hold up
    /// albums. Its current file is read and changed from request threads (hold, cancel), so under <see cref="Gate"/>.
    /// </summary>
    private sealed class Lane(ArrApp[] apps, Tally tally, int index = 0, string? kind = null)
    {
        /// <summary>SUBS-08, SUBS-13: does this one of <see cref="EncodeJob.Removals"/> instead of encoding, whether or not encoding is on.</summary>
        public readonly string? Kind = kind;
        public bool Removals => Kind is not null;
        public readonly ArrApp[] Apps = apps;
        /// <summary>Shared by the lanes of one kind (ENC-15: several audio lanes).</summary>
        public readonly Tally Tally = tally;
        /// <summary>ENC-15 / VENC-17: SUBS-13: this lane runs only while its kind's setting allows at least <c>Index + 1</c> at once.</summary>
        public readonly int Index = index;
        public readonly SemaphoreSlim Wake = new(0);
        public readonly Lock Gate = new();
        /// <summary>VENC-21: it has a file to encode but not the memory or threads for it.</summary>
        public volatile bool Waiting;
        private CancellationTokenSource? _current;
        private long _jobId;
        private bool _hold;
        private double? _progress;
        private (long Ticks, double Progress)? _first; // ENC-13: the first progress reported, the ETA's starting point

        public void Start(CancellationTokenSource cts, long jobId) { lock (Gate) (_current, _jobId, _hold, _progress, _first) = (cts, jobId, false, null, null); }
        public bool Finish() { lock (Gate) { var hold = _hold; (_current, _jobId, _hold, _progress, _first) = (null, 0, false, null, null); return hold; } }
        public void Cancel() { lock (Gate) _current?.Cancel(); }
        public bool HoldIf(long jobId) { lock (Gate) { if (_jobId != jobId || _current is null) return false; _hold = true; _current.Cancel(); return true; } }
        public bool CancelIf(long jobId) { lock (Gate) { if (_jobId != jobId || _current is null) return false; _hold = false; _current.Cancel(); return true; } }
        public bool Busy { get { lock (Gate) return _current is not null; } }
        public double? Progress
        {
            get { lock (Gate) return _progress; }
            set { lock (Gate) { _progress = value; if (value is { } p) _first ??= (System.Diagnostics.Stopwatch.GetTimestamp(), p); } }
        }
        public double? ProgressOf(long jobId) { lock (Gate) return _jobId == jobId ? _progress : null; }
        public int? EtaOf(long jobId)
        {
            lock (Gate)
                return _jobId == jobId && _first is { } f && _progress is { } p ? Eta(System.Diagnostics.Stopwatch.GetElapsedTime(f.Ticks), f.Progress, p) : null;
        }
    }

    /// <summary>NOTIFY-04: since the lanes of one kind last ran dry, for encode_finished; under its own lock.</summary>
    private sealed class Tally { public int Encoded, Failed; public long Saved; }

    /// <summary>ENC-15 / VENC-17: one lane per allowed parallel encode (Settings caps audio at 14, video at 8, SUBS-13: subtitles, audio and conversions at 4 each).</summary>
    private readonly Lane[] _audio = Kind([ArrApp.Lidarr], 14);
    private readonly Lane[] _video = Kind([ArrApp.Sonarr, ArrApp.Radarr], 8);
    private static Lane[] Kind(ArrApp[] apps, int n, string? kind = null) { var tally = new Tally(); return [.. Enumerable.Range(0, n).Select(i => new Lane(apps, tally, i, kind))]; }
    private readonly Lane[] _removals = [.. EncodeJob.Removals.SelectMany(kind => Kind([ArrApp.Sonarr, ArrApp.Radarr], 4, kind))];
    private Lane[] Lanes => [.. _audio, .. _video, .. _removals];
    private readonly SemaphoreSlim _pick = new(1);
    private readonly ConcurrentDictionary<(Guid Instance, int Album), ConcurrentDictionary<string, byte>> _rescan = new();

    /// <summary>ENC-10: how far a file encoding now is, 0–1 (the audio one first); null when nothing is encoding or its length is unknown.</summary>
    public double? Progress => Lanes.Select(l => l.Progress).FirstOrDefault(p => p is not null);

    /// <summary>ENC-27: how far each file encoding now is, 0–1; null for one whose length is unknown.</summary>
    public List<double?> Running => [.. Lanes.Where(l => l.Busy).Select(l => l.Progress)];

    /// <summary>ENC-10 / VENC-10: how far this file is, when it's encoding now.</summary>
    public double? ProgressOf(long jobId) => Lanes.Select(l => l.ProgressOf(jobId)).FirstOrDefault(p => p is not null);

    /// <summary>ENC-13: seconds left for this file, when it's encoding now and has progressed far enough to tell.</summary>
    public int? EtaOf(long jobId) => Lanes.Select(l => l.EtaOf(jobId)).FirstOrDefault(e => e is not null);

    /// <summary>
    /// ENC-13: seconds left at the average rate since progress was first reported (so ffprobe/HandBrake's scan doesn't count);
    /// null until 3 s and 1 % have passed, when the rate would be noise.
    /// </summary>
    public static int? Eta(TimeSpan elapsed, double from, double now) =>
        elapsed < TimeSpan.FromSeconds(3) || now - from < 0.01 || now >= 1 ? null
            : (int)Math.Ceiling(elapsed.TotalSeconds * (1 - now) / (now - from));

    /// <summary>VENC-21/22: another file could be encoding, but there isn't enough free memory, or there are too few threads left.</summary>
    public bool LowMemory => Lanes.Any(l => l.Waiting);

    /// <summary>ENC-47: encodes wait until nobody watches; subtitles and audio are still removed, as that is only copying.</summary>
    public bool HeldForViewers(GeneralSettings s) => s.EncodingHoldWatching && sessions?.Watched(Sabnzbd.SabnzbdLimits.Linger) == true;

    public void Wake()
    {
        foreach (var lane in Lanes)
            if (lane.Wake.CurrentCount == 0) lane.Wake.Release();
    }

    /// <summary>ENC-07, SCHED-19: kept in the database, so a restart doesn't resume it.</summary>
    public async Task SetPaused(HuntarrDb db, bool paused, CancellationToken ct)
    {
        await db.GeneralSettings.ExecuteUpdateAsync(s => s.SetProperty(g => g.EncodingPaused, paused), ct);
        if (!paused) Wake();
    }

    /// <summary>
    /// Cancels every queued file and stops the one encoding now (its original is left untouched). ENC-36: or only those of
    /// <paramref name="only"/>, and then the count has the stopped ones too.
    /// </summary>
    public async Task<int> CancelAll(HuntarrDb db, CancellationToken ct, IQueryable<EncodeJob>? only = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var n = await (only ?? db.EncodeJobs).Where(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Held).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, EncodeStatus.Cancelled).SetProperty(j => j.Message, "Cancelled.").SetProperty(j => j.FinishedAt, now), ct);
        if (only is not null) // after the update, so one a lane has just claimed is stopped too
            return n + (await only.Where(j => j.Status == EncodeStatus.Running).Select(j => j.Id).ToListAsync(ct)).Count(id => Lanes.Any(l => l.CancelIf(id)));
        foreach (var lane in Lanes) lane.Cancel();
        return n;
    }

    /// <summary>ENC-41: cancels the waiting files among these. As <see cref="HoldWaiting"/>, one that has started meanwhile goes on.</summary>
    public async Task<int> CancelWaiting(HuntarrDb db, IEnumerable<long> jobIds, CancellationToken ct)
    {
        var (n, now) = (0, clock.GetUtcNow().UtcDateTime);
        foreach (var ids in jobIds.Distinct().Chunk(500))
            n += await db.EncodeJobs.Where(j => ids.Contains(j.Id) && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Held)).ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, EncodeStatus.Cancelled).SetProperty(j => j.Message, "Cancelled.").SetProperty(j => j.FinishedAt, now), ct);
        return n;
    }

    /// <summary>ENC-33: cancels one waiting file, or stops the one encoding now. False when it's neither.</summary>
    public async Task<bool> Cancel(HuntarrDb db, long jobId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // one conditional update, as a lane may be claiming it
        return await db.EncodeJobs.Where(j => j.Id == jobId && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Held)).ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, EncodeStatus.Cancelled).SetProperty(j => j.Message, "Cancelled.").SetProperty(j => j.FinishedAt, now), ct) > 0
            || Lanes.Any(l => l.CancelIf(jobId));
    }

    /// <summary>
    /// Queues the track files that aren't in the target format and quality (<see cref="ToEncode"/>). Returns how many were queued.
    /// <paramref name="newOnly"/> (ENC-06, automatic) leaves out lossy files and RnHuntarr's own encodes.
    /// </summary>
    public async Task<int> Enqueue(HuntarrDb db, Guid instanceId, IEnumerable<LidarrTrackFile> files, GeneralSettings s, CancellationToken ct, bool newOnly = false)
    {
        var todo = await ToEncode(db, instanceId, files, s, ct, newOnly);
        var now = clock.GetUtcNow().UtcDateTime;
        var jobs = todo.Select(c => c.File).Select(f => new EncodeJob
        {
            InstanceId = instanceId, ArtistId = f.ArtistId, AlbumId = f.AlbumId, TrackFileId = f.Id, SourcePath = f.Path!,
            Format = s.EncodingFormat, Quality = s.EncodingQuality, Options = EncodeFormats.Options(s), Status = EncodeStatus.Queued, CreatedAt = now,
        }).ToList();
        db.EncodeJobs.AddRange(jobs);
        await db.SaveChangesAsync(ct);
        if (jobs.Count > 0) Wake();
        return jobs.Count;
    }

    /// <summary>ENC-26: a file to encode: whether it's lossy itself, and the better original in the backup folder it would be encoded from.</summary>
    public sealed record Candidate(LidarrTrackFile File, bool Lossy, string? Backup);

    /// <summary>
    /// ENC-02 / ENC-18 / ENC-26: the files <see cref="Enqueue"/> would queue: every file not in the settings' format and quality, not
    /// already queued or skipped for them, and with no copy in the format beside it (an album of mixed formats encodes the rest). A lossy
    /// file never goes to a lossless format, unless from its backup.
    /// </summary>
    public async Task<List<Candidate>> ToEncode(HuntarrDb db, Guid instanceId, IEnumerable<LidarrTrackFile> files, GeneralSettings s,
        CancellationToken ct, bool newOnly = false)
    {
        var list = files.Where(f => f.Path is not null).ToList();
        return list.Count == 0 ? [] : (await Chooser(db, instanceId, list, s, ct, newOnly))(list);
    }

    /// <summary><see cref="ToEncode"/> for files that come in parts: reads the jobs once (all the instance's when <paramref name="list"/>, the files
    /// it will be asked about, is null), and returns what picks the files to encode. Not for several threads at once.</summary>
    internal async Task<Func<IEnumerable<LidarrTrackFile>, List<Candidate>>> Chooser(HuntarrDb db, Guid instanceId, List<LidarrTrackFile>? list, GeneralSettings s,
        CancellationToken ct, bool newOnly = false)
    {
        var format = EncodeFormats.All[s.EncodingFormat];
        var lossless = EncodeFormats.IsLossless(format.Codec);
        var query = db.EncodeJobs.AsNoTracking().Where(j => j.InstanceId == instanceId && j.App == ArrApp.Lidarr);
        if (list?.Count <= 500) // a whole library would be too many query parameters: read all its jobs instead
        {
            var ids = list.Select(f => f.Id).ToList();
            var filePaths = list.Select(f => f.Path!).ToList();
            query = query.Where(j => ids.Contains(j.TrackFileId) || filePaths.Contains(j.OutputPath!) || filePaths.Contains(j.SourcePath));
        }
        var jobs = await query.Where(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held
                || j.Status == EncodeStatus.Done || (j.Status == EncodeStatus.Skipped && j.Format == s.EncodingFormat && j.Quality == s.EncodingQuality))
            .Select(j => new EncodeJob { Id = j.Id, Status = j.Status, TrackFileId = j.TrackFileId, SourcePath = j.SourcePath, OutputPath = j.OutputPath,
                BackupPath = j.BackupPath, Format = j.Format, Quality = j.Quality, SizeAfter = j.SizeAfter, Message = j.Message }).ToListAsync(ct);
        var active = jobs.Where(j => j.Status is EncodeStatus.Queued or EncodeStatus.Running or EncodeStatus.Held).Select(j => j.TrackFileId).ToHashSet();
        // Before ENC-26 lossy files were skipped for a lossy format too: those skips don't count.
        var skipped = jobs.Where(j => j.Status == EncodeStatus.Skipped && (lossless || j.Message?.StartsWith(LossySource, StringComparison.Ordinal) != true))
            .Select(j => j.SourcePath).ToHashSet();
        var done = jobs.Where(j => j.Status == EncodeStatus.Done && j.OutputPath is not null).GroupBy(j => j.OutputPath!)
            .ToDictionary(g => g.Key, g => g.MaxBy(j => j.Id)!);
        return Choose;

        List<Candidate> Choose(IEnumerable<LidarrTrackFile> files)
        {
            var todo = new List<Candidate>();
            var disk = new Folders(); // an artist's folders are only its own, so there's nothing to keep for the next part
            foreach (var f in files.Where(f => f.Path is not null))
                if (Judge(f, disk) is { } c) todo.Add(c);
            return todo;
        }

        Candidate? Judge(LidarrTrackFile f, Folders disk)
        {
            var path = f.Path!;
            if (active.Contains(f.Id) || skipped.Contains(path)) return null;
            var name = f.Quality?.Quality?.Name;
            var earlier = done.GetValueOrDefault(path);
            if (earlier is null ? EncodeFormats.Matches(path, name, s.EncodingFormat, s.EncodingQuality)
                : earlier.Format == s.EncodingFormat && (lossless || earlier.Quality == s.EncodingQuality)) return null;
            var lossy = EncodeFormats.IsLossyFile(path, name);
            if ((newOnly && (lossy || earlier is not null)) || HasCopy(path, format, disk.Exists)) return null;
            var backup = Original(path, lossy, earlier, disk.Exists);
            return !lossy || !lossless || backup is not null ? new(f, lossy, backup) : null;
        }
    }

    /// <summary>ENC-18: which files exist, from one listing per folder instead of a look at the disk per file (slow on a network drive).</summary>
    private sealed class Folders
    {
        private readonly Dictionary<string, HashSet<string>> _files = [];

        public bool Exists(string path)
        {
            if (Path.GetDirectoryName(path) is not { Length: > 0 } dir) return false;
            if (!_files.TryGetValue(dir, out var names))
            {
                names = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                try { names.UnionWith(Directory.EnumerateFiles(dir).Select(f => Path.GetFileName(f)!)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // no such folder, or no access: no files, as File.Exists says
                _files[dir] = names;
            }
            return names.Contains(Path.GetFileName(path));
        }
    }

    private const string LossySource = "Lossy source";
    /// <summary>ENC-26: the note on a file encoded from its backup instead of the library's copy.</summary>
    public const string FromBackup = "Re-encoded from the backup.";

    /// <summary>
    /// ENC-26: the better original of a library file in the backup folder: the one its last encode (<paramref name="earlier"/>) was made
    /// from, or a lossless file of the same name; null when there is none. An earlier encode since replaced in the library (its size
    /// changed) only counts when its backup is lossless or bigger, so a better download isn't swapped for an old original.
    /// </summary>
    private string? Original(string source, bool lossy, EncodeJob? earlier, Func<string, bool>? exists = null)
    {
        static bool Lossless(string path) => Path.GetExtension(path) is var ext && EncodeFormats.LosslessExtensions.Contains(ext)
            && !ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase); // may be AAC
        if (earlier?.BackupPath is { } b && File.Exists(b) && ((lossy && Lossless(b))
            || (new FileInfo(source) is { Exists: true } now && (now.Length == earlier.SizeAfter || new FileInfo(b).Length > now.Length))))
            return b;
        return !lossy ? null : EncodeFormats.LosslessExtensions.Select(e => Path.ChangeExtension(paths.BackupFor(source), e))
            .FirstOrDefault(p => Lossless(p) && (exists ?? File.Exists)(p));
    }

    /// <summary>ENC-18: a file in the target format sits beside this one already (same name, the format's extension).</summary>
    private static bool HasCopy(string source, EncodeFormat format, Func<string, bool>? exists = null) =>
        Path.ChangeExtension(source, format.Extension) is var output && output != source && (exists ?? File.Exists)(output);

    /// <summary>
    /// VENC-02: queues Sonarr episode files or Radarr movie files to encode with <paramref name="preset"/>, skipping files already
    /// in the queue and files already encoded. Returns how many were queued.
    /// </summary>
    public async Task<int> EnqueueVideo(HuntarrDb db, Guid instanceId, ArrApp app, IEnumerable<VideoFile> files, HandBrakePreset preset,
        string? options, CancellationToken ct, bool version = false)
    {
        var list = files.Where(f => !string.IsNullOrEmpty(f.Path)).ToList();
        var ids = list.Select(f => f.Id).ToList();
        // Files in the queue, and files this preset already made bigger (VENC-11: it would only do so again).
        // VENC-18: a file's plain copy and its versions queue apart, each once.
        var active = (await db.EncodeJobs.AsNoTracking()
            .Where(j => j.InstanceId == instanceId && ids.Contains(j.TrackFileId)
                && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held
                    || (!version && j.Status == EncodeStatus.Skipped && j.Quality == preset.Name)))
            .Select(j => new { j.TrackFileId, j.OutputPath }).ToListAsync(ct))
            .Select(j => (j.TrackFileId, Path.ChangeExtension(j.OutputPath, null))).ToHashSet();
        var now = clock.GetUtcNow().UtcDateTime;
        var jobs = list.Select(f => (File: f, Base: paths.VideoBase(app, f.Path, version ? preset.Name : null)))
            .Where(f => f.Base is not null && !active.Contains((f.File.Id, f.Base)) && EncodePaths.Current(f.Base, f.File.Path!) is null)
            .Select(f => new EncodeJob
            {
                InstanceId = instanceId, App = app, ArtistId = f.File.MediaId, AlbumId = f.File.Season, TrackFileId = f.File.Id,
                SourcePath = f.File.Path!, OutputPath = $"{f.Base}.{preset.Container}", Format = preset.Container, Quality = preset.Name, Options = options,
                Status = EncodeStatus.Queued, CreatedAt = now,
            }).ToList();
        db.EncodeJobs.AddRange(jobs);
        await db.SaveChangesAsync(ct);
        if (jobs.Count > 0) Wake();
        return jobs.Count;
    }

    /// <summary>SUBS-08: queues files to remove the non-English <paramref name="kind"/> from (<see cref="EncodeJob.Removals"/>), or (VENC-24) to convert to the container that is all of <paramref name="keep"/>, but for those already in the queue. Returns how many were queued.</summary>
    public async Task<int> EnqueueRemovals(HuntarrDb db, Guid instanceId, ArrApp app, string kind, List<string> keep, IEnumerable<VideoFile> files, CancellationToken ct)
    {
        var active = (await db.EncodeJobs.Where(j => j.InstanceId == instanceId && j.Format == kind
                && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held))
            .Select(j => j.TrackFileId).ToListAsync(ct)).ToHashSet();
        var now = clock.GetUtcNow().UtcDateTime;
        var jobs = files.Where(f => !string.IsNullOrEmpty(f.Path) && active.Add(f.Id)).Select(f => new EncodeJob
        {
            InstanceId = instanceId, App = app, ArtistId = f.MediaId, AlbumId = f.Season, TrackFileId = f.Id, SourcePath = f.Path!,
            OutputPath = kind == EncodeJob.Container ? Path.ChangeExtension(f.Path, keep[0]) : null, Format = kind, Quality = string.Join(',', keep), Status = EncodeStatus.Queued, CreatedAt = now, // what was asked for, whatever the setting says by then
        }).ToList();
        db.EncodeJobs.AddRange(jobs);
        await db.SaveChangesAsync(ct);
        if (jobs.Count > 0) Wake();
        return jobs.Count;
    }

    private readonly SemaphoreSlim _retry = new(1); // two clicks don't queue a file twice

    /// <summary>
    /// ENC-31: queues failed jobs again (those of <paramref name="jobIds"/>, or every one when that is null) each as a new job in place of the failed one, so it goes last.
    /// Left out: files queued again already or done since, and (counted in Off) encodes of an app whose encoding is off.
    /// </summary>
    public async Task<(int Queued, int Off)> Retry(HuntarrDb db, IReadOnlySet<long>? jobIds, CancellationToken ct)
    {
        await _retry.WaitAsync(ct);
        try
        {
            var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var failed = db.EncodeJobs.Where(j => j.Status == EncodeStatus.Failed);
            // the newest job for each file that waits, runs or went well
            var others = (await db.EncodeJobs.AsNoTracking()
                    .Where(j => (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held || j.Status == EncodeStatus.Done || j.Status == EncodeStatus.Skipped)
                        && failed.Select(f => f.TrackFileId).Contains(j.TrackFileId))
                    .Select(j => new EncodeJob { Id = j.Id, InstanceId = j.InstanceId, App = j.App, TrackFileId = j.TrackFileId, Format = j.Format, OutputPath = j.OutputPath, Status = j.Status })
                    .ToListAsync(ct))
                .ToLookup(Target);
            var (queued, off, now) = (new List<EncodeJob>(), 0, clock.GetUtcNow().UtcDateTime);
            foreach (var tries in (await failed.ToListAsync(ct)).GroupBy(Target).Where(g => jobIds is null || g.Any(j => jobIds.Contains(j.Id))).OrderBy(g => g.Max(j => j.Id)))
            {
                var last = tries.MaxBy(j => j.Id)!;
                if (others[tries.Key].Any(o => o.Id > last.Id || o.Status is EncodeStatus.Queued or EncodeStatus.Running or EncodeStatus.Held)) continue;
                var removal = EncodeJob.Removals.Contains(last.Format);
                if (!removal && !(last.App switch { ArrApp.Lidarr => s.EncodingEnabled, ArrApp.Sonarr => s.VideoEncodingSonarr, _ => s.VideoEncodingRadarr }))
                {
                    off++;
                    continue;
                }
                queued.Add(new()
                {
                    InstanceId = last.InstanceId, App = last.App, ArtistId = last.ArtistId, AlbumId = last.AlbumId, TrackFileId = last.TrackFileId, SourcePath = last.SourcePath,
                    OutputPath = last.OutputPath, Format = last.Format, Quality = last.Quality, Options = removal ? null : last.Options, // a removal's is the command it ran
                    Status = EncodeStatus.Queued, CreatedAt = now,
                });
                db.EncodeJobs.RemoveRange(tries);
            }
            db.EncodeJobs.AddRange(queued);
            await db.SaveChangesAsync(ct);
            if (queued.Count > 0) Wake();
            return (queued.Count, off);
        }
        finally { _retry.Release(); }

        // what a job does to which file: a removal, or an encode (VENC-18: each version of a video apart)
        static (Guid, ArrApp, int, string?) Target(EncodeJob j) => (j.InstanceId, j.App, j.TrackFileId,
            EncodeJob.Removals.Contains(j.Format) ? j.Format : j.App == ArrApp.Lidarr ? null : Path.ChangeExtension(j.OutputPath, null));
    }

    /// <summary>VENC-07: holds a queued file, or stops the one encoding now and holds it (to start again from scratch). False when it can't be held.</summary>
    public async Task<bool> Hold(HuntarrDb db, EncodeJob job, CancellationToken ct)
    {
        if (job.Status == EncodeStatus.Queued)
        {
            job.Status = EncodeStatus.Held;
            await db.SaveChangesAsync(ct);
            return true;
        }
        return job.Status == EncodeStatus.Running && Lanes.Any(l => l.HoldIf(job.Id));
    }

    /// <summary>VENC-07: puts a held file back in the queue, where it was.</summary>
    public async Task<bool> Release(HuntarrDb db, EncodeJob job, CancellationToken ct)
    {
        if (job.Status != EncodeStatus.Held) return false;
        job.Status = EncodeStatus.Queued;
        await db.SaveChangesAsync(ct);
        Wake();
        return true;
    }

    /// <summary>ENC-40: holds the waiting files among these. One that has started meanwhile goes on: its progress would be lost.</summary>
    public static async Task<int> HoldWaiting(HuntarrDb db, IEnumerable<long> jobIds, CancellationToken ct)
    {
        var n = 0;
        foreach (var ids in jobIds.Distinct().Chunk(500)) // conditional, as a lane may be claiming one
            n += await db.EncodeJobs.Where(j => ids.Contains(j.Id) && j.Status == EncodeStatus.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, EncodeStatus.Held), ct);
        return n;
    }

    /// <summary>ENC-40: puts the held files among these back in the queue, where they were.</summary>
    public async Task<int> ReleaseHeld(HuntarrDb db, IEnumerable<long> jobIds, CancellationToken ct)
    {
        var n = 0;
        foreach (var ids in jobIds.Distinct().Chunk(500))
            n += await db.EncodeJobs.Where(j => ids.Contains(j.Id) && j.Status == EncodeStatus.Held)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, EncodeStatus.Queued), ct);
        if (n > 0) Wake();
        return n;
    }

    /// <summary>
    /// VENC-08: moves waiting (queued or held) files to <paramref name="index"/> among the other waiting files, 0 first, in the order they
    /// had (ENC-40). The waiting files swap their existing sort keys, so files queued later still go last. Returns how many were waiting.
    /// </summary>
    public static async Task<int> Move(HuntarrDb db, IEnumerable<long> jobIds, int index, CancellationToken ct)
    {
        var waiting = await db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Held)
            .OrderBy(j => j.Position ?? j.Id).ThenBy(j => j.Id).ToListAsync(ct);
        var ids = jobIds.ToHashSet();
        var moved = waiting.Where(j => ids.Contains(j.Id)).ToList();
        if (moved.Count == 0) return 0;
        var keys = waiting.Select(j => j.Position ?? j.Id).ToList();
        waiting.RemoveAll(j => ids.Contains(j.Id));
        waiting.InsertRange(Math.Clamp(index, 0, waiting.Count), moved);
        for (var i = 0; i < waiting.Count; i++) waiting[i].Position = keys[i];
        await db.SaveChangesAsync(ct);
        return moved.Count;
    }

    /// <summary>ENC-05: puts the original back in place of the encoded file, then has Lidarr rescan. Returns an error, or null.</summary>
    public async Task<string?> Restore(HuntarrDb db, EncodeJob job, CancellationToken ct, bool rescan = true)
    {
        if (job.Status != EncodeStatus.Done || job.BackupPath is null) return "This file has no backup to restore.";
        if (job.Format == EncodeJob.Container) return await changer.Restore(db, job, ct); // VENC-25
        if (EncodeJob.Removals.Contains(job.Format)) return await remover.Restore(db, job, ct); // SUBS-20
        if (!File.Exists(job.BackupPath)) return $"The backup is gone: {job.BackupPath}.";
        if (await db.EncodeJobs.AnyAsync(j => j.InstanceId == job.InstanceId && j.AlbumId == job.AlbumId && j.Status == EncodeStatus.Running, ct)) // it may be reading the backup
            return "This album is being encoded. Try again when that's done.";
        // ENC-26: a re-encode's source is the earlier encode, so the original's name is the backup's; every encode made from it goes.
        var original = Path.Combine(Path.GetDirectoryName(job.SourcePath)!, Path.GetFileName(job.BackupPath));
        var encodes = await db.EncodeJobs.Where(j => j.InstanceId == job.InstanceId && j.Status == EncodeStatus.Done && j.BackupPath == job.BackupPath).ToListAsync(ct);
        try
        {
            // Original back first: if that fails, the encoded file is still there.
            File.Move(job.BackupPath, original, overwrite: true);
            foreach (var output in encodes.Select(j => j.OutputPath).OfType<string>().Where(o => o != original && File.Exists(o))) File.Delete(output);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Can't restore {Path.GetFileName(original)}: {e.Message} Is the music folder mounted read-write?";
        }
        foreach (var j in encodes) (j.Status, j.Message) = (EncodeStatus.Restored, "Original restored.");
        await db.SaveChangesAsync(ct);
        if (rescan) await Rescan(db, job.InstanceId, job.AlbumId, [Path.GetDirectoryName(job.SourcePath)!], ct);
        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        log.LogInformation("Encoding goes by {Limits}", memory.Describe()); // VENC-22
        VideoFolders();
        while (true)
            try
            {
                using var scope = scopes.CreateScope();
                // A file being encoded when RnHuntarr stopped starts again (its original was never touched).
                await scope.ServiceProvider.GetRequiredService<HuntarrDb>().EncodeJobs.Where(j => j.Status == EncodeStatus.Running)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, EncodeStatus.Queued), ct);
                break;
            }
            catch (Exception e) when (!ct.IsCancellationRequested) // DB-14: thrown on, it would stop RnHuntarr
            {
                log.LogError(e, "The encoder couldn't start; trying again shortly");
                await Task.Delay(TimeSpan.FromSeconds(10), clock, ct);
            }
        await Task.WhenAll(Lanes.Select(lane => Task.Run(() => Work(lane, ct), ct)));
    }

    private async Task Work(Lane lane, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await RunNext(lane, ct)) await lane.Wake.WaitAsync(TimeSpan.FromSeconds(30), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogError(e, "The encoder failed; trying again shortly");
                try { await Task.Delay(TimeSpan.FromSeconds(10), clock, ct); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>Encodes the lane's next queued file; false when there was nothing to do.</summary>
    private async Task<bool> RunNext(Lane lane, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        GeneralSettings settings;
        await _pick.WaitAsync(ct); // all lanes look at once, at the start and every 30 s: in turn they share a database connection
        try { settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct); }
        finally { _pick.Release(); }
        var allowed = lane.Kind switch
        {
            EncodeJob.Subtitles => settings.RemovalSubtitlesParallel,
            EncodeJob.Audio => settings.RemovalAudioParallel,
            EncodeJob.Container => settings.ContainerParallel,
            _ => lane.Apps.Contains(ArrApp.Lidarr) ? settings.EncodingParallel : settings.VideoParallel,
        };
        if (lane.Index >= allowed) // ENC-15 / VENC-17 / SUBS-13: a spare lane
        {
            lane.Waiting = false;
            return false;
        }
        List<ArrApp> apps = [.. new[] { (ArrApp.Lidarr, settings.EncodingEnabled), (ArrApp.Sonarr, settings.VideoEncodingSonarr),
            (ArrApp.Radarr, settings.VideoEncodingRadarr) }.Where(a => (a.Item2 || lane.Removals) && lane.Apps.Contains(a.Item1)).Select(a => a.Item1)];
        var video = !lane.Apps.Contains(ArrApp.Lidarr);
        var held = !lane.Removals && HeldForViewers(settings);
        var kind = lane.Kind;
        EncodeJob? job;
        var (entered, claimed) = (false, false);
        // VENC-21: one lane at a time picks a file, so a lane is only short of memory for a file no other lane is taking.
        await _pick.WaitAsync(ct);
        try
        {
            job = apps.Count > 0 && !held
                ? await db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued && apps.Contains(j.App) && (kind == null ? !EncodeJob.Removals.Contains(j.Format) : j.Format == kind)
                        && !db.GeneralSettings.Any(g => g.EncodingPaused)
                        // SUBS-13: a file can wait for both its subtitles and its audio to go: never at once, as each rewrites it
                        && !(lane.Removals && db.EncodeJobs.Any(r => r.Status == EncodeStatus.Running && EncodeJob.Removals.Contains(r.Format) && r.SourcePath == j.SourcePath))
                        // and in the order they were queued, though each kind has its own lanes: a conversion first may be what makes the other possible
                        && !(lane.Removals && db.EncodeJobs.Any(r => r.Status == EncodeStatus.Queued && EncodeJob.Removals.Contains(r.Format) && r.SourcePath == j.SourcePath
                            && ((r.Position ?? r.Id) < (j.Position ?? j.Id) || (r.Position ?? r.Id) == (j.Position ?? j.Id) && r.Id < j.Id)))
                        // VENC-25: its file gets another name, which an encode reading it wouldn't find again
                        && !(j.Format == EncodeJob.Container && db.EncodeJobs.Any(r => r.Status == EncodeStatus.Running && r.SourcePath == j.SourcePath))
                        // SUBS-21: encoded once they are gone, so that the copy is without them too
                        && !(!lane.Removals && video && db.EncodeJobs.Any(r => (r.Status == EncodeStatus.Running || r.Status == EncodeStatus.Queued) && EncodeJob.Removals.Contains(r.Format) && r.SourcePath == j.SourcePath)))
                    .OrderBy(j => j.Position ?? j.Id).ThenBy(j => j.Id).FirstOrDefaultAsync(ct)
                : null;
            if (job is not null)
            {
                settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct); // they may have changed before this file was queued: whether its original is kept goes by them
                if (!lane.Removals && !(entered = memory.Enter(lane.Index, job.SourcePath, video ? job.Quality : null))) // looked at again in 30 s, or when an encode finishes
                {
                    if (!LowMemory) log.LogInformation("Not enough free memory or threads to encode another file now, so the next one waits: {Free}", memory.Describe());
                    lane.Waiting = true;
                    return false;
                }
                // ENC-15: claimed in one statement, so two lanes never take the same file; lost it → look again.
                claimed = await db.EncodeJobs.Where(j => j.Id == job.Id && j.Status == EncodeStatus.Queued)
                    .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, EncodeStatus.Running), ct) > 0;
                if (!claimed) return true;
            }
            lane.Waiting = false;
        }
        finally
        {
            if (entered && !claimed) memory.Leave(lane.Index, video);
            _pick.Release();
        }
        if (job is null)
        {
            if (lane.Apps.Contains(ArrApp.Lidarr)) await FlushRescans(db, ct);
            if (lane.Removals) return false;
            // The kind's last lane to run dry reports for all of them: nothing of its apps is queued or running.
            if (await db.EncodeJobs.AnyAsync(j => (j.Status == EncodeStatus.Running || held && j.Status == EncodeStatus.Queued) && lane.Apps.Contains(j.App) && !EncodeJob.Removals.Contains(j.Format), ct)) return false;
            int encoded, failed;
            long saved;
            lock (lane.Tally)
            {
                (encoded, failed, saved) = (lane.Tally.Encoded, lane.Tally.Failed, lane.Tally.Saved);
                (lane.Tally.Encoded, lane.Tally.Failed, lane.Tally.Saved) = (0, 0, 0);
            }
            if (encoded > 0) notify?.EncodeFinished(encoded, failed, saved);
            return false;
        }

        try
        {
            await Run(lane, db, job, settings, ct);
            return true;
        }
        finally
        {
            if (entered) memory.Leave(lane.Index, video);
            if (lane.Removals) Wake(); // another kind of job may have waited for this file
            foreach (var other in Lanes)
                if (other.Waiting && other.Wake.CurrentCount == 0) other.Wake.Release();
        }
    }

    /// <summary>Encodes the file the lane claimed.</summary>
    private async Task Run(Lane lane, HuntarrDb db, EncodeJob job, GeneralSettings settings, CancellationToken ct)
    {
        job.Status = EncodeStatus.Running;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lane.Start(cts, job.Id);
        var held = false;
        try
        {
            if (job.Format == EncodeJob.Container) await changer.Convert(db, job, settings, p => lane.Progress = p, cts.Token);
            else if (lane.Removals) await remover.Remove(db, job, settings, p => lane.Progress = p, cts.Token);
            else if (job.App == ArrApp.Lidarr) await Process(db, job, settings, p => lane.Progress = p, cts.Token);
            else await ProcessVideo(job, settings, p => lane.Progress = p, cts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.Status = EncodeStatus.Queued; // shutting down: encode it again next start
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (OperationCanceledException)
        {
            held = lane.Finish(); // VENC-07: held: back in the queue
            (job.Status, job.Message) = held ? (EncodeStatus.Held, null) : (EncodeStatus.Cancelled, "Cancelled.");
        }
        catch (EncodeException e)
        {
            (job.Status, job.Message) = (EncodeStatus.Failed, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (job.Status, job.Message) = (EncodeStatus.Failed, job.App == ArrApp.Lidarr
                ? $"{e.Message} Are the music and backup folders mounted read-write?" : $"{e.Message} Is the video folder mounted read-write?");
        }
        finally
        {
            if (!held) lane.Finish();
        }
        if (job.Status != EncodeStatus.Held) job.FinishedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(CancellationToken.None);
        if (lane.Removals) return; // it logs its own, and the encode notifications aren't about it
        if (job.Status == EncodeStatus.Failed)
        {
            log.LogWarning("Encoding {Path} failed: {Message}", job.SourcePath, job.Message);
            notify?.EncodeFailed(job.SourcePath, job.Message); // NOTIFY-04
            lock (lane.Tally) lane.Tally.Failed++;
        }
        if (job.Status == EncodeStatus.Done)
            lock (lane.Tally)
            {
                lane.Tally.Encoded++;
                lane.Tally.Saved += Math.Max(0, (job.SizeBefore ?? 0) - (job.SizeAfter ?? job.SizeBefore ?? 0));
            }
        if (job.Status == EncodeStatus.Done && job.App == ArrApp.Lidarr)
        {
            log.LogInformation("Encoded {Path} to {Output}", job.SourcePath, job.OutputPath);
            _rescan.GetOrAdd((job.InstanceId, job.AlbumId), _ => new())[Path.GetDirectoryName(job.OutputPath)!] = 0;
        }
        if (lane.Apps.Contains(ArrApp.Lidarr)) await FlushRescans(db, ct);
    }

    /// <summary>ENC-03: one file. Sets the job's outcome; throws <see cref="EncodeException"/> for a failure.</summary>
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getuid")] private static extern uint GetUid();
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getgid")] private static extern uint GetGid();
    private static EncodeException NotWritable(string dir, string owner) => new($"RnHuntarr{Uid()} can't write to {dir}. " +
        $"Set PUID/PGID to {owner} (on Unraid usually 99/100) or let that user write to it.");

    /// <summary>ENC-04: creates the backup folder, each new level with the original's folder mode (not the entrypoint's umask 077),
    /// and checks RnHuntarr can write there.</summary>
    private static void MakeFolder(string dir, string like, string owner = "the backup folder's owner")
    {
        try
        {
            var missing = new Stack<string>();
            for (var d = dir; !Directory.Exists(d); d = Path.GetDirectoryName(d)!) missing.Push(d);
            foreach (var d in missing)
            {
                Directory.CreateDirectory(d);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(d, File.GetUnixFileMode(like));
            }
            var probe = Path.Combine(dir, ".rnh-write-test");
            lock (Probe) // several encodes may start in one folder: one would delete the other's file
            {
                File.Create(probe).Dispose();
                File.Delete(probe);
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw NotWritable(dir, owner);
        }
    }

    internal static readonly Lock Probe = new();

    private static string Uid() => OperatingSystem.IsWindows() ? "" : $" (uid {GetUid()}, gid {GetGid()})";

    private async Task Process(HuntarrDb db, EncodeJob job, GeneralSettings settings, Action<double?> progress, CancellationToken ct)
    {
        var format = EncodeFormats.All[job.Format];
        var quality = format.Qualities[job.Quality];
        var source = job.SourcePath;
        if (!File.Exists(source))
            throw new EncodeException($"RnHuntarr can't find {source}. Mount your music folder read-write at the same path Lidarr uses.");
        var codec = await ffmpeg.Codec(source, ct);
        var lossy = !EncodeFormats.IsLossless(codec);
        // ENC-26: a better original in the backup folder is what gets encoded; it stays there
        var original = Original(source, lossy, await db.EncodeJobs.AsNoTracking()
            .Where(j => j.InstanceId == job.InstanceId && j.App == ArrApp.Lidarr && j.Status == EncodeStatus.Done && j.OutputPath == source)
            .OrderByDescending(j => j.Id).FirstOrDefaultAsync(ct));
        var input = original ?? source;
        if (EncodeFormats.IsLossless(format.Codec) && (codec == format.Codec || (lossy && original is null)))
        {
            (job.Status, job.Message) = (EncodeStatus.Skipped, codec == format.Codec ? $"Already {format.Label}." : $"{LossySource} ({codec}): not re-encoded.");
            return;
        }
        var output = Path.ChangeExtension(source, format.Extension);
        if (HasCopy(source, format))
        {
            (job.Status, job.Message) = (EncodeStatus.Skipped, $"{Path.GetFileName(output)} already exists: not re-encoded.");
            return;
        }
        if (job.Options is not null && await ffmpeg.AudioShape(input, ct) is var shape)
            job.Options = EncodeFormats.Fit(job.Options, shape.Rate, shape.Channels); // ENC-25
        var backup = original;
        var kept = original is not null; // ENC-21: a backup already there (an earlier encode) is kept, and the library copy is replaced
        if (backup is null && settings.EncodingBackup)
        {
            backup = paths.BackupFor(source);
            kept = File.Exists(backup);
            if (!kept) MakeFolder(Path.GetDirectoryName(backup)!, Path.GetDirectoryName(source)!); // fails early, before encoding
        }

        var temp = EncodeFormats.TempFor(source, format);
        try
        {
            try
            {
                File.Create(temp).Dispose(); // ENC-03: ffmpeg's "Permission denied" doesn't say whose; ffmpeg -y overwrites this
            }
            catch (UnauthorizedAccessException)
            {
                throw NotWritable(Path.GetDirectoryName(source)!, "the music folder's owner");
            }
            job.SizeBefore = new FileInfo(source).Length;
            var duration = await ffmpeg.Duration(input, ct);
            progress(duration is null ? null : 0);
            await ffmpeg.Encode(EncodeFormats.FfmpegArgs(input, temp, format, quality, job.Options),
                duration is { } d ? t => progress(Math.Clamp(t / d, 0, 1)) : null, ct);
            var size = File.Exists(temp) ? new FileInfo(temp).Length : 0;
            if (size == 0) throw new EncodeException("ffmpeg wrote no audio.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(source)); // not the entrypoint's umask 077
            ct.ThrowIfCancellationRequested(); // the last point to stop: from here on the original moves

            var move = backup is not null && !kept;
            if (move) File.Move(source, backup!);
            try
            {
                File.Move(temp, output, overwrite: true);
            }
            catch when (move)
            {
                File.Move(backup!, source, overwrite: true); // put the original back
                throw;
            }
            if (!move && output != source) File.Delete(source);
            (job.Status, job.OutputPath, job.BackupPath, job.SizeAfter, job.Message) = (EncodeStatus.Done, output, backup, size, original is not null ? FromBackup : kept ? "Kept the existing backup." : null);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// VENC-02: one Sonarr or Radarr file. HandBrake writes a hidden temp file in the output folder, renamed into place once done;
    /// the original is only read. Throws <see cref="EncodeException"/> for a failure.
    /// </summary>
    private async Task ProcessVideo(EncodeJob job, GeneralSettings settings, Action<double?> progress, CancellationToken ct)
    {
        var source = job.SourcePath;
        if (!File.Exists(source)) throw new EncodeException($"RnHuntarr can't find {source}. {VideoEndpoints.NotFound(job.App)}");
        var output = job.OutputPath ?? throw new EncodeException("This file has no output path.");
        // A current copy in any container (the preset may have changed since): one copy per file, and one of each version (VENC-18).
        var copyBase = Path.ChangeExtension(output, null);
        if (EncodePaths.Current(copyBase, source) is { } existing)
            throw new EncodeException($"{Path.GetFileName(existing)} is already encoded. Delete the encoded file to encode it again.");
        var dir = Path.GetDirectoryName(output)!;
        MakeFolder(dir, Directory.Exists(paths.VideoDir) ? paths.VideoDir : Path.GetDirectoryName(source)!, "the video folder's owner");
        var need = new FileInfo(source).Length; // an encode is rarely bigger than its source
        if (FreeSpace(dir) is { } free && free < need)
            throw new EncodeException($"Not enough free space in {paths.VideoDir}: about {need / 1048576} MB needed, {free / 1048576} MB free.");
        var temp = Path.Combine(dir, $".{Path.GetFileNameWithoutExtension(output)}.rnh-encoding{Path.GetExtension(output)}");
        try
        {
            job.SizeBefore = new FileInfo(source).Length;
            progress(0);
            // VENC-11: no point keeping a copy bigger than the original. VENC-18: but a version is for a device that can't play the original.
            var limit = settings.VideoKeepSmaller && copyBase == paths.VideoBase(job.App, source) ? need : long.MaxValue;
            job.Options = HandBrake.WithGpuDecode(job.Options, await handBrake.DecodesOnGpu(job.Quality, ct)); // VENC-19
            double? tooBigAt;
            try { tooBigAt = await EncodeVideo(job, temp, limit, progress, ct); }
            catch (EncodeException e) when (job.Options?.Contains(HandBrake.GpuDecode) == true)
            {
                log.LogWarning("Encoding {Path} failed with GPU decoding, so it is tried again without: {Message}", source, e.Message);
                job.Options = HandBrake.WithGpuDecode(job.Options, false);
                progress(0);
                tooBigAt = await EncodeVideo(job, temp, limit, progress, ct);
            }
            if (tooBigAt is { } at) // VENC-20
            {
                (job.Status, job.SizeAfter, job.Message) = (EncodeStatus.Skipped, null, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"Stopped at {Math.Floor(at * 100)}%: the encoded file was already no smaller than the original ({need / 1048576} MB), so it was discarded."));
                return;
            }
            var size = new FileInfo(temp).Length;
            if (size >= limit)
            {
                (job.Status, job.SizeAfter, job.Message) = (EncodeStatus.Skipped, size,
                    $"The encoded file was no smaller than the original ({size / 1048576} MB vs {need / 1048576} MB), so it was discarded.");
                return;
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(source)); // not the entrypoint's umask 077
            ct.ThrowIfCancellationRequested();
            var old = paths.LeftoversBeside(job.App, output);
            File.Move(temp, output, overwrite: true); // over an older copy of an earlier file at this path (VENC-15)
            (job.Status, job.SizeAfter, job.Message) = (EncodeStatus.Done, size, null);
            foreach (var copy in old)
                try { File.Delete(copy); log.LogInformation("Deleted {Copy}: its original was replaced", copy); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("Can't delete {Copy}: {Error}", copy, e.Message); }
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// Runs HandBrake for <paramref name="job"/>. VENC-20: stops it once the file has grown to <paramref name="limit"/> bytes, as it can
    /// only get bigger, and returns how far it was; null when it ran to the end.
    /// </summary>
    private async Task<double?> EncodeVideo(EncodeJob job, string temp, long limit, Action<double?> progress, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        double? tooBigAt = null;
        try
        {
            await handBrake.Encode(HandBrake.Args(job.SourcePath, temp, job.Quality, job.Format, job.Options), p =>
            {
                if (stop.IsCancellationRequested) return;
                progress(p);
                if (limit == long.MaxValue || new FileInfo(temp) is not { Exists: true } file || file.Length < limit) return;
                tooBigAt = p;
                stop.Cancel();
            }, stop.Token);
        }
        catch (OperationCanceledException) when (tooBigAt is not null && !ct.IsCancellationRequested)
        {
            return tooBigAt;
        }
        if (!File.Exists(temp) || new FileInfo(temp).Length == 0) throw new EncodeException("HandBrake wrote no video.");
        return null; // it may have finished just as it was told to stop: the caller looks at the size
    }

    /// <summary>The free space on the disk holding <paramref name="dir"/>; null when it can't be read.</summary>
    internal static long? FreeSpace(string dir)
    {
        try { return new DriveInfo(dir).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// VENC-04: the video folder's tv and movies folders, made at start with the video folder's own mode, when it's mounted.
    /// Temp files left by an encode that was cut off (RnHuntarr stopped mid-file) are removed: nothing is encoding yet.
    /// </summary>
    private void VideoFolders()
    {
        if (paths.VideoDir.Length == 0 || !Directory.Exists(paths.VideoDir)) return;
        foreach (var app in new[] { ArrApp.Sonarr, ArrApp.Radarr })
        {
            try { MakeFolder(paths.VideoRoot(app), paths.VideoDir, "the video folder's owner"); }
            catch (Exception e) when (e is EncodeException or IOException) { log.LogWarning("Can't make {Dir}: {Error}", paths.VideoRoot(app), e.Message); }
        }
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }; // temp files are dot files
        try
        {
            foreach (var temp in Directory.EnumerateFiles(paths.VideoDir, ".*.rnh-encoding.*", options))
            {
                File.Delete(temp);
                log.LogInformation("Removed {Temp}, left by an encode that was cut off", temp);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Can't clear old temp files from {Dir}: {Error}", paths.VideoDir, e.Message);
        }
    }

    /// <summary>Rescans the folders of albums with nothing left queued, so Lidarr swaps the old files for the new ones.</summary>
    private async Task FlushRescans(HuntarrDb db, CancellationToken ct)
    {
        foreach (var key in _rescan.Keys)
        {
            if (await db.EncodeJobs.AnyAsync(j => j.InstanceId == key.Instance && j.AlbumId == key.Album
                    && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running), ct)
                && !await db.GeneralSettings.AnyAsync(g => g.EncodingPaused, ct))
                continue;
            if (_rescan.TryRemove(key, out var dirs)) await Rescan(db, key.Instance, key.Album, dirs.Keys, ct);
        }
    }

    /// <summary>Has Lidarr rescan an album's folders; once it has (CACHE-04), the album's cached tracks and files are invalidated,
    /// in the background so the encode queue doesn't wait on Lidarr.</summary>
    public async Task Rescan(HuntarrDb db, Guid instanceId, int albumId, IEnumerable<string> dirs, CancellationToken ct)
    {
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == instanceId && i.DeletedAt == null, ct) is not { } instance
            || instance.ApiUrl.Length == 0 || !instance.HasApiKey)
            return;
        try
        {
            var client = arr.Create(instance, await db.GeneralSettings.AsNoTracking().SingleAsync(ct));
            var command = await client.PostCommand(new { name = "RescanFolders", folders = dirs.ToArray() }, ct);
            _ = Task.Run(async () =>
            {
                try
                {
                    // Until Lidarr has rescanned, the old files are what it would answer anyway.
                    await client.WaitForCommand(command, 1, 600, CancellationToken.None);
                    await LibraryEndpoints.AlbumChanged(cache, client, instanceId, albumId, files: true);
                }
                catch (Exception e)
                {
                    log.LogWarning("Couldn't refresh the cached tracks of album {Album} after the rescan: {Error}", albumId, e.Message);
                }
            }, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Couldn't ask {Instance} to rescan after encoding: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
        }
    }
}
