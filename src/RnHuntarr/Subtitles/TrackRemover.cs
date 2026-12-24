using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Subtitles;

/// <summary>SUBS-08/09/12: removes the non-English subtitles in and beside a video file, or its non-English audio, for a job of the queue (<see cref="Encoder"/>).</summary>
public sealed class TrackRemover(Ffmpeg ffmpeg, ArrCache cache, EncodePaths paths, ArrClientFactory arr, Plex.PlexArt plex, Media.MediaScanner scanner, ILogger<TrackRemover> log)
{
    /// <summary>Where the list of files with non-English <paramref name="kind"/> is kept.</summary>
    public static string ListKey(string kind) => $"{kind}/non-en";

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
            removed = await Remove(db, job, audio, p => progress(p), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Couldn't remove the {Kind} of {Path}", audio ? "audio" : "subtitles", job.SourcePath);
            throw e as EncodeException ?? new EncodeException(e is Win32Exception ? "ffmpeg or mkvmerge isn't installed; the Docker image has both."
                : e is IOException or UnauthorizedAccessException ? $"The disk refused: {e.Message}" : "Something went wrong. The logs say why.");
        }
        (job.Status, job.SizeAfter, job.Message) = (EncodeStatus.Done, new FileInfo(job.SourcePath).Length, $"{removed} non-English {(audio ? "audio track" : "subtitle")}{(removed == 1 ? "" : "s")} removed.");
        log.LogInformation("{Path}: {Result}", job.SourcePath, job.Message);
        VideoFile video = new(job.TrackFileId, job.ArtistId, job.AlbumId, job.SourcePath);
        await scanner.Rescan(job.InstanceId, video); // before the list is made again
        var list = ListKey(job.Format);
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

    private async Task<int> Remove(HuntarrDb db, EncodeJob job, bool audio, Action<double> progress, CancellationToken ct)
    {
        var (app, path) = (job.App, job.SourcePath);
        if (!File.Exists(path)) throw new EncodeException($"RnHuntarr can't find {path}. {VideoEndpoints.NotFound(app)}");
        var dir = Path.GetDirectoryName(path)!;
        if (!EncodingEndpoints.Writable(dir)) throw new EncodeException($"RnHuntarr can't write to {dir}: mount the folder read-write (without :ro).");
        var probe = await ffmpeg.Probe(path, ct);
        var drop = probe.Streams.Where(s => s.Type == (audio ? "audio" : "subtitle") && SubtitleFiles.Foreign(s.Language)).ToList();
        // SUBS-11: the *arr doesn't tell a commentary from the film's own sound
        if (audio && !probe.Streams.Any(s => s is { Type: "audio", Extra: false } && SubtitleFiles.Code(s.Language) == "en"))
            throw new EncodeException("It has no English audio besides a commentary or description, so its audio was left alone.");
        if (drop.Count > 0) await Rewrite(db, job, audio, probe, drop, progress, ct);
        if (audio) return drop.Count;
        var beside = SubtitleFiles.ForeignBeside(path);
        foreach (var file in beside)
        {
            File.Delete(file);
            if (Path.GetExtension(file).Equals(".sub", StringComparison.OrdinalIgnoreCase)) File.Delete(Path.ChangeExtension(file, ".idx")); // its other half
        }
        return drop.Count + beside.Count;
    }

    /// <summary>SUBS-09: writes the file without those tracks beside it, checks that everything else is in it, and only then puts it in the original's place.</summary>
    private async Task Rewrite(HuntarrDb db, EncodeJob job, bool audio, MediaProbe probe, List<MediaStream> drop, Action<double> progress, CancellationToken ct)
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
                throw new EncodeException($"The new file wasn't the same as the original apart from the {(audio ? "audio removed" : "subtitles")} ({lost}), so the original was kept.");
            before.Refresh();
            if (!before.Exists || before.Length != size || before.LastWriteTimeUtc != modified) throw new EncodeException("The file changed meanwhile, so it was left alone. Try again.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(path)); // not the entrypoint's umask 077
            List<string> copies = app == ArrApp.Radarr ? [.. paths.Versions(path).Select(v => v.Path)] : paths.EncodedFor(app, path) is { } copy ? [copy] : [];
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
            foreach (var c in copies) // VENC-15: a copy older than its file doesn't count, but these are still of this one
                try { File.SetLastWriteTimeUtc(c, DateTime.UtcNow); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("Can't touch {Copy}: {Error}", c, e.Message); }
        }
        finally { File.Delete(temp); }
    }

    /// <summary>An unfinished file is shorter; without a track it may be so by a moment.</summary>
    private static bool SameLength(double before, double after) => Math.Abs(before - after) <= 5;

    /// <summary>What the new file lacks or has too much of, besides the tracks to drop; null: nothing.</summary>
    public static string? Lost(MediaProbe before, List<MediaStream> drop, MediaProbe after, bool mkv)
    {
        if (!SameLength(before.Duration, after.Duration))
            return $"its length: {TimeSpan.FromSeconds(after.Duration):h\\:mm\\:ss} instead of {TimeSpan.FromSeconds(before.Duration):h\\:mm\\:ss}";
        if (before.Chapters.Count != after.Chapters.Count) return "its chapters";
        // MP4: always has a subtitle marked as default, and keeps chapters as a data stream; cover and fonts may change places
        ILookup<(string, bool), MediaStream> Kinds(IEnumerable<MediaStream> streams) => streams.Where(s => s.Type != "data").ToLookup(s => (s.Type, s.Picture),
            s => s with { Index = 0, Title = null, FieldOrder = null, PixelShape = null, Extra = false, Language = SubtitleFiles.Code(s.Language) ?? "", Default = mkv && s.Default });
        var (old, now) = (Kinds(before.Streams.Except(drop)), Kinds(after.Streams));
        return old.Concat(now).Select(g => g.Key).FirstOrDefault(k => !old[k].SequenceEqual(now[k])) is { Item1: { } kind } ? $"its {kind}" : null;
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
            var ids = await client.Get<MediaIds>($"{(movie ? "movie" : "series")}/{file.MediaId}", CancellationToken.None);
            var episodes = movie ? [] : (await client.Get<List<SonarrEpisode>>($"episode?episodeFileId={file.Id}", CancellationToken.None)).ConvertAll(e => e.EpisodeNumber);
            await plex.SubtitlesChanged(movie, movie ? ids.TmdbId : ids.TvdbId, file.Season, episodes, inside: true);
        }
        catch (Exception e)
        {
            log.LogWarning("Couldn't have {Instance} look at {Path} again: {Error}", instance.Name, file.Path, ArrErrors.Describe(e, instance.App));
        }
    }
}
