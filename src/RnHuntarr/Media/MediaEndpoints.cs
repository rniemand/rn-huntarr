using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

/// <summary>MEDIA-04/09: a movie or show with something to play; Unwatched: a show's episodes, Position and Duration: a movie's place.</summary>
public sealed record MediaTitle(string Kind, Guid InstanceId, string? InstanceName, int Id, string Title, int Year, DateTimeOffset? Added, double? Rating,
    List<string> Genres, string? Poster, bool Watched, int Unwatched, double Position, double Duration);
/// <summary>MEDIA-04: an instance that doesn't answer; Age: how old its titles are, in seconds, null when there are none.</summary>
public sealed record MediaUnreachable(string Name, string Error, long? Age);
public sealed record MediaTitles(List<MediaTitle> Titles, List<MediaUnreachable> Unreachable);

/// <summary>MEDIA-13: a movie, or of a show an episode, a season or, without either, all of it.</summary>
public sealed record WatchedBody(int? MovieId, int? SeriesId, int? Season, int? EpisodeId, bool? Watched);

/// <summary>My Media: every Sonarr and Radarr instance's playable titles together.</summary>
public static class MediaEndpoints
{
    public static void MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        // shortcut: every title in one answer, filtered in the browser, as the library pages do; page it if huge libraries make it slow.
        app.MapGet("/api/media/titles", async (bool? refresh, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var instances = (await db.Instances.AsNoTracking().Where(i => i.DeletedAt == null && i.Enabled && (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr)).ToListAsync(ct))
                .Where(i => i.ApiUrl.Length > 0 && i.HasApiKey).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var user = LikeEndpoints.UserId(ctx);
            var progress = (await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user).ToListAsync(ct)).ToLookup(p => p.InstanceId);

            var read = await Task.WhenAll(instances.Select(async i =>
            {
                var name = instances.Count(x => x.App == i.App) > 1 ? i.Name : null;
                try
                {
                    var client = arr.Create(i, settings);
                    if (i.App == ArrApp.Sonarr)
                    {
                        var shows = await cache.Get(i, "series", refresh == true, t => client.Get<List<SonarrSeries>>("series", t), ct);
                        return (Instance: i, Cached: (ICacheResult?)shows, shows.Error, Titles: Shows(i, name, shows.Value, await Left(cache, i, client, shows.Value, progress[i.Id], ct)));
                    }
                    var movies = await cache.Get(i, "movies", refresh == true, t => client.Get<List<RadarrMovieIn>>("movie", t), ct);
                    return (i, movies, movies.Error, Movies(i, name, movies.Value, progress[i.Id]));
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    return (i, null, ArrErrors.Describe(e, i.App), []);
                }
            }));
            // one that can't be reached is in the answer; the others still say whether to ask again (CACHE-02)
            ArrCache.Describe(ctx.Response, [.. read.Where(r => r.Error is null).Select(r => r.Cached!)]);
            return new MediaTitles([.. read.SelectMany(r => r.Titles)],
                [.. read.Where(r => r.Error is not null).Select(r => new MediaUnreachable(r.Instance.Name, r.Error!, (long?)r.Cached?.Age.TotalSeconds))]);
        });

        // MEDIA-13: marked by hand, for this user. Not watched also forgets the place: without a row there's nothing to go on with.
        app.MapPut("/api/media/{id:guid}/watched", (Guid id, WatchedBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache,
                TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, instance) =>
            {
                if (body.Watched is not { } watched || body.MovieId is > 0 == body.SeriesId is > 0)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["watched"] = ["watched and either movie_id or series_id are required."] });
                if (instance.App != (body.MovieId is > 0 ? ArrApp.Radarr : ArrApp.Sonarr)) return Results.NotFound();
                var (series, ids) = (body.SeriesId ?? 0, new List<int>());
                if (body.MovieId is { } movie) ids.Add(movie);
                else
                {
                    var show = await WatchEndpoints.Show(cache, instance, client, series, null, ct);
                    if (body.EpisodeId is not { } episode)
                        ids.AddRange(show.Where(e => (e.HasFile || !watched) && (body.Season is null || e.SeasonNumber == body.Season)).Select(e => e.Id));
                    else if (show.Find(e => e.Id == episode) is { } one) ids = WatchEndpoints.Items(show, one).Ids; // as the player: all in its file
                    else return Results.NotFound();
                }
                var user = LikeEndpoints.UserId(ctx);
                var rows = db.WatchProgress.Where(p => p.UserId == user && p.InstanceId == id && ids.Contains(p.ItemId));
                if (!watched) await rows.ExecuteDeleteAsync(ct);
                else
                {
                    var now = clock.GetUtcNow().UtcDateTime; // one moment for all: the show goes on after the last of them
                    async Task Save()
                    {
                        var found = await rows.ToDictionaryAsync(p => p.ItemId, ct);
                        foreach (var item in ids)
                        {
                            if (!found.TryGetValue(item, out var row)) db.WatchProgress.Add(row = new() { UserId = user, InstanceId = id, ItemId = item });
                            (row.SeriesId, row.Watched, row.Position, row.UpdatedAt) = (series, true, 0, now);
                        }
                        await db.SaveChangesAsync(ct);
                    }
                    try { await Save(); }
                    catch (DbUpdateException) { db.ChangeTracker.Clear(); await Save(); } // the player saved its place in between
                }
                return Results.NoContent();
            }));
    }

    public static List<MediaTitle> Movies(Instance i, string? name, List<RadarrMovieIn> movies, IEnumerable<WatchProgress> progress)
    {
        var places = progress.ToDictionary(p => p.ItemId);
        return [.. movies.Where(m => m.HasFile).Select(m =>
        {
            var p = places.GetValueOrDefault(m.Id);
            return new MediaTitle("movie", i.Id, name, m.Id, m.Title, m.Year, m.MovieFile?.DateAdded ?? m.Added, Score(m.Ratings),
                m.Genres ?? [], SearchIndex.Cover(i.Id, m.Images, "poster"), p?.Watched ?? false, 0, p?.Position ?? 0, p?.Duration ?? 0);
        })];
    }

    public static List<MediaTitle> Shows(Instance i, string? name, List<SonarrSeries> shows, IReadOnlyDictionary<int, int> unwatched)
    {
        return [.. shows.Where(s => s.Statistics?.EpisodeFileCount > 0).Select(s =>
        {
            var left = unwatched.TryGetValue(s.Id, out var n) ? n : s.Statistics!.EpisodeFileCount;
            return new MediaTitle("show", i.Id, name, s.Id, s.Title, s.Year, s.Added, Score(s.Ratings), s.Genres ?? [], SearchIndex.Cover(i.Id, s.Images, "poster"),
                left == 0, left, 0, 0);
        })];
    }

    /// <summary>The episodes still to watch of the shows with a watched one. Counted from the episodes that have a file: subtracting would
    /// be wrong once a watched episode is deleted.</summary>
    private static async Task<IReadOnlyDictionary<int, int>> Left(ArrCache cache, Instance i, ArrClient client, List<SonarrSeries> shows,
        IEnumerable<WatchProgress> progress, CancellationToken ct)
    {
        var watched = progress.Where(p => p.Watched).Select(p => p.ItemId).ToHashSet();
        var started = progress.Where(p => p.Watched).Select(p => p.SeriesId).ToHashSet();
        var left = new ConcurrentDictionary<int, int>();
        await Parallel.ForEachAsync(shows.Where(s => started.Contains(s.Id) && s.Statistics?.EpisodeFileCount > 0),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (s, token) =>
            {
                try
                {
                    var episodes = await LibraryEndpoints.Episodes(cache, i, client, s.Id, false, token);
                    left[s.Id] = episodes.Value.Episodes.Count(e => e.HasFile && !watched.Contains(e.Id));
                }
                catch (Exception) when (!token.IsCancellationRequested) { } // the poster then shows all of its episodes as not watched
            });
        return left;
    }

    internal static double? Score(RadarrRatings? r) => Score(r?.Imdb) ?? Score(r?.Tmdb);
    private static double? Score(ArrRating? r) => r is { Value: > 0 } ? Math.Round(r.Value, 1) : null; // 0: nobody voted
}
