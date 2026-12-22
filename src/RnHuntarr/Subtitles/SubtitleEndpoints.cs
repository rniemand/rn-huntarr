using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Transcode;

namespace RnHuntarr.Subtitles;

/// <summary>SUBS-01: a downloaded file without subtitles in the wanted language. <paramref name="Embedded"/>, <paramref name="Local"/> and
/// <paramref name="Audio"/> are language codes ("" in Local: the file's name gives none); Embedded is null when the *arr hasn't analysed the file.</summary>
public sealed record MissingSubtitle(int FileId, int MediaId, string Title, int Year, int Season, List<int> Episodes, string? EpisodeTitle, string Name, long Size,
    List<string> Audio, List<string>? Embedded, List<string> Local);
/// <summary><paramref name="Checked"/>: files looked at; <paramref name="Unseen"/>: those whose folder RnHuntarr can't see, judged by embedded subtitles only;
/// <paramref name="OpenSubtitles"/>: its API key is set, which movies need.</summary>
public sealed record MissingSubtitles(int Checked, int Unseen, string? UnseenHelp, bool OpenSubtitles, List<MissingSubtitle> Files);

/// <summary>SUBS-01..03: the Missing Subs tab of a Sonarr or Radarr library, and fetching a subtitle for a file.</summary>
public static class SubtitleEndpoints
{
    /// <summary>The ids subtitle sites know a show or movie by.</summary>
    private sealed record MediaIds(int TvdbId = 0, int TmdbId = 0, string? ImdbId = null);
    private sealed record Item(int FileId, int MediaId, string Title, int Year, int Season, List<int> Episodes, string? EpisodeTitle, string? Path, long Size, RadarrMediaInfo? Media);

