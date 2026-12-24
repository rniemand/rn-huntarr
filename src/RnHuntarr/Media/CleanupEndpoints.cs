using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Media;

/// <summary>CLEAN-01..06: what could be deleted. The deleting itself is LIB-27 and LIB-28.</summary>
public static class CleanupEndpoints
{
    public static void MapCleanupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/cleanup", async (HttpContext ctx, bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            // of every account, unlike My Media
            var progress = (await db.WatchProgress.AsNoTracking().ToListAsync(ct)).ToLookup(p => p.InstanceId);
            var spared = (await db.MediaList.Select(l => new { l.InstanceId, l.ItemId }).ToListAsync(ct))
                .Concat(await db.FavoriteMovies.Select(f => new { f.InstanceId, ItemId = f.MovieId }).ToListAsync(ct))
                .Concat(await db.NamedListItems.Select(l => new { l.InstanceId, l.ItemId }).ToListAsync(ct)).ToLookup(x => x.InstanceId, x => x.ItemId);
            var keeps = (await db.CleanupKeeps.AsNoTracking().ToListAsync(ct)).ToLookup(k => k.InstanceId, k => k.ItemId);
            var leaving = await LeavingTitles.Going(db).ToDictionaryAsync(l => (l.InstanceId, l.ItemId), l => MediaPlan.Utc(l.LeavesOn), ct); // CLEAN-08
            var by = await db.CleanupKeeps.Join(db.Users, k => k.KeptBy, u => u.Id, (k, u) => new { k.InstanceId, k.ItemId, u.Username }).ToDictionaryAsync(k => (k.InstanceId, k.ItemId), k => k.Username, ct);
            var read = await MediaEndpoints.Every<(List<CleanupTitle> Titles, int Unchecked)>(db, arr, ct, async (i, name, client) =>
            {
                if (i.App == ArrApp.Radarr)
                {
                    var movies = await MediaEndpoints.Films(ctx, cache, i, client, refresh, ct);
                    return ([movies], (CleanupPlan.Movies(i, name, movies.Value, progress[i.Id], spared[i.Id].ToHashSet(), keeps[i.Id].ToHashSet()), 0));
                }
                var shows = await MediaEndpoints.Series(ctx, cache, i, client, refresh, ct);
                var ids = progress[i.Id].Select(p => p.SeriesId).ToHashSet();
                var played = shows.Value.Where(s => ids.Contains(s.Id) && s.Statistics?.EpisodeFileCount > 0 && !spared[i.Id].Contains(s.Id)).ToList();
                var episodes = new ConcurrentDictionary<int, IReadOnlySet<int>>();
                await Parallel.ForEachAsync(played, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (s, token) =>
                    {
                        try
                        {
                            var all = await LibraryEndpoints.Episodes(cache, i, client, s.Id, false, token);
                            episodes[s.Id] = all.Value.Episodes.Where(e => e.HasFile).Select(e => e.Id).ToHashSet();
                        }
                        catch (Exception) when (!token.IsCancellationRequested) { } // CLEAN-02: not suggested
                    });
                return ([shows], (CleanupPlan.Shows(i, name, shows.Value, progress[i.Id], episodes, spared[i.Id].ToHashSet(), keeps[i.Id].ToHashSet()), played.Count - episodes.Count));
            });
            return new CleanupTitles([.. read.SelectMany(r => r.Value.Titles ?? []).Select(t =>
                t with { LeavesOn = leaving.TryGetValue((t.InstanceId, t.Id), out var on) ? on : null, KeptBy = by.GetValueOrDefault((t.InstanceId, t.Id)) })], MediaEndpoints.Unreachable(response, read), read.Sum(r => r.Value.Unchecked));
        });

        app.MapPut("/api/cleanup/{id:guid}/{itemId:int}/keep", async (Guid id, int itemId, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await MediaEndpoints.App(db, id, ct) is null) return Results.NotFound();
            await LeavingTitles.Keep(db, id, itemId, LikeEndpoints.UserId(ctx), clock, ct);
            return Results.NoContent();
        });
        app.MapDelete("/api/cleanup/{id:guid}/{itemId:int}/keep", async (Guid id, int itemId, HuntarrDb db, CancellationToken ct) =>
        {
            await db.CleanupKeeps.Where(k => k.InstanceId == id && k.ItemId == itemId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
    }
}
