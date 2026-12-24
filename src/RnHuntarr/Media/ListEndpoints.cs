using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Media;

public sealed record ListBody(string? Name, bool Shared = false);
public sealed record ListItemOut(Guid InstanceId, int ItemId);
/// <summary>Owner: whose shared list it is; null for your own. Items: the last added first.</summary>
public sealed record NamedListOut(long Id, string Name, bool Shared, string? Owner, List<ListItemOut> Items);

/// <summary>MEDIA-47: lists with a name, next to My List. Only its owner changes a list itself; what is on a shared one, everyone does.</summary>
public static class ListEndpoints
{
    public const int MaxName = 60, MaxLists = 50, MaxItems = 1000;

    public static void MapListEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/lists", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            var lists = await db.NamedLists.AsNoTracking().Where(l => l.UserId == user || l.Shared).ToListAsync(ct);
            var (ids, owners) = (lists.Select(l => l.Id).ToList(), lists.Select(l => l.UserId).Distinct().ToList());
            var items = (await db.NamedListItems.AsNoTracking().Where(i => ids.Contains(i.ListId)).OrderByDescending(i => i.Id).ToListAsync(ct)).ToLookup(i => i.ListId);
            var names = await db.Users.Where(u => owners.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
            return lists.OrderBy(l => l.UserId != user).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .Select(l => new NamedListOut(l.Id, l.Name, l.Shared, l.UserId == user ? null : names.GetValueOrDefault(l.UserId, "?"), [.. items[l.Id].Select(i => new ListItemOut(i.InstanceId, i.ItemId))])).ToList();
        });

        app.MapPost("/api/media/lists", async (ListBody body, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (Name(body) is not { } name) return BadName();
            if (await db.NamedLists.CountAsync(l => l.UserId == user, ct) >= MaxLists) return Full($"You have {MaxLists} lists, which is the most.");
            var list = new NamedList { UserId = user, Name = name, Shared = body.Shared, CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.NamedLists.Add(list);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { list.Id });
        });
        app.MapPut("/api/media/lists/{listId:long}", async (long listId, ListBody body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (Name(body) is not { } name) return BadName();
            return await db.NamedLists.Where(l => l.Id == listId && l.UserId == user).ExecuteUpdateAsync(u => u.SetProperty(l => l.Name, name).SetProperty(l => l.Shared, body.Shared), ct) > 0 ? Results.NoContent() : Gone();
        });
        app.MapDelete("/api/media/lists/{listId:long}", async (long listId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.NamedLists.Where(l => l.Id == listId && l.UserId == user).ExecuteDeleteAsync(ct) == 0) return Gone();
            await db.NamedListItems.Where(i => i.ListId == listId).ExecuteDeleteAsync(CancellationToken.None);
            return Results.NoContent();
        });

        app.MapPut("/api/media/{id:guid}/lists/{listId:long}/{itemId:int}", async (Guid id, long listId, int itemId, HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) =>
        {
            if (!await db.Instances.AnyAsync(i => i.Id == id && i.DeletedAt == null && (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr), ct)) return Results.NotFound();
            if (!await Open(db, ctx, listId).AnyAsync(ct)) return Gone();
            var item = db.NamedListItems.AsNoTracking().Where(i => i.ListId == listId && i.InstanceId == id && i.ItemId == itemId);
            if (await item.AnyAsync(ct)) return Results.NoContent();
            if (await db.NamedListItems.CountAsync(i => i.ListId == listId, ct) >= MaxItems) return Full($"This list has {MaxItems} titles, which is the most.");
            db.NamedListItems.Add(new() { ListId = listId, InstanceId = id, ItemId = itemId, CreatedAt = clock.GetUtcNow().UtcDateTime });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (item.Any()) { } // pressed twice
            return Results.NoContent();
        });
        app.MapDelete("/api/media/{id:guid}/lists/{listId:long}/{itemId:int}", async (Guid id, long listId, int itemId, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            if (!await Open(db, ctx, listId).AnyAsync(ct)) return Gone();
            await db.NamedListItems.Where(i => i.ListId == listId && i.InstanceId == id && i.ItemId == itemId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
    }

    /// <summary>The list when it's this account's or shared.</summary>
    private static IQueryable<NamedList> Open(HuntarrDb db, HttpContext ctx, long id)
    {
        var user = LikeEndpoints.UserId(ctx);
        return db.NamedLists.Where(l => l.Id == id && (l.UserId == user || l.Shared));
    }

    private static string? Name(ListBody body) => body.Name?.Trim() is { Length: > 0 and <= MaxName } name ? name : null;
    private static IResult BadName() => Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [$"From 1 to {MaxName} characters."] });
    private static IResult Full(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);
    private static IResult Gone() => Results.Json(new { error = "This list is gone, or isn't yours." }, statusCode: StatusCodes.Status404NotFound);
}
