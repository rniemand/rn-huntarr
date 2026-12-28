using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

/// <summary>SharedWith (MEDIA-91): the accounts that see it; none: everyone; null: as it is.</summary>
/// Rules (MEDIA-94): what it fills itself with, when it is made or changed; a list keeps its sort: one with rules stays one.
public sealed record ListBody(string? Name, bool Shared = false, List<int>? SharedWith = null, ListRules? Rules = null, string? Mix = null); // Mix: MEDIA-100; null: as it is
public sealed record ListItemOut(Guid InstanceId, int ItemId);
/// <summary>Items: the whole list in its new order; none: the last added first again.</summary>
public sealed record ListOrder(List<ListItemOut>? Items);
/// <summary>MEDIA-68: what a list plays next: ItemId is a movie, or the episode a show goes on with.</summary>
public sealed record NextOnList(ArrApp App, Guid InstanceId, int ItemId, string Title, string? Detail, bool Mixed = false); // Mixed: MEDIA-100: before the show's own next episode
/// <summary>Owner: whose shared list it is; null for your own. Items: in the order they were put in (MEDIA-68), else the last added first. Ordered: they were.</summary>
public sealed record NamedListOut(long Id, string Name, bool Shared, string? Owner, List<ListItemOut> Items, bool Ordered = false, List<int>? SharedWith = null, ListRules? Rules = null, string Mix = "");

/// <summary>MEDIA-47: lists with a name, next to My List. Only its owner changes a list itself; what is on a shared one, everyone does.</summary>
public static class ListEndpoints
{
    public const int MaxName = 60, MaxLists = 50, MaxItems = 1000;

