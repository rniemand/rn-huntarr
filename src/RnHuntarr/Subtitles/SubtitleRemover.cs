using System.Collections.Concurrent;
using System.ComponentModel;
using System.Threading.Channels;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Subtitles;

/// <summary>SUBS-08: one file whose non-English subtitles are to go. Status: queued, running, done or failed; Progress: 0 to 1.</summary>
public sealed record SubtitleRemoval(int FileId, string Status, double Progress = 0, string? Error = null);

/// <summary>
/// SUBS-08/09: removes the non-English subtitles in and beside video files, one file at a time in the background: a big one takes minutes.
/// The queue is only in memory, so a restart forgets what was waiting.
/// </summary>
public sealed class SubtitleRemover(Ffmpeg ffmpeg, ArrCache cache, EncodePaths paths, Plex.PlexArt plex, ILogger<SubtitleRemover> log) : BackgroundService
{
    public const string ListKey = "subtitles/non-en";

    private sealed record Job(ArrClient Client, Instance Instance, VideoFile File);
    private readonly Channel<Job> _queue = Channel.CreateUnbounded<Job>();
    private readonly ConcurrentDictionary<(Guid Instance, int File), SubtitleRemoval> _removals = new();
    private readonly Lock _adding = new();

    // shortcut: a file that is done stays off the list until a restart, also if other subtitles come beside it later; forget it after the rescan if that matters.
    /// <summary>What was asked for since the start, by file.</summary>
    public List<SubtitleRemoval> Removals(Guid instance) => [.. _removals.Where(r => r.Key.Instance == instance).Select(r => r.Value)];

    public void Add(ArrClient client, Instance instance, VideoFile file)
    {
        lock (_adding)
        {
            if (_removals.GetValueOrDefault((instance.Id, file.Id)) is { Status: "queued" or "running" }) return;
            _removals[(instance.Id, file.Id)] = new(file.Id, "queued");
            _queue.Writer.TryWrite(new(client, instance, file));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(ct))
            {
                void Set(string status, double progress = 0, string? error = null) => _removals[(job.Instance.Id, job.File.Id)] = new(job.File.Id, status, progress, error);
                try
                {
                    Set("running");
                    var removed = await Remove(job.Instance.App, job.File.Path!, p => Set("running", p), ct);
                    if ((await cache.Values<MissingSubtitles>(job.Instance.Id, [ListKey], ct)).GetValueOrDefault(ListKey) is { } last)
                        await cache.Put(job.Instance.Id, ListKey, last with { Files = [.. last.Files.Where(f => f.FileId != job.File.Id)] });
                    Set("done", 1);
                    log.LogInformation("Removed {Count} non-English subtitles of {Path}", removed, job.File.Path);
                    _ = Task.Run(() => Tell(job), CancellationToken.None); // the next file needn't wait for the *arr
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning(e, "Couldn't remove the subtitles of {Path}", job.File.Path);
                    Set("failed", 0, e is EncodeException ? e.Message : e is Win32Exception ? "ffmpeg or mkvmerge isn't installed; the Docker image has both."
                        : e is IOException or UnauthorizedAccessException ? $"The disk refused: {e.Message}" : "Something went wrong. The logs say why.");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<int> Remove(ArrApp app, string path, Action<double> progress, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new EncodeException($"RnHuntarr can't find {path}. {VideoEndpoints.NotFound(app)}");
        var dir = Path.GetDirectoryName(path)!;
        if (!EncodingEndpoints.Writable(dir)) throw new EncodeException($"RnHuntarr can't write to {dir}: mount the folder read-write (without :ro).");
        var probe = await ffmpeg.Probe(path, ct);
        var drop = probe.Streams.Where(s => s.Type == "subtitle" && SubtitleFiles.Foreign(s.Language)).ToList();
        if (drop.Count > 0) await Rewrite(app, path, probe, drop, progress, ct);
        var beside = SubtitleFiles.ForeignBeside(path);
        foreach (var file in beside)
        {
            File.Delete(file);
            if (Path.GetExtension(file).Equals(".sub", StringComparison.OrdinalIgnoreCase)) File.Delete(Path.ChangeExtension(file, ".idx")); // its other half
        }
        return drop.Count + beside.Count;
    }

    /// <summary>SUBS-09: writes the file without those tracks beside it, checks that everything else is in it, and only then puts it in the original's place.</summary>
    private async Task Rewrite(ArrApp app, string path, MediaProbe probe, List<MediaStream> drop, Action<double> progress, CancellationToken ct)
    {
        var mkv = Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase);
        if (!mkv && Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".m4v"))
            throw new EncodeException($"Subtitles inside a {Path.GetExtension(path)} file can't be removed, only those in .mkv and .mp4.");
        var before = new FileInfo(path);
        var (size, modified) = (before.Length, before.LastWriteTimeUtc);
        if (Encoder.FreeSpace(Path.GetDirectoryName(path)!) is { } free && free < size)
            throw new EncodeException($"Not enough free space: about {size / 1048576} MB needed for the new file, {free / 1048576} MB free.");
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.rnh-subs.tmp"); // hidden, and no video to a scanner
        try
        {
            await ffmpeg.RemoveSubtitles(path, temp, mkv, probe, [.. drop.Select(s => s.Index)], progress, ct);
            if (Lost(probe, drop, await ffmpeg.Probe(temp, ct), mkv) is { } lost)
                throw new EncodeException($"The new file wasn't the same as the original apart from the subtitles ({lost}), so the original was kept.");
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

    /// <summary>What the new file lacks or has too much of, besides the tracks to drop; null: nothing.</summary>
    public static string? Lost(MediaProbe before, List<MediaStream> drop, MediaProbe after, bool mkv)
    {
        // an unfinished file is shorter; without its subtitles it may be so by a moment
        if (Math.Abs(before.Duration - after.Duration) > 5) return "its length";
        if (before.Chapters.Count != after.Chapters.Count) return "its chapters";
        // MP4: always has a subtitle marked as default, and keeps chapters as a data stream; cover and fonts may change places
        ILookup<(string, bool), MediaStream> Kinds(IEnumerable<MediaStream> streams) => streams.Where(s => s.Type != "data").ToLookup(s => (s.Type, s.Picture),
            s => s with { Index = 0, Title = null, FieldOrder = null, PixelShape = null, Language = SubtitleFiles.Code(s.Language) ?? "", Default = mkv && s.Default });
        var (old, now) = (Kinds(before.Streams.Except(drop)), Kinds(after.Streams));
        return old.Concat(now).Select(g => g.Key).FirstOrDefault(k => !old[k].SequenceEqual(now[k])) is { Item1: { } kind } ? $"its {kind}" : null;
    }

    /// <summary>Has the *arr read the file's tracks again (it does when the size changed), then Plex.</summary>
    private async Task Tell(Job job)
    {
        var (client, instance, file) = job;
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
