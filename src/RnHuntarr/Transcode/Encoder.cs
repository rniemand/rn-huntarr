using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

/// <summary>ENC-04: where originals are kept: the same path below the backup folder (BACKUP_DIR, /backup in Docker).</summary>
public sealed record EncodePaths(string BackupDir)
{
    public string BackupFor(string source)
    {
        var full = Path.GetFullPath(source);
        return Path.Combine(BackupDir, Path.GetRelativePath(Path.GetPathRoot(full)!, full));
    }
}

/// <summary>
/// ENC-02: works through the encode queue one file at a time while encoding is on and the queue isn't paused (ENC-07).
/// Each file is encoded to a hidden temp file beside it; only once that succeeded is the original moved to the backup
/// folder (or deleted) and the temp file put in its place. When an album has nothing left queued, Lidarr rescans its folders.
/// </summary>
public sealed class Encoder(IServiceScopeFactory scopes, Ffmpeg ffmpeg, ArrClientFactory arr, EncodePaths paths, TimeProvider clock,
    ILogger<Encoder> log) : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentDictionary<(Guid Instance, int Album), ConcurrentDictionary<string, byte>> _rescan = new();
    private CancellationTokenSource? _current;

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
        var n = await db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued).ExecuteUpdateAsync(s => s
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
                && (((j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Running) && ids.Contains(j.TrackFileId))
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
        var job = settings.EncodingEnabled && !Paused
            ? await db.EncodeJobs.Where(j => j.Status == EncodeStatus.Queued).OrderBy(j => j.Id).FirstOrDefaultAsync(ct)
            : null;
        if (job is null)
        {
            await FlushRescans(db, ct);
            return false;
        }

        job.Status = EncodeStatus.Running;
        await db.SaveChangesAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _current = cts;
        try
        {
            await Process(job, settings, cts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.Status = EncodeStatus.Queued; // shutting down: encode it again next start
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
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
            (job.Status, job.Message) = (EncodeStatus.Failed, $"{e.Message} Are the music and backup folders mounted read-write?");
        }
        finally
        {
            (_current, Progress) = (null, null);
        }
        job.FinishedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(CancellationToken.None);
        if (job.Status == EncodeStatus.Failed) log.LogWarning("Encoding {Path} failed: {Message}", job.SourcePath, job.Message);
        if (job.Status == EncodeStatus.Done)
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
    private static void BackupFolder(string dir, string like)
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
            throw NotWritable(dir, "the backup folder's owner");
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
            BackupFolder(Path.GetDirectoryName(backup)!, Path.GetDirectoryName(source)!); // fails early, before encoding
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
