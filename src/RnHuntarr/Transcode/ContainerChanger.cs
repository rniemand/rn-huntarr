using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;
using RnHuntarr.Watch;

namespace RnHuntarr.Transcode;

/// <summary>VENC-24..26: puts a Sonarr or Radarr file into another container (.avi → .mkv) in the original's place, for a job of the queue (<see cref="Encoder"/>).
/// The tracks are copied as they are; only sound that MP4 can't hold is encoded.</summary>
public sealed class ContainerChanger(Ffmpeg ffmpeg, EncodePaths paths, ArrClientFactory arr, ArrCache cache, Plex.PlexArt plex, IServiceScopeFactory scopes, ILogger<ContainerChanger> log)
{
    public static readonly string[] Targets = ["mkv", "mp4"];

    /// <summary>Whether a file is in the container already; .m4v is MP4 by another name.</summary>
    public static bool Is(string path, string target) =>
        Path.GetExtension(path).TrimStart('.').ToLowerInvariant() is var ext && (ext == target || target == "mp4" && ext == "m4v");

    /// <summary>Does the job and sets its outcome; throws <see cref="EncodeException"/> for a failure.</summary>
    public async Task Convert(HuntarrDb db, EncodeJob job, GeneralSettings settings, Action<double?> progress, CancellationToken ct)
    {
        try { await Run(db, job, settings, progress, ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Couldn't convert {Path} to {Container}", job.SourcePath, job.Quality);
            throw TrackRemover.Explain(e);
        }
        log.LogInformation("{Path}: {Result}", job.SourcePath, job.Message);
    }

    private async Task Run(HuntarrDb db, EncodeJob job, GeneralSettings settings, Action<double?> progress, CancellationToken ct)
    {
        var (source, output, target) = (job.SourcePath, job.OutputPath!, job.Quality);
        var (client, instance) = await Client(db, job, settings, ct) ?? throw new EncodeException($"Its {job.App} instance is gone or has no API key.");
        progress(0);
        // the *arr sees another file afterwards, and would guess its quality from the name: what it knows now is given back to it
        JsonObject? known;
        try { known = await Record(client, job, settings, source, ct); }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or System.Text.Json.JsonException) { throw new EncodeException($"{job.App} didn't answer, and it must be told of the new file. {ArrErrors.Describe(e, job.App)}"); }

        var ours = job.SizeAfter is { } made && new FileInfo(output) is { Exists: true } there && there.Length == made; // RnHuntarr was stopped while it put the new file in place
        if (!ours || File.Exists(source))
        {
            if (!File.Exists(source)) throw new EncodeException($"RnHuntarr can't find {source}. {VideoEndpoints.NotFound(job.App)}");
            if (known is null) throw new EncodeException($"{job.App} doesn't have this file any more. Reload the list.");
            if (ours) File.Delete(output);
            else if (File.Exists(output)) throw new EncodeException($"{Path.GetFileName(output)} is already there, so nothing was converted.");
            await Write(db, job, settings, progress, ct);
        }
        var from = Path.GetExtension(source).TrimStart('.').ToUpperInvariant();
        (job.Status, job.Message) = (EncodeStatus.Done, $"Converted from {from} to {target.ToUpperInvariant()}.{job.Message}");
        await Waiting(db, source, output);
        _ = Task.Run(() => Tell(client, instance, settings, job, known, output, job.Id), CancellationToken.None); // the next file needn't wait for the *arr
    }

