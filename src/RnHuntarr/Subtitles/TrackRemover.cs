using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Subtitles;

/// <summary>SUBS-08/09/12: removes the subtitles in and beside a video file, or its audio, in other languages than those to keep (SUBS-17), for a job of the queue (<see cref="Encoder"/>).</summary>
public sealed class TrackRemover(Ffmpeg ffmpeg, ArrCache cache, EncodePaths paths, ArrClientFactory arr, Plex.PlexArt plex, Media.MediaScanner scanner, ILogger<TrackRemover> log)
{
    /// <summary>Where the list of files with <paramref name="kind"/> in other languages than those to <paramref name="keep"/> is kept.</summary>
    public static string ListKey(string kind, List<string> keep) => $"{kind}/non-{string.Join(',', keep)}";
    private static List<string> KeptBy(EncodeJob job) => SubtitleFiles.Kept(job.Quality); // "": queued before SUBS-17

    /// <summary>SUBS-21: whether a file's audio in other languages may go without anyone looking: some of what stays is the film's own sound, and what goes isn't
    /// the original, unless <paramref name="dub"/>. An original that isn't known may be among it.</summary>
    public static bool AudioMayGo(IEnumerable<TrackDetails> tracks, List<string> keep, string? original, bool dub)
    {
        var audio = tracks.Where(t => t.Type == "audio").ToList();
        if (!audio.Exists(t => !t.Extra && SubtitleFiles.Code(t.Language) is { } code && keep.Contains(code)) || !audio.Exists(t => SubtitleFiles.Unwanted(t.Language, keep))) return false;
        return dub || SubtitleFiles.Code(original?.Split(" (")[0]) is { } made && (keep.Contains(made) || !audio.Exists(t => SubtitleFiles.Code(t.Language) == made));
    }

    private readonly SemaphoreSlim _list = new(1); // SUBS-13: the list is read, changed and written back: one job at a time

