using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;

namespace RnHuntarr.Subtitles;

/// <summary>SUBS-01: a downloaded file without subtitles in the wanted language. <paramref name="Embedded"/>, <paramref name="Local"/> and
/// <paramref name="Audio"/> are language codes ("" in Local: the file's name gives none); Embedded is null when the *arr hasn't analysed the file.
/// <paramref name="Remove"/>: SUBS-07/11: the subtitle or audio languages that aren't English. <paramref name="Tracks"/>: SUBS-16: on the audio list, the audio tracks ffprobe
/// found in the file; null when the scan hasn't read it, so that Audio is only the *arr's word.
/// <paramref name="Original"/>: SUBS-18: the language it was made in, when the *arr says.</summary>
public sealed record MissingSubtitle(int FileId, int MediaId, string Title, int Year, int Season, List<int> Episodes, string? EpisodeTitle, string Name, long Size,
    List<string> Audio, List<string>? Embedded, List<string> Local, List<string>? Remove = null, List<AudioTrack>? Tracks = null, string? Original = null);
/// <summary>Bytes: SUBS-19: about how much of the file it takes; 0 when the file doesn't say.</summary>
public sealed record AudioTrack(string? Language, string Codec, string? Profile, string? Layout, int Channels, string? Title, bool Extra, long Bytes = 0);
/// <summary><paramref name="Checked"/>: files looked at; <paramref name="Unseen"/>: those whose folder RnHuntarr can't see, judged by embedded subtitles only;
/// <paramref name="OpenSubtitles"/>: its API key is set, which movies need. <paramref name="Keep"/>: SUBS-17: the languages that stay;
/// <paramref name="KeepDays"/>: SUBS-20.</summary>
public sealed record MissingSubtitles(int Checked, int Unseen, string? UnseenHelp, bool OpenSubtitles, List<MissingSubtitle> Files, List<string>? Keep = null, int KeepDays = 0);

/// <summary>SUBS-08: the last removal of a file's non-English subtitles or audio. Progress: 0 to 1, while it runs.</summary>
public sealed record SubtitleRemoval(int FileId, EncodeStatus Status, double? Progress, string? Error);
public sealed record RemoveBody(List<int>? FileIds);

/// <summary>The ids subtitle sites know a show or movie by.</summary>
public sealed record MediaIds(int TvdbId = 0, int TmdbId = 0, string? ImdbId = null);

/// <summary>SUBS-01..03, 07, 08, 11: the Missing Subs, Non-EN Subs and Non-EN Audio tabs of a Sonarr or Radarr library, and fetching a subtitle for a file.</summary>
public static class SubtitleEndpoints
{
    internal sealed record Item(int FileId, int MediaId, string Title, int Year, int Season, List<int> Episodes, string? EpisodeTitle, string? Path, long Size, RadarrMediaInfo? Media, string? Original);

    public static void MapSubtitleEndpoints(this IEndpointRouteBuilder app)
    {
        // The *arrs' answers come from the cache, which imports and deletions refresh (CACHE-05).
        app.MapGet("/api/instances/{id:guid}/missing-subtitles", (Guid id, string? language, bool? refresh, bool? changed, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, Media.MediaScanner scanner, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (SubtitleFiles.Code(language) is not { } wanted) return UnknownLanguage();
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                // SUBS-05: the last list at once, always stale, so the UI has it checked again (CACHE-14): that finds subtitles added since.
                var read = await cache.Get(instance, Key(wanted), refresh == true, t => Check(client, instance, cache, scanner, s, wanted, refresh == true && changed != true, t), ct,
                    freshFor: TimeSpan.Zero);
                read.Describe(response);
                return Results.Ok(read.Value with { OpenSubtitles = s.HasOpenSubtitlesApiKey });
            }));