    /// <summary>VENC-25: writes the new file beside the original, checks that everything is in it, and only then takes the original away.</summary>
    private async Task Write(HuntarrDb db, EncodeJob job, GeneralSettings settings, Action<double?> progress, CancellationToken ct)
    {
        var (source, output, target) = (job.SourcePath, job.OutputPath!, job.Quality);
        var dir = Path.GetDirectoryName(source)!;
        if (!EncodingEndpoints.Writable(dir)) throw new EncodeException($"RnHuntarr can't write to {dir}: mount the folder read-write (without :ro).");
        var before = new FileInfo(source);
        var (size, modified) = (before.Length, before.LastWriteTimeUtc);
        (job.SizeBefore, job.SizeAfter, job.Message) = (size, null, null);
        var probe = await ffmpeg.Probe(source, ct);
        if (Unfit(probe, target) is { } reason) throw new EncodeException(reason);
        if (Encoder.FreeSpace(dir) is { } free && free < size)
            throw new EncodeException($"Not enough free space: about {size / 1048576} MB needed for the new file, {free / 1048576} MB free.");
        var temp = Path.Combine(dir, $".{Path.GetFileName(source)}.rnh-container.tmp"); // hidden, and no video to a scanner
        try
        {
            job.Options = EncodeFormats.CommandLine(Ffmpeg.ByMkvmerge(source, target) ? "mkvmerge" : "ffmpeg", Ffmpeg.RewrapArgs(source, temp, target, probe)); // ENC-09
            await db.SaveChangesAsync(ct); // to be seen while it runs
            await ffmpeg.Rewrap(source, temp, target, probe, p => progress(p), ct);
            var after = await ffmpeg.Probe(temp, ct);
            if (Lost(probe, after) is { } lost)
            {
                log.LogWarning("{Path} before: {Before}; after: {After}", source, string.Join(", ", probe.Streams), string.Join(", ", after.Streams));
                throw new EncodeException($"The new file wasn't the same as the original ({lost}), so the original was kept.");
            }
            before.Refresh();
            if (!before.Exists || before.Length != size || before.LastWriteTimeUtc != modified) throw new EncodeException("The file changed meanwhile, so it was left alone. Try again.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(source)); // not the entrypoint's umask 077
            var copies = paths.Copies(job.App, source);
            ct.ThrowIfCancellationRequested();
            var backup = settings.RemovalKeepDays > 0;
            (job.SizeAfter, job.BackupPath) = (new FileInfo(temp).Length, backup ? TrackRemover.Hidden(source, job.Id) : null);
            await db.SaveChangesAsync(CancellationToken.None); // known before it's there
            File.Move(temp, output); // never over another file; the original goes only after it
            try
            {
                if (backup) File.Move(source, job.BackupPath!, overwrite: true);
                else File.Delete(source);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                File.Delete(output);
                (job.SizeAfter, job.BackupPath) = (null, null);
                throw;
            }
            foreach (var c in copies) // VENC-15: a copy older than its file doesn't count, but these are still of this one
                try { File.SetLastWriteTimeUtc(c, DateTime.UtcNow); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("Can't touch {Copy}: {Error}", c, e.Message); }
            var encoded = target == "mp4" ? probe.Streams.Where(s => s.Type == "audio" && !Ffmpeg.Mp4Audio.Contains(s.Codec)).Select(s => s.Codec.ToUpperInvariant()).ToList() : [];
            job.Message = encoded.Count > 0 ? $" MP4 can't hold {string.Join(" or ", encoded.Distinct())} sound, so {encoded.Count} audio track{(encoded.Count == 1 ? " is" : "s are")} AAC now." : null;
        }
        finally { File.Delete(temp); }
    }

    /// <summary>Why a file's tracks can't go into the container; null: they can.</summary>
    public static string? Unfit(MediaProbe probe, string target)
    {
        if (probe.Video is not { } video) return "It has no video.";
        if (target != "mp4") return null;
        if (!Ffmpeg.Mp4Video.Contains(video.Codec)) return $"MP4 can't hold its video ({video.Codec}). Use MKV, or encode the file.";
        return probe.Streams.FirstOrDefault(s => s.Type == "subtitle" && !Ffmpeg.TextSubtitles.Contains(s.Codec)) is { } picture
            ? $"MP4 can't hold its picture subtitles ({picture.Codec}). Remove them first, or use MKV." : null;
    }

    /// <summary>What the new file lacks; null: nothing. Sound and subtitles may be written another way, so they are counted; cover, fonts and data don't matter.</summary>
    public static string? Lost(MediaProbe before, MediaProbe after)
    {
        if (!TrackRemover.SameLength(before.Duration, after.Duration))
            return $"its length: {TimeSpan.FromSeconds(after.Duration):h\\:mm\\:ss} instead of {TimeSpan.FromSeconds(before.Duration):h\\:mm\\:ss}";
        if (before.Chapters.Count != after.Chapters.Count) return "its chapters";
        static IEnumerable<(string, int, int)> Pictures(MediaProbe p) => p.Streams.Where(s => s is { Type: "video", Picture: false }).Select(s => (s.Codec, s.Width, s.Height));
        if (!Pictures(before).SequenceEqual(Pictures(after))) return "its video";
        return new[] { "audio", "subtitle" }.FirstOrDefault(t => before.Streams.Count(s => s.Type == t) != after.Streams.Count(s => s.Type == t)) is { } kind ? $"its {kind} tracks" : null;
    }

    /// <summary>VENC-25: puts the original back and deletes the converted file. Returns why it can't, or null.</summary>
    public async Task<string?> Restore(HuntarrDb db, EncodeJob job, CancellationToken ct)
    {
        var (source, output, name) = (job.SourcePath, job.OutputPath!, Path.GetFileName(job.SourcePath));
        if (await db.EncodeJobs.AnyAsync(j => j.Status == EncodeStatus.Running && (j.SourcePath == source || j.SourcePath == output), ct)) return $"{name} is being worked on. Try again when that's done.";
        if (!File.Exists(job.BackupPath)) return $"The original of {name} is gone.";
        if (File.Exists(source)) return $"There is another {name} now, so its original wasn't put back.";
        if (new FileInfo(output) is not { Exists: true } now || now.Length != job.SizeAfter)
            return $"{Path.GetFileName(output)} was changed or replaced since, so its original wasn't put back. If something was removed from it later, restore that first.";
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        JsonObject? known = null;
        var found = await Client(db, job, settings, ct);
        try { if (found is { } f) known = await Record(f.Client, job, settings, output, ct); }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or System.Text.Json.JsonException) { log.LogWarning("{App} didn't say what it knows of {Path}: {Error}", job.App, output, ArrErrors.Describe(e, job.App)); }
        try
        {
            File.Move(job.BackupPath, source);
            try { File.Delete(output); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { File.Move(source, job.BackupPath); throw; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Can't restore {name}: {e.Message} Is its folder mounted read-write?"; }
        (job.Status, job.Message, job.BackupPath) = (EncodeStatus.Restored, "Original restored.", null);
        await db.SaveChangesAsync(CancellationToken.None);
        await Waiting(db, output, source);
        if (found is { } to) _ = Task.Run(() => Tell(to.Client, to.Instance, settings, job, known, source, null), CancellationToken.None);
        return null;
    }

    /// <summary>What else waits to be done to the file is done to it under its new name.</summary>
    private static Task Waiting(HuntarrDb db, string from, string to) =>
        db.EncodeJobs.Where(j => j.SourcePath == from && (j.Status == EncodeStatus.Queued || j.Status == EncodeStatus.Held)).ExecuteUpdateAsync(s => s.SetProperty(j => j.SourcePath, to), CancellationToken.None);

    private async Task<(ArrClient Client, Instance Instance)?> Client(HuntarrDb db, EncodeJob job, GeneralSettings settings, CancellationToken ct) =>
        await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == job.InstanceId && i.DeletedAt == null, ct) is { HasApiKey: true, ApiUrl.Length: > 0 } instance ? (arr.Create(instance, settings), instance) : null;

    /// <summary>What the *arr has on the file at a path (as RnHuntarr sees it); null when it has none there.</summary>
    private static async Task<JsonObject?> Record(ArrClient client, EncodeJob job, GeneralSettings settings, string path, CancellationToken ct) =>
        (await client.Get<List<JsonObject>>(job.App == ArrApp.Radarr ? $"moviefile?movieId={job.ArtistId}" : $"episodefile?seriesId={job.ArtistId}", ct))
            .Find(f => settings.LocalPath(job.App, (string?)f["path"]) == path);

    /// <summary>VENC-26: has the *arr find the file under its new name, gives it back what it knew of the old one, and tells the scan and Plex.</summary>
    // shortcut: what it knew is only in memory: if RnHuntarr stops in this minute, the *arr finds the file by itself later and guesses the quality from its name. Store it with the job if that bites.
    private async Task Tell(ArrClient client, Instance instance, GeneralSettings settings, EncodeJob job, JsonObject? known, string path, long? converted)
    {
        var (movie, media) = (job.App == ArrApp.Radarr, job.ArtistId);
        try
        {
            var command = await client.PostCommand(movie ? new { name = "RescanMovie", movieId = media } : new { name = "RescanSeries", seriesId = media }, CancellationToken.None);
            await client.WaitForCommand(command, 1, 300, CancellationToken.None);
            var now = await Record(client, job, settings, path, CancellationToken.None);
            if (now is not null && known is not null && (int?)now["id"] is { } id && (int?)known["id"] is { } old && id != old)
            {
                var body = new JsonObject { [movie ? "movieFileIds" : "episodeFileIds"] = new JsonArray(id) };
                foreach (var field in (string[])["quality", "languages", "releaseGroup", "sceneName", .. movie ? new[] { "edition" } : []]) body[field] = known[field]?.DeepClone();
                try { await client.Put(movie ? "moviefile/editor" : "episodefile/editor", body, CancellationToken.None); }
                catch (Exception e) { log.LogWarning("{Instance} didn't take the quality of {Path}: {Error}", instance.Name, path, ArrErrors.Describe(e, instance.App)); }
                using var scope = scopes.CreateScope(); // the file's other jobs go by its new number; the page that asked for this one knows the old
                await scope.ServiceProvider.GetRequiredService<HuntarrDb>().EncodeJobs.Where(j => j.InstanceId == job.InstanceId && j.TrackFileId == old && j.Id != job.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.TrackFileId, id));
            }
            if (movie) await LibraryEndpoints.MovieChanged(cache, instance.Id, media);
            else await LibraryEndpoints.SeriesChanged(cache, instance.Id, media, episodes: true);
            if (now is null)
            {
                log.LogWarning("{Instance} hasn't taken {Path} after a rescan", instance.Name, path);
                using var scope = scopes.CreateScope();
                if (converted is { } done) await scope.ServiceProvider.GetRequiredService<HuntarrDb>().EncodeJobs.Where(j => j.Id == done)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.Message, j => j.Message + $" But {instance.App} hasn't taken the new file: look at it there, or restore the original."));
                return;
            }
            await TrackRemover.TellPlex(client, plex, movie, media, job.AlbumId, (int)now["id"]!);
        }
        catch (Exception e)
        {
            log.LogWarning("Couldn't have {Instance} look at {Path}: {Error}", instance.Name, path, ArrErrors.Describe(e, instance.App));
        }
    }
}
