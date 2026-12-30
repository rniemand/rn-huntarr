using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Health;

namespace RnHuntarr.Media;

/// <summary>CLEAN-01..06: what could be deleted. The deleting itself is LIB-27 and LIB-28.</summary>
public static class CleanupEndpoints
{
    /// <summary>CLEAN-12. Unknown: the apps that didn't answer, or whose disks aren't known yet.</summary>
    public sealed record RulePreview(List<CleanupTitle> Titles, List<string> Unknown);

    public static void MapCleanupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/cleanup", async (bool? refresh, HttpResponse response, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var leaving = await LeavingTitles.Going(db).ToDictionaryAsync(l => (l.InstanceId, l.ItemId), l => (On: MediaPlan.Utc(l.LeavesOn), l.Auto), ct); // CLEAN-08
            var by = await db.CleanupKeeps.Join(db.Users, k => k.KeptBy, u => u.Id, (k, u) => new { k.InstanceId, k.ItemId, u.Username }).ToDictionaryAsync(k => (k.InstanceId, k.ItemId), k => k.Username, ct);
            var read = await Read(db, arr, cache, refresh == true, ct);
            return new CleanupTitles([.. read.SelectMany(r => r.Value.Titles ?? []).Select(t =>
                t with { LeavesOn = leaving.TryGetValue((t.InstanceId, t.Id), out var day) ? day.On : null, Auto = day.Auto, KeptBy = by.GetValueOrDefault((t.InstanceId, t.Id)) })], MediaEndpoints.Unreachable(response, read), read.Sum(r => r.Value.Unchecked));
        });

        // CLEAN-12: what the rule would pick with these settings, before they are saved
        app.MapGet("/api/cleanup/auto", async (int days, bool lowOnly, HuntarrDb db, ArrClientFactory arr, ArrCache cache, HealthMonitor health, TimeProvider clock, CancellationToken ct) =>
        {
            var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            (settings.CleanupAutoDays, settings.CleanupAutoLowOnly) = (Math.Clamp(days, 7, 3650), lowOnly);
            var (picked, known, all) = await Picks(settings, db, arr, cache, health, clock, ct);
            return new RulePreview(picked, [.. all.Where(i => !known.Contains(i.Id)).Select(i => i.Name)]);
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

    /// <summary>What there is of every enabled Sonarr and Radarr, from every account's progress, unlike My Media.</summary>
    private static async Task<MediaEndpoints.Read<(List<CleanupTitle> Titles, int Unchecked)>[]> Read(HuntarrDb db, ArrClientFactory arr, ArrCache cache, bool refresh, CancellationToken ct)
    {
        var progress = (await db.WatchProgress.AsNoTracking().ToListAsync(ct)).ToLookup(p => p.InstanceId);
        var spared = (await db.MediaList.Select(l => new { l.InstanceId, l.ItemId }).ToListAsync(ct))
            .Concat(await db.FavoriteMovies.Select(f => new { f.InstanceId, ItemId = f.MovieId }).ToListAsync(ct))
            .Concat(await db.NamedListItems.Select(l => new { l.InstanceId, l.ItemId }).ToListAsync(ct)).ToLookup(x => x.InstanceId, x => x.ItemId);
        var keeps = (await db.CleanupKeeps.AsNoTracking().ToListAsync(ct)).ToLookup(k => k.InstanceId, k => k.ItemId);
        return await MediaEndpoints.Every<(List<CleanupTitle> Titles, int Unchecked)>(db, arr, ct, async (i, name, client) =>
        {
            if (i.App == ArrApp.Radarr)
            {
                var movies = await LibraryEndpoints.AllMovies(cache, i, client, refresh, ct);
                return ([movies], (CleanupPlan.Movies(i, name, movies.Value, progress[i.Id], spared[i.Id].ToHashSet(), keeps[i.Id].ToHashSet()), 0));
            }
            var shows = await LibraryEndpoints.AllSeries(cache, i, client, refresh, ct);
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
    }

    /// <summary>CLEAN-12: what the rule picks now. Known: the instances it could be worked out for; of the others nothing is said.</summary>
    internal static async Task<(List<CleanupTitle> Picked, HashSet<Guid> Known, List<Instance> All)> Picks(GeneralSettings s, HuntarrDb db, ArrClientFactory arr, ArrCache cache,
        HealthMonitor health, TimeProvider clock, CancellationToken ct)
    {
        var read = await Read(db, arr, cache, false, ct);
        var disks = health.Current.Where(h => h.Online).ToDictionary(h => h.InstanceId, h => h.Disks);
        var known = read.Where(r => r.Error is null && (!s.CleanupAutoLowOnly || disks.GetValueOrDefault(r.Instance.Id) is { Count: > 0 })).ToList();
        var low = !s.CleanupAutoLowOnly ? null : known.SelectMany(r => disks[r.Instance.Id].Where(d => d.Low).Select(d => (r.Instance.Id, d))).ToList();
        return (CleanupPlan.Rule(known.SelectMany(r => r.Value.Titles), clock.GetUtcNow().AddDays(-s.CleanupAutoDays), low, s.DiskSpaceLowGb),
            [.. known.Select(r => r.Instance.Id)], [.. read.Select(r => r.Instance)]);
    }
}