        foreach (var kind in new[] { EncodeJob.Subtitles, EncodeJob.Audio })
        {
            // SUBS-07/11: the files with subtitles or audio that aren't English, listed and kept as those above.
            app.MapGet($"/api/instances/{{id:guid}}/non-english-{kind}", (Guid id, bool? refresh, bool? changed, HttpResponse response, HuntarrDb db, ArrClientFactory arr,
                    ArrCache cache, Media.MediaScanner scanner, CancellationToken ct) =>
                LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
                {
                    if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                    var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                    var keep = SubtitleFiles.Kept(s.KeepLanguages);
                    var read = await cache.Get(instance, TrackRemover.ListKey(kind, keep), refresh == true, t => Check(client, instance, cache, scanner, s, null, refresh == true && changed != true, t, audio: kind == EncodeJob.Audio, keep), ct,
                        freshFor: TimeSpan.Zero);
                    read.Describe(response);
                    return Results.Ok(read.Value with { Keep = keep, KeepDays = s.RemovalKeepDays });
                }));

            // SUBS-08: queues files to have them removed, in the background; the list below says how far they are. The UI asks first.
            app.MapPost($"/api/instances/{{id:guid}}/non-english-{kind}/remove", (Guid id, RemoveBody body, HuntarrDb db, ArrClientFactory arr, Encoder encoder, CancellationToken ct) =>
                LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
                {
                    if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                    if (body.FileIds is not { Count: > 0 } ids) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file_ids"] = ["Required."] });
                    var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                    var files = await Files(s, client, instance.App, ids, ct);
                    return Results.Ok(new { Queued = await encoder.EnqueueRemovals(db, id, instance.App, kind, SubtitleFiles.Kept(s.KeepLanguages), files, ct) });
                }));
            app.MapGet($"/api/instances/{{id:guid}}/non-english-{kind}/removals", (Guid id, HuntarrDb db, Encoder encoder, TimeProvider clock, CancellationToken ct) => Jobs(id, kind, db, encoder, clock, ct));
        }

        // SUBS-02/03: finds a subtitle and saves it beside the video. 404: no source has one. Errors say whether to stop fetching others.
        app.MapPost("/api/instances/{id:guid}/videofiles/{fileId:int}/subtitles", (Guid id, int fileId, string? language, HttpContext ctx, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, Media.MediaScanner scanner, Plex.PlexArt plex, SubtitleSources sources, ILogger<SubtitleSources> log, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (SubtitleFiles.Code(language) is not { } wanted) return UnknownLanguage();
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var (video, refused) = await Look(ctx, client, instance, s, fileId, ct);
                if (video is null) return refused!;
                var (path, season, episodes, ids) = (video.Path, video.Season, video.Episodes, video.Ids);
                try
                {
                    var release = $"{Path.GetFileNameWithoutExtension(path)} {video.Scene} {video.Quality} {(string.IsNullOrEmpty(video.Group) ? "" : $"-{video.Group}")}";
                    // no source has one subtitle for several episodes, unless someone timed it for this very file
                    var found = await sources.Find(instance.App, new(wanted, ids.TvdbId, ids.TmdbId, ids.ImdbId, season, episodes.Count == 1 ? episodes[0] : null, release,
                        await SubtitleFiles.Hash(path, ct), ExactOnly: instance.App == ArrApp.Sonarr && episodes.Count != 1), s, ct);
                    if (found is null) return Results.Json(new { error = "No subtitle found." }, statusCode: StatusCodes.Status404NotFound);
                    var name = await SubtitleFiles.Save(path, wanted, found.HearingImpaired, found.Text, ct);
                    log.LogInformation("Saved {Name} from {Source} ({Match} match)", name, found.Source, found.Match);
                    return Results.Ok(new { Name = name, found.Source, found.Match, Plex = await Saved(instance, fileId, video, wanted, scanner, cache, plex, ct) });
                }
                catch (SubtitleException e)
                {
                    log.LogWarning("No subtitle for {File}: {Reason}", Path.GetFileName(path), e.Message);
                    return Error(e.Message, e.Stop);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.LogWarning(e, "Couldn't save a subtitle for {File}", Path.GetFileName(path));
                    return Error("The subtitle couldn't be saved beside the video: the disk refused, or a file with its name is already there.", stop: false);
                }
            }));

        // SUBS-23: a subtitle file somebody has, sent as it is. Its name here is made from the video's, never from the sender's.
        app.MapPost("/api/instances/{id:guid}/videofiles/{fileId:int}/subtitles/file", (Guid id, int fileId, string? language, HttpContext ctx, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, Media.MediaScanner scanner, Plex.PlexArt plex, ILogger<SubtitleSources> log, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (SubtitleFiles.Code(language) is not { } wanted) return UnknownLanguage();
                using var sent = new MemoryStream();
                var buffer = new byte[64 * 1024];
                for (int n; (n = await ctx.Request.Body.ReadAsync(buffer, ct)) > 0; sent.Write(buffer, 0, n))
                    if (sent.Length + n > MaxFile) return Error($"This file is too large for a subtitle: at most {MaxFile / 1024 / 1024} MB.", stop: true);
                if (SubtitleFiles.Text(sent.ToArray(), wanted) is not { } text) return Error("This isn't an SRT subtitle file.", stop: true);
                var (video, refused) = await Look(ctx, client, instance, await db.GeneralSettings.AsNoTracking().SingleAsync(ct), fileId, ct);
                if (video is null) return refused!;
                try
                {
                    var name = await SubtitleFiles.Save(video.Path, wanted, false, text, ct, beside: true);
                    log.LogInformation("Saved {Name}, which {User} sent", name, Auth.Account(ctx)?.Username ?? "an account");
                    return Results.Ok(new { Name = name, Plex = await Saved(instance, fileId, video, wanted, scanner, cache, plex, ct) });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.LogWarning(e, "Couldn't save a subtitle for {File}", Path.GetFileName(video.Path));
                    return Error("The subtitle couldn't be saved beside the video: the disk refused, or there are too many in this language already.", stop: false);
                }
            }));
    }

    /// <summary>The files with these ids, without those deleted or upgraded since the list was made.</summary>
    internal static async Task<IEnumerable<VideoFile>> Files(GeneralSettings s, ArrClient client, ArrApp app, List<int> ids, CancellationToken ct)
    {
        ids = [.. ids.Distinct()];
        var files = new VideoFile?[ids.Count];
        await Parallel.ForAsync(0, ids.Count, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (i, token) =>
        {
            try { files[i] = await VideoEndpoints.File(s, client, app, ids[i], token); }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { }
        });
        return files.OfType<VideoFile>();
    }

    /// <summary>The last job of a kind for each file of an instance.</summary>
    internal static async Task<IEnumerable<SubtitleRemoval>> Jobs(Guid id, string kind, HuntarrDb db, Encoder encoder, TimeProvider clock, CancellationToken ct)
    {
        // shortcut: a file that's done is told for 10 minutes, to keep it off a list the *arr hasn't read it again for; an *arr that takes longer shows it once more.
        var since = clock.GetUtcNow().UtcDateTime.AddMinutes(-10);
        var jobs = await db.EncodeJobs.AsNoTracking().Where(j => j.InstanceId == id && j.Format == kind && (j.Status != EncodeStatus.Done || j.FinishedAt > since))
            .OrderByDescending(j => j.Id).Select(j => new { j.Id, j.TrackFileId, j.Status, j.Message }).ToListAsync(ct);
        return jobs.DistinctBy(j => j.TrackFileId).Where(j => j.Status != EncodeStatus.Cancelled)
            .Select(j => new SubtitleRemoval(j.TrackFileId, j.Status, encoder.ProgressOf(j.Id), j.Status == EncodeStatus.Failed ? j.Message : null));
    }

    /// <summary>SUBS-23: the largest file taken; a long film's is about 200 KB.</summary>
    public const int MaxFile = 5 * 1024 * 1024;

    private sealed record Video(string Path, string? Scene, string? Group, string? Quality, int Season, List<int> Episodes, MediaIds Ids, int Media);

    /// <summary>The file a subtitle is for, or why none can be saved beside it.</summary>
    private static async Task<(Video? Video, IResult? Refused)> Look(HttpContext ctx, ArrClient client, Instance instance, GeneralSettings s, int fileId, CancellationToken ct)
    {
        Video video;
        if (instance.App == ArrApp.Sonarr)
        {
            var f = await client.Get<SonarrEpisodeFile>($"episodefile/{fileId}", ct);
            var held = await client.Get<List<SonarrEpisode>>($"episode?episodeFileId={fileId}", ct);
            video = new(s.LocalPath(instance.App, f.Path) ?? "", f.SceneName, f.ReleaseGroup, f.Quality?.Quality?.Name, f.SeasonNumber, held.ConvertAll(e => e.EpisodeNumber),
                await client.Get<MediaIds>($"series/{f.SeriesId}", ct), f.SeriesId);
        }
        else
        {
            var f = await client.Get<RadarrMovieFile>($"moviefile/{fileId}", ct);
            video = new(s.LocalPath(instance.App, f.Path) ?? "", f.SceneName, f.ReleaseGroup, f.Quality?.Quality?.Name, 0, [], await client.Get<MediaIds>($"movie/{f.MovieId}", ct), f.MovieId);
        }
        if (!File.Exists(video.Path)) return (null, Error(UserAccess.Message(ctx, $"RnHuntarr can't see this file. {VideoEndpoints.NotFound(instance.App)}", UserAccess.FileGone), stop: false));
        if (!EncodingEndpoints.Writable(Path.GetDirectoryName(video.Path)!))
            return (null, Error(UserAccess.Message(ctx, $"RnHuntarr can't write to {Path.GetDirectoryName(video.Path)}: mount the folder read-write (without :ro) to save subtitles there.",
                "The server may not save subtitles beside this video. Tell the person who runs it."), stop: true));
        return (video, null);
    }

    /// <summary>Tells the scan, the Missing Subs list and Plex about a new one. Returns whether Plex took it (SUBS-06).</summary>
    private static async Task<bool?> Saved(Instance i, int fileId, Video video, string language, Media.MediaScanner scanner, ArrCache cache, Plex.PlexArt plex, CancellationToken ct)
    {
        await scanner.Rescan(i.Id, new(fileId, video.Media, video.Season, video.Path)); // before the list is made again
        if ((await cache.Values<MissingSubtitles>(i.Id, [Key(language)], ct)).GetValueOrDefault(Key(language)) is { } last) // SUBS-05: off the list
            await cache.Put(i.Id, Key(language), last with { Files = [.. last.Files.Where(f => f.FileId != fileId)] });
        var movie = i.App == ArrApp.Radarr;
        return await plex.SubtitlesChanged(movie, movie ? video.Ids.TmdbId : video.Ids.TvdbId, video.Season, video.Episodes);
    }

    private static IResult Error(string error, bool stop) => Results.Json(new { error, stop }, statusCode: StatusCodes.Status409Conflict);
    private static IResult UnknownLanguage() => Results.ValidationProblem(new Dictionary<string, string[]> { ["language"] = ["Unknown language."] });

    private static string Key(string language) => $"subtitles/{language}";

    /// <summary>SUBS-01: goes through the library's files and their folders, for those without subtitles in a language, or (null) SUBS-07: with any but those to <paramref name="keep"/>, or
    /// (<paramref name="audio"/>) SUBS-11: with audio in one of those and in another language. SCAN-06: what the scan knows of a file is used; the others are
    /// judged by the *arr's media info and a look in their folder. <paramref name="refresh"/>: every folder is looked in.</summary>
    private static async Task<MissingSubtitles> Check(ArrClient client, Instance instance, ArrCache cache, Media.MediaScanner scanner, GeneralSettings s, string? wanted, bool refresh, CancellationToken ct, bool audio = false, List<string>? keep = null)
    {
        // A show or a movie folder at a time, keeping only what misses subtitles: a big library's episodes don't all fit in a small container.
        var missing = new ConcurrentBag<MissingSubtitle>();
        var languages = new ConcurrentDictionary<string, List<string>>(); // most files have the same few: one list each
        List<string> Codes(string? list) => languages.GetOrAdd(list ?? "", SubtitleFiles.All);
        int seen = 0, unseen = 0;
        var known = await scanner.All(instance.Id, ct);
        var beside = new ConcurrentBag<(int File, List<SubtitleFiles.Local> Local)>(); // found by this look, not by the scan

        // What a file has, and whether it belongs on the list.
        (bool Listed, List<string> Spoken, List<string>? Embedded, List<string>? Remove) Judge(Media.MediaScanner.Known? file, RadarrMediaInfo? media, List<SubtitleFiles.Local> local)
        {
            var embedded = file?.Subtitles is { } inside ? Codes(inside) : media is null ? null : Codes(media.Subtitles);
            var heard = Codes(file?.Audio ?? media?.AudioLanguages);
            var spoken = file is { Extra.Count: > 0 } ? [.. heard.Union(file.Extra)] : heard;
            List<string>? remove = wanted is not null ? null
                : audio ? heard.Exists(keep!.Contains) ? [.. spoken.Where(l => SubtitleFiles.Unwanted(l, keep!))] : []
                : [.. (embedded ?? []).Where(l => SubtitleFiles.Unwanted(l, keep!)).Concat(local.Where(l => SubtitleFiles.Unwanted(l, keep!)).Select(l => l.Language!)).Distinct()];
            return (remove is null ? embedded?.Contains(wanted!) != true && !local.Any(l => l.Language == wanted && !l.Forced) : remove.Count > 0, spoken, embedded, remove);
        }
        void Look(IEnumerable<Item> items)
        {
            // a season's files share a folder: it's listed once, and only for a file that needs it
            foreach (var folder in items.Where(i => i.Path is not null).Select(i => (Item: i, Path: s.LocalPath(instance.App, i.Path)!)).GroupBy(f => Path.GetDirectoryName(f.Path) ?? ""))
            {
                var names = new Lazy<List<string>?>(() => SubtitleFiles.In(folder.Key));
                foreach (var (i, path) in folder)
                {
                    Interlocked.Increment(ref seen);
                    var file = known.GetValueOrDefault(i.FileId);
                    var local = file?.Beside;
                    if (file is null || refresh)
                    {
                        if (names.Value is null) Interlocked.Increment(ref unseen);
                        else
                        {
                            var now = SubtitleFiles.For(path, names.Value);
                            if (local is not null && !now.SequenceEqual(local)) beside.Add((i.FileId, now));
                            local = now;
                        }
                    }
                    local ??= [];
                    var (listed, spoken, embedded, remove) = Judge(file, i.Media, local);
                    if (listed)
                        missing.Add(new(i.FileId, i.MediaId, i.Title, i.Year, i.Season, i.Episodes, i.EpisodeTitle, Path.GetFileName(path), file?.Size ?? i.Size,
                            spoken, embedded, [.. local.Where(l => wanted is null || !l.Forced).Select(l => l.Language ?? "").Distinct()], remove, Original: wanted is null ? SubtitleFiles.Code(i.Original?.Split(" (")[0]) : null));
                }
            }
        }
        if (instance.App == ArrApp.Sonarr)
        {
            // A show whose files are all known (their sizes add up to Sonarr's) and none of them listed needn't have its episodes read: that's most of them.
            var shows = known.Values.ToLookup(f => f.MediaId);
            await Episodes(client, instance, cache, refresh, show =>
            {
                var files = shows[show.Id].ToList();
                if (refresh || files.Count == 0 || files.Sum(f => f.Size) != show.Statistics?.SizeOnDisk || files.Exists(f => f.Subtitles is null || Judge(f, null, f.Beside).Listed)) return true;
                seen += files.Count;
                return false;
            }, Look, ct);
        }
        else
            // some folders at a time: a network share is slow
            Parallel.ForEach((await Movies(client, instance, cache, refresh, ct)).GroupBy(m => Path.GetDirectoryName(m.Path) ?? ""),
                new ParallelOptions { MaxDegreeOfParallelism = Folders, CancellationToken = ct }, Look);
        var tracks = audio ? await scanner.AudioTracks(instance.Id, [.. missing.Where(m => known.GetValueOrDefault(m.FileId)?.Audio is not null).Select(m => m.FileId)], ct) : [];
        foreach (var (file, local) in beside) await scanner.PutBeside(instance.Id, file, local, ct);
        return new(seen, unseen, unseen > 0 ? VideoEndpoints.NotFound(instance.App) : null, s.HasOpenSubtitlesApiKey,
            [.. missing.Select(m => tracks.TryGetValue(m.FileId, out var found) ? m with { Tracks = found } : m).OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Season).ThenBy(m => m.Episodes.FirstOrDefault())]);
    }

    internal static async Task<List<Item>> Movies(ArrClient client, Instance instance, ArrCache cache, bool refresh, CancellationToken ct) =>
        [.. (await LibraryEndpoints.AllMovies(cache, instance, client, refresh, ct)).Value.Where(m => m.MovieFile is not null)
            .Select(m => new Item(m.MovieFile!.Id, m.Id, m.Title, m.Year, 0, [], null, m.MovieFile.Path, m.MovieFile.Size, m.MovieFile.MediaInfo, m.OriginalLanguage?.Name))];

    private const int Folders = 8;

    /// <summary>Hands the episode files of every show that's <paramref name="needed"/> to <paramref name="use"/>, some shows at once. Sonarr lists them per show only, so that's two calls per
    /// show the first time, for a few shows at once.</summary>
    internal static async Task Episodes(ArrClient client, Instance instance, ArrCache cache, bool refresh, Func<SonarrSeries, bool> needed, Action<IEnumerable<Item>> use, CancellationToken ct)
    {
        var shows = (await LibraryEndpoints.AllSeries(cache, instance, client, refresh, ct)).Value.Where(s => s.Statistics is null or { EpisodeFileCount: > 0 }).Where(needed).ToList();
        var stored = refresh ? [] : await cache.States(instance.Id, "episodes/", ct);
        var known = shows.Where(s => stored.ContainsKey($"episodes/{s.Id}")).ToList();
        var ask = new ConcurrentBag<SonarrSeries>(shows.Except(known));
        await Parallel.ForEachAsync(known.Chunk(25), new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (some, token) =>
        {
            var reads = await cache.Values<SonarrEpisodesIn>(instance.Id, [.. some.Select(s => $"episodes/{s.Id}")], token);
            Parallel.ForEach(some, new ParallelOptions { MaxDegreeOfParallelism = Folders / 2, CancellationToken = token }, show =>
            {
                if (reads.TryGetValue($"episodes/{show.Id}", out var read)) Use(show, read);
                else ask.Add(show); // changed just now, or unreadable
            });
        });
        await Parallel.ForEachAsync(ask, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (show, token) =>
            Use(show, (await LibraryEndpoints.Episodes(cache, instance, client, show.Id, refresh, token)).Value));

        void Use(SonarrSeries show, SonarrEpisodesIn read)
        {
            var held = read.Episodes.Where(e => e.HasFile).ToLookup(e => e.EpisodeFileId);
            use(read.Files.Select(f =>
            {
                var episodes = held[f.Id].OrderBy(e => e.EpisodeNumber).ToList();
                return new Item(f.Id, show.Id, show.Title, show.Year, f.SeasonNumber, [.. episodes.Select(e => e.EpisodeNumber)], episodes.FirstOrDefault()?.Title, f.Path, f.Size, f.MediaInfo, show.OriginalLanguage?.Name);
            }));
        }
    }
}
