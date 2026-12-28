using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

/// <summary>Movies, Episodes: how many are here; New: those not marked as watched yet; Missing: titles that aren't here, the first <see cref="HistoryImport.Named"/> by name.</summary>
public sealed record ImportedHistory(int Movies, int Episodes, int New, int MissingCount, List<string> Missing);

/// <summary>MEDIA-90: what an account watched elsewhere, from Trakt's or Letterboxd's export.</summary>
public static class HistoryImport
{
    public const int MaxFile = 25 * 1024 * 1024, MaxPlays = 200_000, Named = 200;

    public static void MapHistoryImport(this IEndpointRouteBuilder app) =>
        // save=false: only says what it would do; the same file is sent again to do it.
        app.MapPost("/api/media/history/import", async (string? name, bool? save, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            using var sent = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = await ctx.Request.Body.ReadAsync(buffer, ct)) > 0; sent.Write(buffer, 0, n))
                if (sent.Length + n > MaxFile) return Bad($"This file is too large: at most {MaxFile / 1024 / 1024} MB.");
            List<WatchedElsewhere> plays;
            try { plays = HistoryFile.Read(sent.ToArray(), name, clock.LocalTimeZone); }
            catch (FormatException e) { return Bad(e.Message); }
            if (plays.Count == 0) return Bad("There is nothing watched in this file. It should be the export of Trakt or Letterboxd.");
            if (plays.Count > MaxPlays) return Bad($"This file has more than {MaxPlays} entries. Send the files in it one at a time.");
            var now = clock.GetUtcNow().UtcDateTime;

            var (movies, episodes) = (plays.Where(p => p.Season is null).ToList(), plays.Where(p => p.Season is not null).ToList());
            var matched = new HashSet<WatchedElsewhere>(ReferenceEqualityComparer.Instance);
            // Only titles this account may see (USERS-36): the others count as not here.
            var read = await MediaEndpoints.Every<List<(WatchedElsewhere Play, Viewed At)>>(db, arr, ct, async (i, _, client) =>
            {
                var found = new List<(WatchedElsewhere, Viewed)>();
                if (i.App == ArrApp.Radarr)
                {
                    var films = await MediaEndpoints.Films(ctx, cache, i, client, false, ct);
                    var (byId, byTitle) = (films.Value.Where(m => m.TmdbId > 0).ToLookup(m => m.TmdbId), films.Value.ToLookup(m => SearchQuery.Plain(m.Title)));
                    foreach (var p in movies)
                        foreach (var m in p.TmdbId is { } id ? byId[id] : Called(byTitle[SearchQuery.Plain(p.Title)], p.Year)) found.Add((p, new(At(p), true, 0, m.Runtime * 60, i.Id, 0, m.Id)));
                    return ([films], found);
                }
                var series = await MediaEndpoints.Series(ctx, cache, i, client, false, ct);
                var (tvdb, tmdb) = (series.Value.Where(s => s.TvdbId > 0).ToLookup(s => s.TvdbId), series.Value.Where(s => s.TmdbId > 0).ToLookup(s => s.TmdbId));
                var here = episodes.SelectMany(p => (p.TvdbId is { } id && tvdb[id].Any() ? tvdb[id] : p.TmdbId is { } other ? tmdb[other] : []).Select(s => (Play: p, Show: s)));
                foreach (var show in here.GroupBy(x => x.Show.Id))
                {
                    var all = await WatchEndpoints.Show(cache, i, client, show.Key, null, ct);
                    foreach (var (p, s) in show)
                        if (all.Find(e => e.SeasonNumber == p.Season && e.EpisodeNumber == p.Episode) is { } episode)
                            foreach (var item in WatchEndpoints.Items(all, episode).Ids) found.Add((p, new(At(p), true, 0, s.Runtime * 60, i.Id, s.Id, item)));
                }
                return ([series], found);
            });
            // half an answer would call what is in the other one missing
            if (read.FirstOrDefault(r => r.Error is not null) is { } silent) return Results.Json(new { error = $"{silent.Instance.Name} doesn't answer, so not everything can be found. Try again later." }, statusCode: StatusCodes.Status502BadGateway);
            var all = read.SelectMany(r => r.Value ?? []).ToList();
            foreach (var (p, _) in all) matched.Add(p);

            var user = LikeEndpoints.UserId(ctx);
            var seen = (await db.WatchProgress.Where(p => p.UserId == user && p.Watched).Select(p => new { p.InstanceId, p.ItemId }).ToListAsync(ct)).Select(p => (p.InstanceId, p.ItemId)).ToHashSet();
            if (save == true) await Rewatch.Merge(db, user, all.ConvertAll(x => x.At), ct);
            var items = all.Select(x => (x.At.Instance, x.At.Item, x.At.Series)).Distinct().ToList();
            var missing = plays.Where(p => !matched.Contains(p)).Select(p => p.Year > 0 ? $"{p.Title} ({p.Year})" : p.Title).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
            return Results.Ok(new ImportedHistory(items.Count(x => x.Series == 0), items.Count(x => x.Series > 0), items.Count(x => !seen.Contains((x.Instance, x.Item))), missing.Count, [.. missing.Take(Named)]));

            DateTime At(WatchedElsewhere p) => p.At > now ? now : p.At; // today's noon can be still to come
        });

    /// <summary>By name: the one of that year, else the only one of the year before or after, as services date some films differently.</summary>
    private static IEnumerable<RadarrMovieIn> Called(IEnumerable<RadarrMovieIn> same, int year)
    {
        var films = same.ToList();
        var exact = films.FindAll(m => m.Year == year);
        var near = exact.Count > 0 ? exact : films.FindAll(m => Math.Abs(m.Year - year) == 1);
        return near.Count == 1 ? near : [];
    }

    private static IResult Bad(string error) => Results.BadRequest(new { error });
}
