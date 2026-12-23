using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>UPG-01/02, MISS-01/02: the Upgrades and Missing tabs of a Home app card: what each hunt will search, and opting items out.</summary>
public static class UpgradeEndpoints
{
    public static void MapUpgradeEndpoints(this IEndpointRouteBuilder app)
    {
        // shortcut: the whole list in one response, paged and sorted in the browser; move paging here if libraries with
        // tens of thousands of cutoff-unmet items make it slow.
        MapList(app, "upgrades", (s, c, i, now, ct) => s.Upgrades(c, i, now, ct), "upgraded (UPG-02)");
        MapList(app, "missing", (s, c, i, now, ct) => s.Missing(c, i, now, ct), "searched as missing (MISS-02)");

        // STATE-11: "Don't search this" and its undo; both lists share it, and the *arr isn't told.
        app.MapPut("/api/instances/{id:guid}/hunt-skips/{itemId:int}", (Guid id, int itemId, HuntarrDb db, ILoggerFactory logs) =>
            Skip(id, itemId, true, db, logs));
        app.MapDelete("/api/instances/{id:guid}/hunt-skips/{itemId:int}", (Guid id, int itemId, HuntarrDb db, ILoggerFactory logs) =>
            Skip(id, itemId, false, db, logs));
    }

    private static IResult Skip(Guid id, int itemId, bool skip, HuntarrDb db, ILoggerFactory logs)
    {
        if (db.Instances.AsNoTracking().SingleOrDefault(i => i.Id == id && i.DeletedAt == null) is not { } instance || ItemType(instance.App) is not { } type)
            return Results.NotFound();
        var key = itemId.ToString();
        var row = db.HuntSkips.Find(id, type, key);
        if (skip == (row is not null)) return Results.NoContent();
        if (row is null) db.HuntSkips.Add(new() { InstanceId = id, EntityType = type, EntityKey = key });
        else db.HuntSkips.Remove(row);
        db.SaveChanges();
        var log = logs.CreateLogger("RnHuntarr.Upgrades");
        using (log.BeginAppScope(instance.App.ToString().ToLowerInvariant(), instance.Name))
            log.LogInformation(skip ? "Hunts no longer search {Type} {Id}" : "Hunts may search {Type} {Id} again", type, itemId);
        return Results.NoContent();
    }

    private static void MapList(IEndpointRouteBuilder app, string list,
        Func<IHuntStrategy, ArrClient, Instance, DateTimeOffset, CancellationToken, Task<List<UpgradeItem>>> read, string noLonger)
    {
        app.MapGet($"/api/instances/{{id:guid}}/{list}", (Guid id, HuntarrDb db, ArrClientFactory arr, IEnumerable<IHuntStrategy> strategies,
                TimeProvider clock, CancellationToken ct) =>
            WithStrategy(id, db, arr, strategies, ct, async (i, client, strategy) =>
            {
                var items = await read(strategy, client, i, clock.GetUtcNow(), ct);
                // MISS-03: the item's own key is recorded even when a season or artist search covered it.
                Dictionary<string, int>? counts = null;
                Dictionary<string, int>? failing = null;
                Dictionary<int, DateTime>? next = null;
                if (ItemType(i.App) is { } type)
                {
                    var skipped = (await db.HuntSkips.Where(s => s.InstanceId == i.Id && s.EntityType == type).Select(s => s.EntityKey).ToListAsync(ct)).ToHashSet();
                    items = items.Select(u => u with { Skipped = skipped.Contains(u.Id.ToString()) }).ToList(); // STATE-11
                    var rows = await db.SearchedEntities.AsNoTracking().Where(s => s.InstanceId == i.Id).ToListAsync(ct);
                    counts = rows.Where(s => s.EntityType == type).ToDictionary(s => s.EntityKey, s => s.SearchCount);
                    failing = rows.Where(s => s.EntityType == type && s.FailedCount >= SearchWait.Failing).ToDictionary(s => s.EntityKey, s => s.FailedCount);
                    next = SearchWait.Next(rows, items.Where(u => !u.Skipped && !u.OffTag), type, (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).ResearchAfterHours);
                }
                return Results.Ok(items
                    .Select(u => u with { Link = u.Link is null ? null : i.ApiUrl + u.Link, Searches = counts?.GetValueOrDefault(u.Id.ToString()),
                        NextSearch = next is not null && next.TryGetValue(u.Id, out var at) && at > default(DateTime) ? at : null,
                        HuntOff = (list == "missing" ? i.MissingCount : i.UpgradeCount) == 0,
                        Failing = failing is not null && failing.TryGetValue(u.Id.ToString(), out var times) ? times : null })
                    .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList());
            }));

        app.MapPost($"/api/instances/{{id:guid}}/{list}/{{itemId:int}}/ignore", (Guid id, int itemId, HuntarrDb db, ArrClientFactory arr,
                IEnumerable<IHuntStrategy> strategies, ILoggerFactory logs, Arr.ArrCache cache, CancellationToken ct) =>
            WithStrategy(id, db, arr, strategies, ct, async (i, client, strategy) =>
            {
                try { await strategy.Ignore(client, itemId, ct); }
                finally
                {
                    // CACHE-04: ignoring unmonitors the item (a movie, an episode, an album).
                    if (i.App == ArrApp.Radarr) await Arr.LibraryEndpoints.MovieChanged(cache, i.Id, itemId);
                    else if (i.App == ArrApp.Sonarr) await Arr.LibraryEndpoints.EpisodeChanged(cache, client, i.Id, itemId);
                    else if (i.App == ArrApp.Lidarr) await Arr.LibraryEndpoints.AlbumChanged(cache, client, i.Id, itemId);
                }
                var log = logs.CreateLogger("RnHuntarr.Upgrades");
                using (log.BeginAppScope(i.App.ToString().ToLowerInvariant(), i.Name))
                    log.LogInformation("Unmonitored item {Id} so it is no longer {NoLonger}", itemId, noLonger);
                return Results.NoContent();
            }));
    }

    private static string? ItemType(ArrApp app) => app switch
    {
        ArrApp.Sonarr => "episode", ArrApp.Radarr => "movie", ArrApp.Lidarr => "album", _ => null,
    };

    private static async Task<IResult> WithStrategy(Guid id, HuntarrDb db, ArrClientFactory arr, IEnumerable<IHuntStrategy> strategies,
        CancellationToken ct, Func<Instance, ArrClient, IHuntStrategy, Task<IResult>> action)
    {
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.DeletedAt == null, ct) is not { } i
            || strategies.FirstOrDefault(s => s.App == i.App) is not { } strategy)
            return Results.NotFound();
        if (i.ApiUrl.Length == 0 || !i.HasApiKey)
            return Results.Json(new { error = "This instance has no URL or API key set." }, statusCode: StatusCodes.Status409Conflict);
        try
        {
            return await action(i, arr.Create(i, await db.GeneralSettings.SingleAsync(ct)), strategy);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
