using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;

namespace RnHuntarr.Notify;

public sealed record InboxCount(int Unread);
public sealed record InboxOut(long Id, string Kind, string Title, string Body, string Url, DateTimeOffset CreatedAt, bool Read);
/// <summary>One by its Id, those about a page by its Url (NOTIFY-24), or without either all of them.</summary>
public sealed record InboxRead(long? Id, string? Url = null);
/// <summary>NOTIFY-25: what Undo asks back; null: there was nothing.</summary>
public sealed record InboxRemoved(long? Undo);
public sealed record AccountName(int Id, string Username);
/// <summary>Users: the accounts it is for.</summary>
public sealed record RecommendBody(List<int>? Users, string? Note);
public sealed record Recommended(int Told);

/// <summary>NOTIFY-23: every message to an account, to read in the app; MEDIA-67, 83: what accounts recommend and invite each other to.</summary>
public static class Inbox
{
    /// <summary>How many the page shows, how long they are kept, and how many times a day an account can recommend and invite.</summary>
    public const int Shown = 200, KeepDays = 90, MaxNote = 300, PerDay = 50;

    public static void MapInboxEndpoints(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/messages", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            return (await db.InboxMessages.AsNoTracking().Where(m => m.UserId == user).OrderByDescending(m => m.Id).Take(Shown).ToListAsync(ct))
                .Select(m => new InboxOut(m.Id, m.Kind, m.Title, m.Body, m.Url, MediaPlan.Utc(m.CreatedAt), m.Read)).ToList();
        });
        app.MapGet("/api/messages/count", async (HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            return new InboxCount(await db.InboxMessages.CountAsync(m => m.UserId == user && !m.Read, ct));
        });
        app.MapPost("/api/messages/read", async (InboxRead body, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            await db.InboxMessages.Where(m => m.UserId == user && !m.Read && (body.Id == null || m.Id == body.Id) && (body.Url == null || m.Url == body.Url)).ExecuteUpdateAsync(u => u.SetProperty(m => m.Read, true), ct);
            return Results.NoContent();
        });
        app.MapDelete("/api/messages/{messageId:long}", async (long messageId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
            await Remove(db, removed, LikeEndpoints.UserId(ctx), m => m.Id == messageId, ct));
        app.MapDelete("/api/messages", async (HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) => await Remove(db, removed, LikeEndpoints.UserId(ctx), _ => true, ct));
        app.MapPost("/api/messages/{messageId:long}/restore", async (long messageId, HttpContext ctx, HuntarrDb db, RemovedRows removed, CancellationToken ct) =>
        {
            if (removed.Take<List<InboxMessage>>(messageId, LikeEndpoints.UserId(ctx)) is not { } rows) return Results.Json(new { error = "These messages can't be brought back any more." }, statusCode: StatusCodes.Status404NotFound);
            db.InboxMessages.AddRange(rows);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // MEDIA-67: whom a title can be recommended to: everyone else, but those whose age limit keeps it from them.
        app.MapGet("/api/media/{id:guid}/recommend/{itemId:int}", (Guid id, int itemId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
                await Title(ctx, cache, i, client, itemId, ct) is not { } title ? Results.NotFound() : Results.Ok(await Others(db, ctx, Sees(title.Rating, ages.Of(i.Id, itemId)), ct))));

        app.MapPost("/api/media/{id:guid}/recommend/{itemId:int}", (Guid id, int itemId, RecommendBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, WebPush push,
                TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
            {
                var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
                if (note?.Length > MaxNote) return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [$"At most {MaxNote} characters."] });
                if (await Title(ctx, cache, i, client, itemId, ct) is not { } title) return Results.NotFound(); // its name comes from the *arr, not from the request
                var others = (await Others(db, ctx, Sees(title.Rating, ages.Of(i.Id, itemId)), ct)).Select(o => o.Id).ToHashSet();
                var to = (body.Users ?? []).Distinct().Where(others.Contains).ToList();
                if (to.Count == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["users"] = ["Pick who it is for."] });
                var (me, since, url) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime.AddDays(-1), $"/media/{(i.App == ArrApp.Radarr ? "movie" : "show")}/{id}/{itemId}");
                if (await db.InboxMessages.CountAsync(m => m.FromUser == me && m.CreatedAt > since, ct) + to.Count > PerDay)
                    return Results.Json(new { error = $"You can recommend {PerDay} times a day." }, statusCode: StatusCodes.Status409Conflict);
                var waiting = await db.InboxMessages.Where(m => m.FromUser == me && m.Url == url && !m.Read && to.Contains(m.UserId)).Select(m => m.UserId).ToListAsync(ct);
                to.RemoveAll(waiting.Contains);
                if (to.Count == 0) return Results.Json(new { error = "You recommended it already, and they haven't read that yet." }, statusCode: StatusCodes.Status409Conflict);
                var name = await db.Users.Where(u => u.Id == me).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone";
                await push.Tell(PushKinds.Recommended, to, $"{name} recommends {title.Name}", note is null ? "" : $"“{note}”", url, me);
                return Results.Ok(new Recommended(to.Count));
            }));

        // MEDIA-83: who can be asked to come to a room (what: pick, MEDIA-77, or watch, WATCH-45), and asking them.
        app.MapGet("/api/media/invite/{what}/{code}", (string what, string code, HttpContext ctx, CancellationToken ct) =>
            Invite(what, code, ctx, (others, _, _) => Task.FromResult(Results.Ok(others)), ct));
        app.MapPost("/api/media/invite/{what}/{code}", (string what, string code, RecommendBody body, HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
            Invite(what, code, ctx, async (others, title, url) =>
            {
                var to = (body.Users ?? []).Distinct().Where(u => others.Exists(o => o.Id == u)).ToList();
                if (to.Count == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["users"] = ["Pick who it is for."] });
                var (me, since) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime.AddDays(-1));
                if (await db.InboxMessages.CountAsync(m => m.FromUser == me && m.CreatedAt > since, ct) + to.Count > PerDay)
                    return Results.Json(new { error = $"You can invite and recommend {PerDay} times a day." }, statusCode: StatusCodes.Status409Conflict);
                var waiting = await db.InboxMessages.Where(m => m.FromUser == me && m.Url == url && !m.Read && to.Contains(m.UserId)).Select(m => m.UserId).ToListAsync(ct);
                to.RemoveAll(waiting.Contains); // they know
                if (to.Count > 0) await push.Tell(PushKinds.Recommended, to, $"{ctx.User.Identity?.Name ?? "Someone"} {title}", "Open this to join in.", url, me, hold: false);
                return Results.NoContent();
            }, ct));
    }

    /// <summary>Those who aren't in the room yet and may see what plays there. Whoever may not see it can't invite to it either.</summary>
    private static async Task<IResult> Invite(string what, string code, HttpContext ctx, Func<List<AccountName>, string, string, Task<IResult>> then, CancellationToken ct)
    {
        var s = ctx.RequestServices;
        var db = s.GetRequiredService<HuntarrDb>();
        var gone = Results.Json(new { error = "Nobody is there any more." }, statusCode: StatusCodes.Status404NotFound);
        async Task<List<AccountName>> Away(IEnumerable<string> there, Func<int?, bool> sees) => [.. (await Others(db, ctx, sees, ct)).ExceptBy(there, o => o.Username)];
        if (what == "pick") // a title somebody may not see goes for all, so anyone can come
            return s.GetRequiredService<Picks>().Find(code)?.Now() is { } pick ? await then(await Away(pick.Members.Select(m => m.Name), _ => true), $"wants to pick a {pick.Kind} with you", $"/media/pick?code={pick.Code}") : gone;
        if (what != "watch" || s.GetRequiredService<Together>().Find(code)?.Now() is not { } room) return gone;
        return await LibraryEndpoints.With(null, room.InstanceId, db, s.GetRequiredService<ArrClientFactory>(), ct, async (client, i) =>
        {
            var item = i.App == ArrApp.Sonarr ? (await client.Get<SonarrEpisode>($"episode/{room.ItemId}", ct)).SeriesId : room.ItemId;
            return await Title(ctx, s.GetRequiredService<ArrCache>(), i, client, item, ct) is { } title
                ? await then(await Away(room.Members.Select(m => m.Name), Sees(title.Rating, s.GetRequiredService<TitleAges>().Of(i.Id, item))), $"invites you to watch {room.Title} together", $"/watch/{room.App}/{room.InstanceId}/{room.ItemId}?together={room.Code}") : gone;
        });
    }

    /// <summary>NOTIFY-25: they are kept together for Undo, by the newest one's id.</summary>
    private static async Task<InboxRemoved> Remove(HuntarrDb db, RemovedRows removed, int user, Expression<Func<InboxMessage, bool>> which, CancellationToken ct)
    {
        var rows = await db.InboxMessages.AsNoTracking().Where(m => m.UserId == user).Where(which).ToListAsync(ct);
        if (rows.Count == 0) return new(null);
        var last = rows.Max(m => m.Id); // one that comes in just now stays
        await db.InboxMessages.Where(m => m.UserId == user && m.Id <= last).Where(which).ExecuteDeleteAsync(ct);
        removed.Keep(last, rows, user);
        return new(last);
    }

    private static async Task<(string Name, string? Rating)?> Title(HttpContext ctx, ArrCache cache, Instance i, ArrClient client, int item, CancellationToken ct)
    {
        static string Named(string title, int year) => year > 0 ? $"{title} ({year})" : title;
        if (i.App == ArrApp.Radarr) return (await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Find(m => m.Id == item) is { } m ? (Named(m.Title, m.Year), m.Certification) : null;
        if (i.App == ArrApp.Sonarr) return (await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Find(s => s.Id == item) is { } s ? (Named(s.Title, s.Year), s.Certification) : null;
        return null;
    }

    private static Func<int?, bool> Sees(string? rating, int? age) => limit => AgeLimit.Allows(limit, rating, age);

    /// <param name="sees">Whether an account with this age limit may.</param>
    private static async Task<List<AccountName>> Others(HuntarrDb db, HttpContext ctx, Func<int?, bool> sees, CancellationToken ct)
    {
        var me = LikeEndpoints.UserId(ctx);
        return [.. (await db.Users.AsNoTracking().Where(u => u.Id != me).Select(u => new { u.Id, u.Username, Limit = u.Role == UserRole.User ? u.MaxAge : null }).ToListAsync(ct))
            .Where(u => sees(u.Limit)).OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(u => new AccountName(u.Id, u.Username))];
    }
}