    /// <summary>Does the job and sets its outcome; throws <see cref="EncodeException"/> for a failure.</summary>
    public async Task Remove(HuntarrDb db, EncodeJob job, GeneralSettings settings, Action<double?> progress, CancellationToken ct)
    {
        int removed;
        var audio = job.Format == EncodeJob.Audio;
        try
        {
            job.SizeBefore = new FileInfo(job.SourcePath) is { Exists: true } file ? file.Length : null;
            progress(0);
            removed = await Remove(db, job, audio, settings.RemovalKeepDays > 0, p => progress(p), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Couldn't remove the {Kind} of {Path}", audio ? "audio" : "subtitles", job.SourcePath);
            throw Explain(e);
        }
        (job.Status, job.SizeAfter, job.Message) = (EncodeStatus.Done, new FileInfo(job.SourcePath).Length, $"{removed} non-{string.Join("/", KeptBy(job).Select(SubtitleFiles.Name))} {(audio ? "audio track" : "subtitle")}{(removed == 1 ? "" : "s")} removed.");
        log.LogInformation("{Path}: {Result}", job.SourcePath, job.Message);
        await Changed(db, job, settings);
    }

    /// <summary>What a failure tells the user.</summary>
    internal static EncodeException Explain(Exception e) => e as EncodeException ?? new EncodeException(e is Win32Exception ? "ffmpeg or mkvmerge isn't installed; the Docker image has both."
        : e is IOException or UnauthorizedAccessException ? $"The disk refused: {e.Message}" : "Something went wrong. The logs say why.");

    /// <summary>The file isn't what it was: it's read again, is off the list, and the *arr is told.</summary>
    private async Task Changed(HuntarrDb db, EncodeJob job, GeneralSettings settings)
    {
        VideoFile video = new(job.TrackFileId, job.ArtistId, job.AlbumId, job.SourcePath);
        await scanner.Rescan(job.InstanceId, video); // before the list is made again
        var list = ListKey(job.Format, KeptBy(job));
        await _list.WaitAsync(CancellationToken.None);
        try
        {
            if ((await cache.Values<MissingSubtitles>(job.InstanceId, [list], CancellationToken.None)).GetValueOrDefault(list) is { } last)
                await cache.Put(job.InstanceId, list, last with { Files = [.. last.Files.Where(f => f.FileId != job.TrackFileId)] });
        }
        finally { _list.Release(); }
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == job.InstanceId && i.DeletedAt == null, CancellationToken.None) is { HasApiKey: true, ApiUrl.Length: > 0 } instance)
            _ = Task.Run(() => Tell(arr.Create(instance, settings), instance, video), CancellationToken.None); // the next file needn't wait for the *arr
    }

    private async Task<int> Remove(HuntarrDb db, EncodeJob job, bool audio, bool backup, Action<double> progress, CancellationToken ct)
    {
        var (app, path, keep) = (job.App, job.SourcePath, KeptBy(job));
        if (!File.Exists(path) && job.BackupPath is { } stopped && stopped == Hidden(path, job.Id) && File.Exists(stopped)) File.Move(stopped, path); // RnHuntarr was stopped between the two moves below
        if (!File.Exists(path)) throw new EncodeException($"RnHuntarr can't find {path}. {VideoEndpoints.NotFound(app)}");
        var dir = Path.GetDirectoryName(path)!;
        if (!EncodingEndpoints.Writable(dir)) throw new EncodeException($"RnHuntarr can't write to {dir}: mount the folder read-write (without :ro).");
        var probe = await ffmpeg.Probe(path, ct);
        var drop = probe.Streams.Where(s => s.Type == (audio ? "audio" : "subtitle") && SubtitleFiles.Unwanted(s.Language, keep)).ToList();
        // SUBS-11: the *arr doesn't tell a commentary from the film's own sound
        if (audio && !probe.Streams.Any(s => s is { Type: "audio", Extra: false } && SubtitleFiles.Code(s.Language) is { } code && keep.Contains(code)))
            throw new EncodeException($"It has no {string.Join(" or ", keep.Select(SubtitleFiles.Name))} audio besides a commentary or description, so its audio was left alone.");
        if (drop.Count > 0) await Rewrite(db, job, audio, backup, probe, drop, progress, ct);
        if (audio) return drop.Count;
        var beside = SubtitleFiles.UnwantedBeside(path, keep);
        foreach (var file in beside)
        {
            Away(file);
            if (Path.GetExtension(file).Equals(".sub", StringComparison.OrdinalIgnoreCase)) Away(Path.ChangeExtension(file, ".idx")); // its other half
        }

        void Away(string file)
        {
            if (!backup) File.Delete(file);
            else if (File.Exists(file))
            {
                job.BackupPath ??= Hidden(file, job.Id);
                File.Move(file, Hidden(file, job.Id), overwrite: true);
            }
        }
        return drop.Count + beside.Count;
    }

    /// <summary>SUBS-09: writes the file without those tracks beside it, checks that everything else is in it, and only then puts it in the original's place.</summary>
    private async Task Rewrite(HuntarrDb db, EncodeJob job, bool audio, bool backup, MediaProbe probe, List<MediaStream> drop, Action<double> progress, CancellationToken ct)
    {
        var (app, path) = (job.App, job.SourcePath);
        var mkv = Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase);
        if (!mkv && Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".m4v"))
            throw new EncodeException($"{(audio ? "Audio tracks" : "Subtitles")} inside a {Path.GetExtension(path)} file can't be removed, only those in .mkv and .mp4.");
        var before = new FileInfo(path);
        var (size, modified) = (before.Length, before.LastWriteTimeUtc);
        if (Encoder.FreeSpace(Path.GetDirectoryName(path)!) is { } free && free < size)
            throw new EncodeException($"Not enough free space: about {size / 1048576} MB needed for the new file, {free / 1048576} MB free.");
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.rnh-subs.tmp"); // hidden, and no video to a scanner
        try
        {
            List<int> tracks = [.. drop.Select(s => s.Index)];
            job.Options = EncodeFormats.CommandLine(mkv ? "mkvmerge" : "ffmpeg", Ffmpeg.RemovalArgs(path, temp, mkv, audio, probe, tracks)); // ENC-09
            await db.SaveChangesAsync(ct); // to be seen while it runs
            await ffmpeg.RemoveTracks(path, temp, mkv, audio, probe, tracks, progress, ct);
            var after = await ffmpeg.Probe(temp, ct);
            if (!SameLength(probe.Duration, after.Duration))
            {
                // a file is as long as its longest track: a removed subtitle may have run on after the film
                var from = Math.Max(0, Math.Min(probe.Duration, after.Duration) - 60);
                if (await ffmpeg.VideoEnd(path, from, ct) is { } end && await ffmpeg.VideoEnd(temp, from, ct) is { } newEnd && SameLength(end, newEnd))
                    after = after with { Duration = probe.Duration };
            }
            if (Lost(probe, drop, after, mkv) is { } lost)
            {
                log.LogWarning("{Path} before: {Before}; after: {After}", path, string.Join(", ", probe.Streams.Except(drop)), string.Join(", ", after.Streams)); // what differs
                throw new EncodeException($"The new file wasn't the same as the original apart from the {(audio ? "audio removed" : "subtitles")} ({lost}), so the original was kept.");
            }
            before.Refresh();
            if (!before.Exists || before.Length != size || before.LastWriteTimeUtc != modified) throw new EncodeException("The file changed meanwhile, so it was left alone. Try again.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(path)); // not the entrypoint's umask 077
            var copies = paths.Copies(app, path);
            ct.ThrowIfCancellationRequested();
            if (backup)
            {
                var hidden = job.BackupPath = Hidden(path, job.Id);
                await db.SaveChangesAsync(CancellationToken.None); // known before it's there
                try
                {
                    File.Move(path, hidden, overwrite: true);
                    File.Move(temp, path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    try { if (!File.Exists(path)) File.Move(hidden, path); }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                    {
                        throw new EncodeException($"The disk refused ({again.Message}) halfway. The original is safe but has another name now, {hidden}: rename it to {Path.GetFileName(path)}.");
                    }
                    job.BackupPath = null;
                    throw;
                }
            }
            else File.Move(temp, path, overwrite: true);
            foreach (var c in copies) // VENC-15: a copy older than its file doesn't count, but these are still of this one
                try { File.SetLastWriteTimeUtc(c, DateTime.UtcNow); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("Can't touch {Copy}: {Error}", c, e.Message); }
        }
        finally { File.Delete(temp); }
    }

    private const string Kept = ".rnh-original";
    /// <summary>SUBS-20: where a file is kept, on the same disk and so moved at once: hidden, and by its name no video or subtitle to a scanner.</summary>
    internal static string Hidden(string file, long job) => Path.Combine(Path.GetDirectoryName(file)!, $".{Path.GetFileName(file)}.{job}{Kept}");
    /// <summary>The library file as it is now: a converted one has another name (VENC-25).</summary>
    private static string Now(EncodeJob job) => job.OutputPath ?? job.SourcePath;
    /// <summary>What a job kept, in the video's folder and its subtitle folders.</summary>
    private static List<string> KeptOf(EncodeJob job)
    {
        try
        {
            return [.. Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(job.SourcePath))!, $".*.{job.Id}{Kept}",
                new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, AttributesToSkip = FileAttributes.System })]; // not hidden ones: these are
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    /// <summary>SUBS-20: puts back what a done job removed. Returns why it can't, or null.</summary>
    public async Task<string?> Restore(HuntarrDb db, EncodeJob job, CancellationToken ct)
    {
        var (path, name) = (Path.GetFullPath(job.SourcePath), Path.GetFileName(job.SourcePath)); // written as the folder's listing writes it: they're compared
        if (await db.EncodeJobs.AnyAsync(j => j.Status == EncodeStatus.Running && j.SourcePath == job.SourcePath, ct)) return $"{name} is being worked on. Try again when that's done.";
        var kept = KeptOf(job);
        if (kept.Count == 0) return $"The original of {name} is gone.";
        // upgraded, renamed or changed again since: the old one would then be put over a file it has nothing to do with
        if (new FileInfo(path) is not { Exists: true } now || now.Length != job.SizeAfter && kept.Contains(Hidden(path, job.Id)))
            return $"{name} was changed or replaced since, so its original wasn't put back. If something else was removed from it later, restore that first.";
        try
        {
            foreach (var file in kept)
            {
                var back = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileName(file)[1..^$".{job.Id}{Kept}".Length]);
                if (back == path || !File.Exists(back)) File.Move(file, back, overwrite: true); // a subtitle fetched since stays
                else File.Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Can't restore {name}: {e.Message} Is its folder mounted read-write?"; }
        (job.Status, job.Message, job.BackupPath) = (EncodeStatus.Restored, "Original restored.", null);
        await db.SaveChangesAsync(CancellationToken.None);
        await Changed(db, job, await db.GeneralSettings.AsNoTracking().SingleAsync(CancellationToken.None));
        return null;
    }

    /// <summary>SUBS-22: what a done job keeps now, in bytes.</summary>
    public static long KeptSize(EncodeJob job)
    {
        try { return KeptOf(job).Sum(f => new FileInfo(f) is { Exists: true } file ? file.Length : 0); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } // a folder that can't be seen now
    }

    /// <summary>SUBS-22: deletes what a done job kept, before its days are over. Returns why it can't, or null.</summary>
    public static async Task<string?> Forget(HuntarrDb db, EncodeJob job, CancellationToken ct)
    {
        var name = Path.GetFileName(job.SourcePath);
        if (job.Status != EncodeStatus.Done || job.BackupPath is null) return $"The original of {name} isn't kept.";
        if (!File.Exists(Now(job))) return $"{Path.GetFileName(Now(job))} isn't there now, so its original was left: it may be the only copy.";
        try { foreach (var file in KeptOf(job)) File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Can't delete the original of {name}: {e.Message}"; }
        job.BackupPath = null;
        await db.SaveChangesAsync(CancellationToken.None);
        return null;
    }

    /// <summary>SUBS-20: deletes the originals kept longer than the setting says. A folder that can't be seen now is left for another day.</summary>
    public static async Task<int> Prune(HuntarrDb db, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        var before = clock.GetUtcNow().UtcDateTime.AddDays(-(await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).RemovalKeepDays);
        var gone = 0;
        foreach (var job in await db.EncodeJobs.Where(j => EncodeJob.Removals.Contains(j.Format) && j.BackupPath != null && j.FinishedAt < before).ToListAsync(ct))
            try
            {
                if (!Directory.Exists(Path.GetDirectoryName(job.SourcePath)) || job.Status != EncodeStatus.Done && !File.Exists(Now(job))) continue; // never the only copy there is
                foreach (var file in KeptOf(job)) File.Delete(file);
                job.BackupPath = null;
                gone++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("Can't delete the original of {Path}: {Error}", job.SourcePath, e.Message); }
        await db.SaveChangesAsync(ct);
        return gone;
    }

    /// <summary>An unfinished file is shorter; without a track it may be so by a moment.</summary>
    internal static bool SameLength(double before, double after) => Math.Abs(before - after) <= 5;

    /// <summary>What the new file lacks or has too much of, besides the tracks to drop; null: nothing.</summary>
    public static string? Lost(MediaProbe before, List<MediaStream> drop, MediaProbe after, bool mkv)
    {
        if (!SameLength(before.Duration, after.Duration))
            return $"its length: {TimeSpan.FromSeconds(after.Duration):h\\:mm\\:ss} instead of {TimeSpan.FromSeconds(before.Duration):h\\:mm\\:ss}";
        if (before.Chapters.Count != after.Chapters.Count) return "its chapters";
        // mkvmerge writes a language its own way ("cmn" becomes "chi", a missing one is filled in): it only tells whether the right tracks went, so it counts for their kind alone
        var kinds = drop.Select(s => s.Type).ToHashSet();
        // MP4: always has a subtitle marked as default, and keeps chapters as a data stream; cover and fonts may change places
        ILookup<(string, bool), MediaStream> Kinds(IEnumerable<MediaStream> streams) => streams.Where(s => s.Type != "data").ToLookup(s => (s.Type, s.Picture),
            s => s with { Index = 0, Title = null, FieldOrder = null, PixelShape = null, Extra = false, Language = kinds.Contains(s.Type) ? SubtitleFiles.Code(s.Language) ?? "" : "", Default = mkv && s.Default });
        var (old, now) = (Kinds(before.Streams.Except(drop)), Kinds(after.Streams));
        return old.Concat(now).Select(g => g.Key).FirstOrDefault(k => !old[k].SequenceEqual(now[k])) is { Item1: { } kind } ? $"its {kind}" : null;
    }

    internal static async Task TellPlex(ArrClient client, Plex.PlexArt plex, bool movie, int media, int season, int file)
    {
        var ids = await client.Get<MediaIds>($"{(movie ? "movie" : "series")}/{media}", CancellationToken.None);
        var episodes = movie ? [] : (await client.Get<List<SonarrEpisode>>($"episode?episodeFileId={file}", CancellationToken.None)).ConvertAll(e => e.EpisodeNumber);
        plex.FileChanged(movie, movie ? ids.TmdbId : ids.TvdbId, season, episodes);
    }

    /// <summary>Has the *arr read the file's tracks again (it does when the size changed), then Plex.</summary>
    private async Task Tell(ArrClient client, Instance instance, VideoFile file)
    {
        var movie = instance.App == ArrApp.Radarr;
        try
        {
            var command = await client.PostCommand(movie ? new { name = "RescanMovie", movieId = file.MediaId } : new { name = "RescanSeries", seriesId = file.MediaId }, CancellationToken.None);
            await client.WaitForCommand(command, 1, 300, CancellationToken.None);
            if (movie) await LibraryEndpoints.MovieChanged(cache, instance.Id, file.MediaId);
            else await LibraryEndpoints.SeriesChanged(cache, instance.Id, file.MediaId, episodes: true);
            await TellPlex(client, plex, movie, file.MediaId, file.Season, file.Id);
        }
        catch (Exception e)
        {
            log.LogWarning("Couldn't have {Instance} look at {Path} again: {Error}", instance.Name, file.Path, ArrErrors.Describe(e, instance.App));
        }
    }
}
