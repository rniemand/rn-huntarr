using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Subtitles;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

/// <summary>MEDIA-78: reads the subtitles of the files the media scan knows, one at a time and only while the setting is on: those inside a video need the whole file read.</summary>
public sealed class LineIndexer(IServiceScopeFactory scopes, Ffmpeg ffmpeg, WatchSessions sessions, SpokenLines lines, TimeProvider clock, IConfiguration config, BackgroundJobs jobs, ILogger<LineIndexer> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan After = TimeSpan.FromMinutes(4), Timeout = TimeSpan.FromMinutes(30);
    public TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(1);

    private sealed record Item(Guid InstanceId, int FileId, int MediaId, string Path, long Size, long ModifiedMs, string Inside, string Beside)
    {
        public bool None => Inside == "" && Beside == "[]";
        /// <summary>What it depends on: once this is another, it is read again.</summary>
        public string Sign(string languages) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Size} {ModifiedMs} {Beside} {languages}")))[..24];
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("LINES_BACKGROUND", true)) return;
        try
        {
            await jobs.Wait(BackgroundJobs.Lines, After, ct);
            while (true)
            {
                try { await jobs.Run(BackgroundJobs.Lines, () => Pass(ct), ct); }
                catch (Win32Exception) { log.LogWarning("ffmpeg isn't installed, so subtitles can't be read to find scenes. RnHuntarr's Docker image has it."); }
                catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Reading the subtitles to find scenes failed; trying again later"); }
                await jobs.Wait(BackgroundJobs.Lines, Interval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Every file that wasn't read yet, or has changed. Returns how many it read.</summary>
    public async Task<int> Pass(CancellationToken ct)
    {
        if (!await On(ct)) return 0;
        var kept = await Use(db => db.GeneralSettings.Select(s => s.KeepLanguages).SingleAsync(ct));
        var languages = SubtitleFiles.Kept(kept);
        var files = await Use(db => db.MediaFiles.AsNoTracking().Where(f => f.Error == null)
            .Select(f => new Item(f.InstanceId, f.FileId, f.MediaId, f.Path, f.Size, f.ModifiedMs, f.SubtitleLanguages, f.SubtitleFiles)).ToListAsync(ct));
        var known = lines.Known();
        foreach (var (instance, file) in known.Keys.Except(files.Select(f => (f.InstanceId, f.FileId)))) lines.Forget(instance, file);
        var sign = string.Join(',', languages);
        var fresh = files.Where(f => known.GetValueOrDefault((f.InstanceId, f.FileId)) != f.Sign(sign)).OrderBy(f => f.Beside == "[]").ToList(); // a file beside the video takes no time
        var (done, read) = (0, 0);
        foreach (var f in fresh)
        {
            jobs.Progress(BackgroundJobs.Lines, done++, fresh.Count);
            List<(string?, List<SpokenLines.Cue>)> tracks = [];
            if (!f.None)
            {
                while (sessions.Converting) await Task.Delay(TimeSpan.FromSeconds(10), clock, ct); // someone is watching
                if (!File.Exists(f.Path)) continue; // perhaps only a disk that isn't mounted
                if (!await On(ct)) return read; // turned off meanwhile
                tracks = await Read(f.Path, languages, ct);
                read++;
                await Task.Delay(Pause, clock, ct);
            }
            lines.Put(f.InstanceId, f.MediaId, f.FileId, f.Sign(sign), tracks);
        }
        if (read > 0) log.LogInformation("Read the subtitles of {Files} files to find scenes", read);
        return read;
    }

    /// <summary>One full text subtitle for each of the languages, or without those any; none when they can't be read: not again until the file changes.</summary>
    private async Task<List<(string?, List<SpokenLines.Cue>)>> Read(string path, List<string> languages, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        var found = new List<(string?, List<SpokenLines.Cue>)>();
        try
        {
            var all = WatchSubtitle.Of(path, await ffmpeg.Probe(path, limit.Token), SubtitleFiles.In(Path.GetDirectoryName(path)!) ?? [])
                .Where(t => !t.Picture && !t.Forced).OrderBy(t => t.Stream is not null).ThenBy(t => t.Sdh).ToList();
            foreach (var track in languages.Select(l => all.Find(t => t.Language == l)).OfType<WatchSubtitle>().DefaultIfEmpty(all.FirstOrDefault()!))
                if (track is not null)
                    try { found.Add((track.Language, SpokenLines.Read(await sessions.Words(track, limit.Token)))); }
                    catch (Exception e) when (e is EncodeException or IOException or UnauthorizedAccessException) { log.LogDebug("Can't read {Label} of {Path}: {Reason}", track.Label, path, e.Message); }
        }
        catch (EncodeException e) { log.LogDebug("Can't read {Path}: {Reason}", path, e.Message); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { log.LogWarning("Reading the subtitles of {Path} took too long", path); }
        return found;
    }

    private Task<bool> On(CancellationToken ct) => Use(db => db.GeneralSettings.Select(s => s.FindLines).SingleAsync(ct));
    private async Task<T> Use<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = scopes.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

}

/// <summary>MEDIA-78: the scenes where something is said.</summary>
public static class LineEndpoints
{
    /// <summary>At: seconds into the video, just before it is said; Text: with what is said around it.</summary>
    public sealed record Moment(double At, string Text);
    public sealed record SceneOut(string App, Guid InstanceId, int MediaId, int ItemId, string Title, string? Detail, string? Poster, List<Moment> Moments);
    private const int MostScenes = 20, MostMoments = 3;

    public static void MapLineEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/media/lines", async ([FromQuery] string? q, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, SpokenLines lines, CancellationToken ct) =>
        {
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var scenes = new List<SceneOut>();
            if (!settings.FindLines) return scenes;
            List<SpokenLines.Found> hits;
            try { hits = lines.Search(SpokenLines.Words(q), 400); }
            catch (SqliteException e) { ctx.RequestServices.GetRequiredService<ILogger<LineIndexer>>().LogWarning("Can't search the subtitles: {Reason}", e.Message); return scenes; }
            var instances = await db.Instances.AsNoTracking().Where(i => i.DeletedAt == null && i.Enabled).ToDictionaryAsync(i => i.Id, ct);
            var away = new HashSet<Guid>(); // whose app doesn't answer
            foreach (var file in hits.GroupBy(h => (h.InstanceId, h.MediaId, h.FileId))) // in the order they were found
            {
                if (scenes.Count == MostScenes) break;
                if (!instances.TryGetValue(file.Key.InstanceId, out var i) || away.Contains(i.Id)) continue;
                var client = arr.Create(i, settings);
                var moments = file.Take(MostMoments).OrderBy(h => h.At).Select(h => new Moment(Math.Max(0, h.At - 2), h.Text)).ToList();
                try
                {
                    // these leave out what is above the account's age limit (USERS-36)
                    if (i.App == ArrApp.Radarr)
                    {
                        if ((await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Find(m => m.Id == file.Key.MediaId) is { HasFile: true } m)
                            scenes.Add(new("radarr", i.Id, m.Id, m.Id, m.Title, m.Year > 0 ? $"{m.Year}" : null, SearchIndex.Cover(i.Id, m.Images, "poster"), moments));
                    }
                    else if ((await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Find(s => s.Id == file.Key.MediaId) is { } s
                        && (await LibraryEndpoints.Episodes(cache, i, client, s.Id, false, ct)).Value.Episodes.Find(e => e.HasFile && e.EpisodeFileId == file.Key.FileId) is { } e)
                        scenes.Add(new("sonarr", i.Id, s.Id, e.Id, s.Title, $"{WatchEndpoints.Code(e.SeasonNumber, e.EpisodeNumber)}{(string.IsNullOrEmpty(e.Title) ? "" : $" · {e.Title}")}", SearchIndex.Cover(i.Id, s.Images, "poster"), moments));
                }
                catch (Exception) when (!ct.IsCancellationRequested) { away.Add(i.Id); }
            }
            return scenes;
        });
}
