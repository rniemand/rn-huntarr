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
    /// never share a copy (one file, one copy). Null when it would land outside.
    /// </summary>
    public string? VideoBase(ArrApp app, string? path)
    {
        if (string.IsNullOrEmpty(path) || VideoDir.Length == 0) return null;
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(VideoRoot(app));
        var target = Path.GetFullPath(Path.Combine(root, Path.ChangeExtension(Path.GetRelativePath(Path.GetPathRoot(full)!, full), null)));
        return target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? target : null;
    }

    /// <summary>VENC-05: the encoded copy of a file, if there is one (in any container a preset writes).</summary>
    public string? EncodedFor(ArrApp app, string? path) =>
        VideoBase(app, path) is { } b ? Containers.Select(c => $"{b}.{c}").FirstOrDefault(File.Exists) : null;
}

/// <summary>
/// ENC-02: works through the encode queue one file at a time while encoding is on and the queue isn't paused (ENC-07).
/// Each file is encoded to a hidden temp file beside it; only once that succeeded is the original moved to the backup
/// folder (or deleted) and the temp file put in its place. When an album has nothing left queued, Lidarr rescans its folders.
/// </summary>
public sealed class Encoder(IServiceScopeFactory scopes, Ffmpeg ffmpeg, HandBrake handBrake, ArrClientFactory arr, EncodePaths paths, TimeProvider clock,
    ILogger<Encoder> log) : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentDictionary<(Guid Instance, int Album), ConcurrentDictionary<string, byte>> _rescan = new();
    private CancellationTokenSource? _current;
    private long _currentId;
    private bool _holdCurrent;

    /// <summary>ENC-10: how far the file encoding now is, 0–1; null when nothing is encoding or its length is unknown.</summary>
    public double? Progress { get; private set; }

    /// <summary>In memory: a restart resumes the queue.</summary>
    public bool Paused { get; private set; }

    public void Wake()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    public void Pause() => Paused = true;

    public void Resume()
    {
        Paused = false;
        Wake();
    }

    /// <summary>Cancels every queued file and stops the one encoding now (its original is left untouched).</summary>
    public async Task<int> CancelAll(HuntarrDb db, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var n = await db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Held).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, EncodeStatus.Cancelled).SetProperty(j => j.Message, "Cancelled.").SetProperty(j => j.FinishedAt, now), ct);
        _current?.Cancel();
        return n;
    }

    /// <summary>
    /// Queues an album's track files that may be lossless and aren't the target format already, skipping files already
    /// queued, the encoder's own output and files it already skipped. Returns how many were queued.
    /// </summary>
    public async Task<int> Enqueue(HuntarrDb db, Guid instanceId, IEnumerable<LidarrTrackFile> files, GeneralSettings s, CancellationToken ct)
    {
        var format = EncodeFormats.All[s.EncodingFormat];
        var candidates = files.Where(f => f.Path is { } p && EncodeFormats.Candidate(p, format)).ToList();
        if (candidates.Count == 0) return 0;
        var ids = candidates.Select(f => f.Id).ToList();
        var filePaths = candidates.Select(f => f.Path).ToList();
        var skip = (await db.EncodeJobs.AsNoTracking()
            .Where(j => j.InstanceId == instanceId
                && (((j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held) && ids.Contains(j.TrackFileId))
                    || (j.Status == EncodeStatus.Done && filePaths.Contains(j.OutputPath))
                    || (j.Status == EncodeStatus.Skipped && j.Format == s.EncodingFormat && filePaths.Contains(j.SourcePath))))
            .Select(j => new { j.Status, j.TrackFileId, j.SourcePath, j.OutputPath }).ToListAsync(ct))
            .Select(j => j.Status switch { EncodeStatus.Done => j.OutputPath!, EncodeStatus.Skipped => j.SourcePath, _ => $"#{j.TrackFileId}" })
            .ToHashSet();
        var now = clock.GetUtcNow().UtcDateTime;
        var jobs = candidates.Where(f => !skip.Contains(f.Path!) && !skip.Contains($"#{f.Id}")).Select(f => new EncodeJob
        {
            InstanceId = instanceId, ArtistId = f.ArtistId, AlbumId = f.AlbumId, TrackFileId = f.Id, SourcePath = f.Path!,
            Format = s.EncodingFormat, Quality = s.EncodingQuality, Status = EncodeStatus.Queued, CreatedAt = now,
        }).ToList();
        db.EncodeJobs.AddRange(jobs);
        await db.SaveChangesAsync(ct);
        if (jobs.Count > 0) Wake();
        return jobs.Count;
    }

    /// <summary>
    /// VENC-02: queues Sonarr episode files or Radarr movie files to encode with <paramref name="preset"/>, skipping files already
    /// in the queue and files already encoded. Returns how many were queued.
    /// </summary>
    public async Task<int> EnqueueVideo(HuntarrDb db, Guid instanceId, ArrApp app, IEnumerable<VideoFile> files, HandBrakePreset preset,
        string? options, CancellationToken ct)
    {
        var list = files.Where(f => !string.IsNullOrEmpty(f.Path)).ToList();
        var ids = list.Select(f => f.Id).ToList();
        var active = (await db.EncodeJobs.AsNoTracking()
            .Where(j => j.InstanceId == instanceId && ids.Contains(j.TrackFileId)
                && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running || j.Status == EncodeStatus.Held))
            .Select(j => j.TrackFileId).ToListAsync(ct)).ToHashSet();
        var now = clock.GetUtcNow().UtcDateTime;
        var jobs = list.Where(f => !active.Contains(f.Id) && paths.EncodedFor(app, f.Path) is null)
            .Select(f => (File: f, Base: paths.VideoBase(app, f.Path)))
            .Where(f => f.Base is not null)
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

    /// <summary>VENC-07: holds a queued file, or stops the one encoding now and holds it (to start again from scratch). False when it can't be held.</summary>
    public async Task<bool> Hold(HuntarrDb db, EncodeJob job, CancellationToken ct)
    {
        if (job.Status == EncodeStatus.Queued)
        {
            job.Status = EncodeStatus.Held;
            await db.SaveChangesAsync(ct);
            return true;
        }
        if (job.Status != EncodeStatus.Running || _currentId != job.Id || _current is not { } current) return false;
        _holdCurrent = true;
        current.Cancel();
        return true;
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

    /// <summary>
    /// VENC-08: moves a waiting (queued or held) file to <paramref name="index"/> among the waiting files, 0 first. The waiting files
    /// swap their existing sort keys, so files queued later still go last. False when the file isn't waiting.
    /// </summary>
    public static async Task<bool> Move(HuntarrDb db, long jobId, int index, CancellationToken ct)
    {
        var waiting = await db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Held)
            .OrderBy(j => j.Position ?? j.Id).ThenBy(j => j.Id).ToListAsync(ct);
        var job = waiting.Find(j => j.Id == jobId);
        if (job is null) return false;
        var keys = waiting.Select(j => j.Position ?? j.Id).ToList();
        waiting.Remove(job);
        waiting.Insert(Math.Clamp(index, 0, waiting.Count), job);
        for (var i = 0; i < waiting.Count; i++) waiting[i].Position = keys[i];
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>ENC-05: puts the original back in place of the encoded file, then has Lidarr rescan. Returns an error, or null.</summary>
    public async Task<string?> Restore(HuntarrDb db, EncodeJob job, CancellationToken ct, bool rescan = true)
    {
        if (job.Status != EncodeStatus.Done || job.BackupPath is null) return "This file has no backup to restore.";
        if (!File.Exists(job.BackupPath)) return $"The backup is gone: {job.BackupPath}.";
        try
        {
            // Original back first: if that fails, the encoded file is still there.
            File.Move(job.BackupPath, job.SourcePath, overwrite: true);
            if (job.OutputPath is { } output && output != job.SourcePath && File.Exists(output)) File.Delete(output);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Can't restore {Path.GetFileName(job.SourcePath)}: {e.Message} Is the music folder mounted read-write?";
        }
        (job.Status, job.Message) = (EncodeStatus.Restored, "Original restored.");
        await db.SaveChangesAsync(ct);
        if (rescan) await Rescan(db, job.InstanceId, [Path.GetDirectoryName(job.SourcePath)!], ct);
        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        VideoFolders();
        using (var scope = scopes.CreateScope())
        {
            // A file being encoded when RnHuntarr stopped starts again (its original was never touched).
            await scope.ServiceProvider.GetRequiredService<HuntarrDb>().EncodeJobs.Where(j => j.Status == EncodeStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, EncodeStatus.Queued), ct);
        }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await RunNext(ct)) await _wake.WaitAsync(TimeSpan.FromSeconds(30), ct);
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

    /// <summary>Encodes the next queued file; false when there was nothing to do.</summary>
    internal async Task<bool> RunNext(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        List<ArrApp> apps = [.. new[] { (ArrApp.Lidarr, settings.EncodingEnabled), (ArrApp.Sonarr, settings.VideoEncodingSonarr),
            (ArrApp.Radarr, settings.VideoEncodingRadarr) }.Where(a => a.Item2).Select(a => a.Item1)];
        var job = apps.Count > 0 && !Paused
            ? await db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued && apps.Contains(j.App))
                .OrderBy(j => j.Position ?? j.Id).ThenBy(j => j.Id).FirstOrDefaultAsync(ct)
            : null;
        if (job is null)
        {
            await FlushRescans(db, ct);
            return false;
        }

        job.Status = EncodeStatus.Running;
        await db.SaveChangesAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        (_current, _currentId, _holdCurrent) = (cts, job.Id, false);
        try
        {
            if (job.App == ArrApp.Lidarr) await Process(job, settings, cts.Token);
            else await ProcessVideo(job, cts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.Status = EncodeStatus.Queued; // shutting down: encode it again next start
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (OperationCanceledException) when (_holdCurrent)
        {
            (job.Status, job.Message) = (EncodeStatus.Held, null); // VENC-07: back in the queue, held
        }
        catch (OperationCanceledException)
        {
            (job.Status, job.Message) = (EncodeStatus.Cancelled, "Cancelled.");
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
            (_current, _currentId, _holdCurrent, Progress) = (null, 0, false, null);
        }
        if (job.Status != EncodeStatus.Held) job.FinishedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(CancellationToken.None);
        if (job.Status == EncodeStatus.Failed) log.LogWarning("Encoding {Path} failed: {Message}", job.SourcePath, job.Message);
        if (job.Status == EncodeStatus.Done && job.App == ArrApp.Lidarr)
        {
            log.LogInformation("Encoded {Path} to {Output}", job.SourcePath, job.OutputPath);
            _rescan.GetOrAdd((job.InstanceId, job.AlbumId), _ => new())[Path.GetDirectoryName(job.OutputPath)!] = 0;
        }
        await FlushRescans(db, ct);
        return true;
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
            File.Create(probe).Dispose();
            File.Delete(probe);
        }
        catch (UnauthorizedAccessException)
        {
            throw NotWritable(dir, owner);
        }
    }

    private static string Uid() => OperatingSystem.IsWindows() ? "" : $" (uid {GetUid()}, gid {GetGid()})";

    internal async Task Process(EncodeJob job, GeneralSettings settings, CancellationToken ct)
    {
        var format = EncodeFormats.All[job.Format];
        var quality = format.Qualities[job.Quality];
        var source = job.SourcePath;
        if (!File.Exists(source))
            throw new EncodeException($"RnHuntarr can't find {source}. Mount your music folder read-write at the same path Lidarr uses.");
        var codec = await ffmpeg.Codec(source, ct);
        if (codec == format.Codec || !EncodeFormats.IsLossless(codec))
        {
            (job.Status, job.Message) = (EncodeStatus.Skipped, codec == format.Codec ? $"Already {format.Label}." : $"Lossy source ({codec}): not re-encoded.");
            return;
        }
        var output = Path.ChangeExtension(source, format.Extension);
        if (output != source && File.Exists(output)) throw new EncodeException($"{Path.GetFileName(output)} already exists.");
        string? backup = null;
        if (settings.EncodingBackup)
        {
            backup = paths.BackupFor(source);
            if (File.Exists(backup)) throw new EncodeException($"A backup already exists at {backup}.");
            MakeFolder(Path.GetDirectoryName(backup)!, Path.GetDirectoryName(source)!); // fails early, before encoding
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
            var duration = await ffmpeg.Duration(source, ct);
            Progress = duration is null ? null : 0;
            await ffmpeg.Encode(EncodeFormats.FfmpegArgs(source, temp, format, quality),
                duration is { } d ? t => Progress = Math.Clamp(t / d, 0, 1) : null, ct);
            var size = File.Exists(temp) ? new FileInfo(temp).Length : 0;
            if (size == 0) throw new EncodeException("ffmpeg wrote no audio.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(source)); // not the entrypoint's umask 077
            ct.ThrowIfCancellationRequested(); // the last point to stop: from here on the original moves

            if (backup is not null) File.Move(source, backup);
            try
            {
                File.Move(temp, output, overwrite: true);
            }
            catch when (backup is not null)
            {
                File.Move(backup, source, overwrite: true); // put the original back
                throw;
            }
            if (backup is null && output != source) File.Delete(source);
            (job.Status, job.OutputPath, job.BackupPath, job.SizeAfter, job.Message) = (EncodeStatus.Done, output, backup, size, null);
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
    internal async Task ProcessVideo(EncodeJob job, CancellationToken ct)
    {
        var source = job.SourcePath;
        var (what, app) = job.App == ArrApp.Sonarr ? ("TV", "Sonarr") : ("movies", "Radarr");
        if (!File.Exists(source))
            throw new EncodeException($"RnHuntarr can't find {source}. Mount your {what} folder at the same path {app} uses (read-only is enough).");
        var output = job.OutputPath ?? throw new EncodeException("This file has no output path.");
        // An encoded copy in any container (the preset may have changed since): one copy per file.
        if ((File.Exists(output) ? output : paths.EncodedFor(job.App, source)) is { } existing)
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
            Progress = 0;
            await handBrake.Encode(HandBrake.Args(source, temp, job.Quality, job.Format, job.Options), p => Progress = p, ct);
            var size = File.Exists(temp) ? new FileInfo(temp).Length : 0;
            if (size == 0) throw new EncodeException("HandBrake wrote no video.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(source)); // not the entrypoint's umask 077
            ct.ThrowIfCancellationRequested();
            File.Move(temp, output);
            (job.Status, job.SizeAfter, job.Message) = (EncodeStatus.Done, size, null);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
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
                && !Paused)
                continue;
            if (_rescan.TryRemove(key, out var dirs)) await Rescan(db, key.Instance, dirs.Keys, ct);
        }
    }

    public async Task Rescan(HuntarrDb db, Guid instanceId, IEnumerable<string> dirs, CancellationToken ct)
    {
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == instanceId && i.DeletedAt == null, ct) is not { } instance
            || instance.ApiUrl.Length == 0 || !instance.HasApiKey)
            return;
        try
        {
            var client = arr.Create(instance, await db.GeneralSettings.AsNoTracking().SingleAsync(ct));
            await client.PostCommand(new { name = "RescanFolders", folders = dirs.ToArray() }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Couldn't ask {Instance} to rescan after encoding: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
        }
    }
}