    public static void MapSubtitleEndpoints(this IEndpointRouteBuilder app)
    {
        // The *arrs' answers come from the cache, which imports and deletions refresh (CACHE-05); the folders are read each time.
        app.MapGet("/api/instances/{id:guid}/missing-subtitles", (Guid id, string? language, bool? refresh, HuntarrDb db, ArrClientFactory arr,
                ArrCache cache, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (SubtitleFiles.Code(language) is not { } wanted) return UnknownLanguage();
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var items = instance.App == ArrApp.Sonarr ? await Episodes(client, instance, cache, refresh == true, ct) : await Movies(client, instance, cache, refresh == true, ct);
                var files = items.Where(i => i.Path is not null).Select(i => (Item: i, Path: s.LocalPath(instance.App, i.Path)!)).ToList();
                // a season's files share a folder: each is listed once, some at a time (a network share is slow)
                var folders = files.Select(f => Path.GetDirectoryName(f.Path) ?? "").Distinct().AsParallel().WithDegreeOfParallelism(8)
                    .ToDictionary(d => d, SubtitleFiles.In);
                var missing = new List<MissingSubtitle>();
                var unseen = 0;
                foreach (var (i, path) in files)
                {
                    var names = folders[Path.GetDirectoryName(path) ?? ""];
                    if (names is null) unseen++;
                    var local = SubtitleFiles.For(path, names ?? []);
                    var embedded = i.Media is null ? null : SubtitleFiles.All(i.Media.Subtitles);
                    if (embedded?.Contains(wanted) == true || local.Any(l => l.Language == wanted && !l.Forced)) continue;
                    missing.Add(new(i.FileId, i.MediaId, i.Title, i.Year, i.Season, i.Episodes, i.EpisodeTitle, Path.GetFileName(path), i.Size,
                        SubtitleFiles.All(i.Media?.AudioLanguages), embedded, [.. local.Where(l => !l.Forced).Select(l => l.Language ?? "").Distinct()]));
                }
                return Results.Ok(new MissingSubtitles(files.Count, unseen, unseen > 0 ? VideoEndpoints.NotFound(instance.App) : null, s.HasOpenSubtitlesApiKey,
                    [.. missing.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Season).ThenBy(m => m.Episodes.FirstOrDefault())]));
            }));

        // SUBS-02/03: finds a subtitle and saves it beside the video. 404: no source has one. Errors say whether to stop fetching others.
        app.MapPost("/api/instances/{id:guid}/videofiles/{fileId:int}/subtitles", (Guid id, int fileId, string? language, HttpContext ctx, HuntarrDb db, ArrClientFactory arr,
                SubtitleSources sources, ILogger<SubtitleSources> log, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (instance.App is not (ArrApp.Sonarr or ArrApp.Radarr)) return Results.NotFound();
                if (SubtitleFiles.Code(language) is not { } wanted) return UnknownLanguage();
                var s = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                string? path, scene, group, quality;
                MediaIds ids;
                int season = 0, episodes = 1;
                int? episode = null;
                if (instance.App == ArrApp.Sonarr)
                {
                    var f = await client.Get<SonarrEpisodeFile>($"episodefile/{fileId}", ct);
                    (path, scene, group, quality, season) = (f.Path, f.SceneName, f.ReleaseGroup, f.Quality?.Quality?.Name, f.SeasonNumber);
                    var held = await client.Get<List<SonarrEpisode>>($"episode?episodeFileId={fileId}", ct);
                    (episodes, episode) = (held.Count, held.Count == 1 ? held[0].EpisodeNumber : null);
                    ids = await client.Get<MediaIds>($"series/{f.SeriesId}", ct);
                }
                else
                {
                    var f = await client.Get<RadarrMovieFile>($"moviefile/{fileId}", ct);
                    (path, scene, group, quality) = (f.Path, f.SceneName, f.ReleaseGroup, f.Quality?.Quality?.Name);
                    ids = await client.Get<MediaIds>($"movie/{f.MovieId}", ct);
                }
                path = s.LocalPath(instance.App, path);
                if (path is null || !File.Exists(path)) return Error(UserAccess.Message(ctx, $"RnHuntarr can't see this file. {VideoEndpoints.NotFound(instance.App)}", UserAccess.FileGone), stop: false);
                if (!EncodingEndpoints.Writable(Path.GetDirectoryName(path)!))
                    return Error(UserAccess.Message(ctx, $"RnHuntarr can't write to {Path.GetDirectoryName(path)}: mount the folder read-write (without :ro) to save subtitles there.",
                        "The server may not save subtitles beside this video. Tell the person who runs it."), stop: true);
                try
                {
                    var release = $"{Path.GetFileNameWithoutExtension(path)} {scene} {quality} {(string.IsNullOrEmpty(group) ? "" : $"-{group}")}";
                    // no source has one subtitle for several episodes, unless someone timed it for this very file
                    var found = await sources.Find(instance.App, new(wanted, ids.TvdbId, ids.TmdbId, ids.ImdbId, season, episode, release,
                        await SubtitleFiles.Hash(path, ct), ExactOnly: episodes != 1), s, ct);
                    if (found is null) return Results.Json(new { error = "No subtitle found." }, statusCode: StatusCodes.Status404NotFound);
                    var name = await SubtitleFiles.Save(path, wanted, found.HearingImpaired, found.Text, ct);
                    log.LogInformation("Saved {Name} from {Source} ({Match} match)", name, found.Source, found.Match);
                    return Results.Ok(new { Name = name, found.Source, found.Match });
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
    }

    private static IResult Error(string error, bool stop) => Results.Json(new { error, stop }, statusCode: StatusCodes.Status409Conflict);
    private static IResult UnknownLanguage() => Results.ValidationProblem(new Dictionary<string, string[]> { ["language"] = ["Unknown language."] });

    private static async Task<List<Item>> Movies(ArrClient client, Instance instance, ArrCache cache, bool refresh, CancellationToken ct) =>
        [.. (await cache.Get(instance, "movies", refresh, t => client.Get<List<RadarrMovieIn>>("movie", t), ct)).Value.Where(m => m.MovieFile is not null)
            .Select(m => new Item(m.MovieFile!.Id, m.Id, m.Title, m.Year, 0, [], null, m.MovieFile.Path, m.MovieFile.Size, m.MovieFile.MediaInfo))];

    /// <summary>Every episode file. Sonarr lists them per show only, so that's a call per show the first time, a few at once.</summary>
    private static async Task<List<Item>> Episodes(ArrClient client, Instance instance, ArrCache cache, bool refresh, CancellationToken ct)
    {
        var shows = (await cache.Get(instance, "series", refresh, t => client.Get<List<SonarrSeries>>("series", t), ct)).Value;
        var items = new ConcurrentBag<Item>();
        await Parallel.ForEachAsync(shows.Where(s => s.Statistics is null or { EpisodeFileCount: > 0 }), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (show, token) =>
        {
            var read = (await LibraryEndpoints.Episodes(cache, instance, client, show.Id, refresh, token)).Value;
            var held = read.Episodes.Where(e => e.HasFile).ToLookup(e => e.EpisodeFileId);
            foreach (var f in read.Files)
            {
                var episodes = held[f.Id].OrderBy(e => e.EpisodeNumber).ToList();
                items.Add(new(f.Id, show.Id, show.Title, show.Year, f.SeasonNumber, [.. episodes.Select(e => e.EpisodeNumber)], episodes.FirstOrDefault()?.Title, f.Path, f.Size, f.MediaInfo));
            }
        });
        return [.. items];
    }
}