    public static void MapListEndpoints(this IEndpointRouteBuilder app)
    {
        MapOrder(app);
        app.MapGet("/api/media/lists", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var lists = await db.NamedLists.AsNoTracking().Where(Seen(user)).ToListAsync(ct);
            var (ids, owners) = (lists.Select(l => l.Id).ToList(), lists.Select(l => l.UserId).Distinct().ToList());
            var items = (await db.NamedListItems.AsNoTracking().Where(i => ids.Contains(i.ListId)).OrderBy(i => i.Place).ThenByDescending(i => i.Id).ToListAsync(ct)).ToLookup(i => i.ListId);
            var names = await db.Users.Where(u => owners.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
            // MEDIA-94: for whoever asks: what they watched, and may see
            var rules = lists.Where(l => l.Rules.Length > 0).ToDictionary(l => l.Id, l => AutoList.Read(l.Rules)!);
            var titles = rules.Count > 0 ? (await MediaEndpoints.Titles(ctx, db, arr, cache, false, ct)).Titles : [];
            return lists.OrderBy(l => l.UserId != user).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .Select(l => new NamedListOut(l.Id, l.Name, l.Shared, l.UserId == user ? null : names.GetValueOrDefault(l.UserId, "?"),
                    rules.TryGetValue(l.Id, out var r) ? [.. AutoList.Pick(titles, r).Select(t => new ListItemOut(t.InstanceId, t.Id))] : [.. items[l.Id].Select(i => new ListItemOut(i.InstanceId, i.ItemId))], items[l.Id].Any(i => i.Place > 0), l.UserId == user ? Data.SharedWith.Read(l.SharedWith) : null, r, l.Mix)).ToList();
        });

        app.MapPost("/api/media/lists", async (ListBody body, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (Name(body) is not { } name) return BadName();
            if (body.Rules is { } rules && AutoList.Problem(rules) is { } bad) return BadRules(bad);
            if (body.Mix is not (null or "" or "order" or "random")) return BadMix();
            var (with, wrong) = Data.SharedWith.Set(db, user, "", body.SharedWith);
            if (wrong is not null) return BadShare(wrong);
            if (await db.NamedLists.CountAsync(l => l.UserId == user, ct) >= MaxLists) return Full($"You have {MaxLists} lists, which is the most.");
            var list = new NamedList { UserId = user, Name = name, Shared = body.Shared, SharedWith = with, Rules = AutoList.Write(body.Rules), Mix = body.Mix ?? "", CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.NamedLists.Add(list);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { list.Id });
        });
        app.MapPut("/api/media/lists/{listId:long}", async (long listId, ListBody body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (Name(body) is not { } name) return BadName();
            if (await db.NamedLists.AsNoTracking().Where(l => l.Id == listId && l.UserId == user).Select(l => new { l.SharedWith, l.Rules, l.Mix }).SingleOrDefaultAsync(ct) is not { } now) return Gone();
            if (body.Rules is { } rules && AutoList.Problem(rules) is { } bad) return BadRules(bad);
            if (body.Mix is not (null or "" or "order" or "random")) return BadMix();
            var mix = body.Mix ?? now.Mix;
            var filled = now.Rules.Length > 0 && body.Rules is not null ? AutoList.Write(body.Rules) : now.Rules;
            var (with, wrong) = Data.SharedWith.Set(db, user, now.SharedWith, body.SharedWith);
            if (wrong is not null) return BadShare(wrong);
            return await db.NamedLists.Where(l => l.Id == listId && l.UserId == user).ExecuteUpdateAsync(u => u.SetProperty(l => l.Name, name).SetProperty(l => l.Shared, body.Shared).SetProperty(l => l.SharedWith, with).SetProperty(l => l.Rules, filled).SetProperty(l => l.Mix, mix), ct) > 0 ? Results.NoContent() : Gone();
        });
        app.MapDelete("/api/media/lists/{listId:long}", async (long listId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.NamedLists.AsNoTracking().SingleOrDefaultAsync(l => l.Id == listId && l.UserId == user, ct) is not { } list) return Gone();
            var items = await db.NamedListItems.AsNoTracking().Where(i => i.ListId == listId).ToListAsync(ct);
            if (await db.NamedLists.Where(l => l.Id == listId && l.UserId == user).ExecuteDeleteAsync(ct) == 0) return Gone();
            await db.NamedListItems.Where(i => i.ListId == listId).ExecuteDeleteAsync(CancellationToken.None);
            removed.Keep(listId, new RemovedList(list, items), user);
            return Results.NoContent();
        });
        app.MapPost("/api/media/lists/{listId:long}/restore", async (long listId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) => // MEDIA-85
        {
            if (removed.Take<RemovedList>(listId, LikeEndpoints.UserId(ctx)) is not { } old) return Results.Json(new { error = "This list can't be brought back any more." }, statusCode: StatusCodes.Status404NotFound);
            db.NamedLists.Add(old.List);
            db.NamedListItems.AddRange(old.Items);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        app.MapPut("/api/media/{id:guid}/lists/{listId:long}/{itemId:int}", async (Guid id, long listId, int itemId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, TimeProvider clock, CancellationToken ct) =>
        {
            if (!await db.Instances.AnyAsync(i => i.Id == id && i.DeletedAt == null && (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr), ct)) return Results.NotFound();
            if (await Open(db, ctx, listId).Select(l => l.Rules).SingleOrDefaultAsync(ct) is not { } rules) return Gone();
            if (rules.Length > 0) return Full("This list fills itself.");
            var item = db.NamedListItems.AsNoTracking().Where(i => i.ListId == listId && i.InstanceId == id && i.ItemId == itemId);
            if (await item.AnyAsync(ct)) return Results.NoContent();
            if (await db.NamedListItems.CountAsync(i => i.ListId == listId, ct) >= MaxItems) return Full($"This list has {MaxItems} titles, which is the most.");
            db.NamedListItems.Add(new() { ListId = listId, InstanceId = id, ItemId = itemId, CreatedAt = clock.GetUtcNow().UtcDateTime,
                Place = After(await db.NamedListItems.Where(i => i.ListId == listId).MaxAsync(i => (int?)i.Place, ct)) });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (item.Any()) { return Results.NoContent(); } // pressed twice
            await News(db, ctx, arr, cache, ages, clock, id, listId, itemId, ct);
            return Results.NoContent();
        });
        app.MapDelete("/api/media/{id:guid}/lists/{listId:long}/{itemId:int}", async (Guid id, long listId, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            if (!await Open(db, ctx, listId).AnyAsync(ct)) return Gone();
            await db.NamedListItems.Where(i => i.ListId == listId && i.InstanceId == id && i.ItemId == itemId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
    }

    /// <summary>NOTIFY-26. The title is on the list already, so nothing here may fail the request.</summary>
    private static async Task News(HuntarrDb db, HttpContext ctx, ArrClientFactory arr, ArrCache cache, TitleAges ages, TimeProvider clock, Guid id, long listId, int itemId, CancellationToken ct)
    {
        var user = LikeEndpoints.UserId(ctx);
        var owner = await db.NamedLists.Where(l => l.Id == listId && l.Shared && l.UserId != user).Join(db.Users, l => l.UserId, u => u.Id, (_, u) => u).AsNoTracking().SingleOrDefaultAsync(ct);
        if (owner is null) return;
        await LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
        {
            if (await Notify.Inbox.Title(ctx, cache, i, client, itemId, false, ct) is { } title && AgeLimit.Allows(owner.Role == UserRole.User ? owner.MaxAge : null, title.Rating, ages.Of(id, itemId)))
            {
                Notify.SharedLists.Added(db, ctx, owner.Id, false, listId, [(id, itemId, title.Name)], clock);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });
    }

    /// <summary>MEDIA-68: a list in an order gets new titles at its end; one that isn't, first.</summary>
    internal static int After(int? last) => last is > 0 ? last.Value + 1 : 0;

    /// <summary>MEDIA-68: the order of a list, 0 for My List, and what it plays next.</summary>
    private static void MapOrder(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/media/lists/{listId:long}/order", async (long listId, ListOrder body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (listId != 0 && !await Open(db, ctx, listId).AnyAsync(l => l.Rules == "", ct)) return Gone();
            var places = (body.Items ?? []).Select((x, n) => (Key: (x.InstanceId, x.ItemId), n)).DistinctBy(x => x.Key).ToDictionary(x => x.Key, x => x.n + 1);
            // one that was added meanwhile comes after the rest
            int Place(Guid instance, int item) => places.Count == 0 ? 0 : places.GetValueOrDefault((instance, item), places.Count + 1);
            if (listId == 0) foreach (var x in await db.MediaList.Where(l => l.UserId == user).ToListAsync(ct)) x.Place = Place(x.InstanceId, x.ItemId);
            else foreach (var x in await db.NamedListItems.Where(i => i.ListId == listId).ToListAsync(ct)) x.Place = Place(x.InstanceId, x.ItemId);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Json(new { error = "The list was changed meanwhile. Try again." }, statusCode: StatusCodes.Status409Conflict); } // something was taken off
            return Results.NoContent();
        });

        // The first title after this one (its movie or show; none: from the start) that this account hasn't watched, and can. 204: there is none.
        app.MapGet("/api/media/lists/{listId:long}/next", async (long listId, [FromQuery(Name = "instance_id")] Guid? instanceId, [FromQuery(Name = "item_id")] int? itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
            listId != 0 && !await Open(db, ctx, listId).AnyAsync(ct) ? Gone() : await Next(listId, instanceId, itemId, ctx, ct) is { } next ? Results.Ok(next) : Results.NoContent());
    }

    /// <summary>MEDIA-68, CAST-10; null: nothing is left, or the list is gone.</summary>
    internal static async Task<NextOnList?> Next(long listId, Guid? instanceId, int? itemId, HttpContext ctx, CancellationToken ct)
    {
        var (db, arr, cache) = (ctx.RequestServices.GetRequiredService<HuntarrDb>(), ctx.RequestServices.GetRequiredService<ArrClientFactory>(), ctx.RequestServices.GetRequiredService<ArrCache>());
        var user = LikeEndpoints.UserId(ctx);
        var of = listId == 0 ? new { Rules = "", Mix = "" } : await Open(db, ctx, listId).Select(l => new { l.Rules, l.Mix }).SingleOrDefaultAsync(ct);
        if (of is null) return null;
        (Guid, int)? after = instanceId is { } at && itemId is { } last ? (at, last) : null;
        var items = AutoList.Read(of.Rules) is { } rules
            ? AutoList.Pick((await MediaEndpoints.Titles(ctx, db, arr, cache, false, ct)).Titles, rules, after).ConvertAll(t => new ListItemOut(t.InstanceId, t.Id))
            : await (listId == 0 ? db.MediaList.Where(l => l.UserId == user).OrderBy(l => l.Place).ThenByDescending(l => l.Id).Select(l => new ListItemOut(l.InstanceId, l.ItemId))
            : db.NamedListItems.Where(i => i.ListId == listId).OrderBy(i => i.Place).ThenByDescending(i => i.Id).Select(i => new ListItemOut(i.InstanceId, i.ItemId))).ToListAsync(ct);
        if (of.Mix.Length > 0) // MEDIA-100: any but the one that was on
        {
            items.RemoveAll(x => (x.InstanceId, x.ItemId) == (instanceId, itemId));
            Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(items));
        }
        else if (itemId is not null) items = [.. items.SkipWhile(x => (x.InstanceId, x.ItemId) != (instanceId, itemId)).Skip(1)];
        if (items.Count == 0) return null;
        var asked = items.Select(x => x.InstanceId).ToHashSet();
        var instances = await db.Instances.AsNoTracking().Where(i => i.DeletedAt == null && i.Enabled && asked.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var progress = (await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user && asked.Contains(p.InstanceId)).ToListAsync(ct)).ToLookup(p => p.InstanceId);
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        foreach (var x in items)
        {
            if (!instances.TryGetValue(x.InstanceId, out var i)) continue;
            var client = arr.Create(i, settings);
            try
            {
                if (i.App == ArrApp.Radarr)
                {
                    if ((await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Find(m => m.Id == x.ItemId) is not { HasFile: true } m || of.Mix != "random" && progress[i.Id].Any(p => p.ItemId == m.Id && p.Watched && p.Position == 0)) continue;
                    return new(i.App, i.Id, m.Id, m.Title, m.Year > 0 ? $"{m.Year}" : null, of.Mix.Length > 0);
                }
                if ((await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Find(s => s.Id == x.ItemId) is not { Statistics.EpisodeFileCount: > 0 } s) continue;
                var (show, rows) = (await WatchEndpoints.Show(cache, i, client, s.Id, null, ct), progress[i.Id].Where(p => p.SeriesId == s.Id).ToList());
                if ((of.Mix == "random" ? Any(show) : rows.Count > 0 ? WatchPlan.Continue(show, rows) : First(show)) is not { } e) continue;
                return new(i.App, i.Id, e.Id, s.Title, WatchEndpoints.Code(e.SeasonNumber, e.EpisodeNumber), of.Mix.Length > 0);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { } // its app doesn't answer: the next one that can play
        }
        return null;
    }

    /// <summary>The first episode that can play; specials only when there is nothing else.</summary>
    internal static SonarrEpisode? First(IEnumerable<SonarrEpisode> show) => show.Where(e => e.HasFile).OrderBy(e => e.SeasonNumber == 0).ThenBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).FirstOrDefault();

    private static SonarrEpisode? Any(IEnumerable<SonarrEpisode> show) => show.Where(e => e.HasFile && e.SeasonNumber > 0).ToList() is { Count: > 0 } all ? all[Random.Shared.Next(all.Count)] : First(show);

    /// <summary>MEDIA-100: on this list another title follows an episode, not the show's next.</summary>
    internal static Task<bool> Mixes(HuntarrDb db, HttpContext ctx, long id, CancellationToken ct) => Open(db, ctx, id).AnyAsync(l => l.Mix != "", ct);

    /// <summary>The list when it's this account's or shared.</summary>
    private static IQueryable<NamedList> Open(HuntarrDb db, HttpContext ctx, long id)
    {
        var user = LikeEndpoints.UserId(ctx);
        return db.NamedLists.Where(l => l.Id == id).Where(Seen(user));
    }

    /// <summary>This account's, and those shared with it.</summary>
    internal static System.Linq.Expressions.Expression<Func<NamedList, bool>> Seen(int user)
    {
        var mark = Data.SharedWith.Mark(user);
        return l => l.UserId == user || l.Shared && (l.SharedWith == "" || l.SharedWith.Contains(mark));
    }

    private sealed record RemovedList(NamedList List, List<NamedListItem> Items);

    private static string? Name(ListBody body) => body.Name?.Trim() is { Length: > 0 and <= MaxName } name ? name : null;
    private static IResult BadName() => Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [$"From 1 to {MaxName} characters."] });
    private static IResult BadShare(string error) => Results.ValidationProblem(new Dictionary<string, string[]> { ["shared_with"] = [error] });
    private static IResult BadMix() => Results.ValidationProblem(new Dictionary<string, string[]> { ["mix"] = ["One after the other, mixed in order, or mixed at random."] });
    private static IResult BadRules(string error) => Results.ValidationProblem(new Dictionary<string, string[]> { ["rules"] = [error] });
    private static IResult Full(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);
    private static IResult Gone() => Results.Json(new { error = "This list is gone, or isn't yours." }, statusCode: StatusCodes.Status404NotFound);
}
