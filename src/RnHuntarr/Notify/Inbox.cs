using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;

namespace RnHuntarr.Notify;

public sealed record InboxCount(int Unread);
public sealed record InboxOut(long Id, string Kind, string Title, string Body, string Url, DateTimeOffset CreatedAt, bool Read, bool Reply = false, int? From = null); // From: USERS-44, the account that sent it
/// <summary>MEDIA-89: What: "liked", or "done": watched or listened to it.</summary>
public sealed record ReplyBody(string? What);
/// <summary>MEDIA-67, 88: something here to tell others about, with its page. Rating: null for music, which has none.</summary>
public sealed record NamedTitle(string Name, string? Rating, string Url, bool Music = false);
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
                .Select(Out).ToList();
        });
        // MEDIA-89: the last recommendation of a page's title that wasn't answered, for that page; 204: none.
        app.MapGet("/api/messages/recommended", async (string url, HttpContext ctx, HuntarrDb db, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            return await db.InboxMessages.AsNoTracking().Where(m => m.UserId == user && m.Url == url && m.Subject != "" && !m.Answered).OrderByDescending(m => m.Id).FirstOrDefaultAsync(ct) is { } m ? Results.Ok(Out(m)) : Results.NoContent();
        });
        app.MapPost("/api/messages/{messageId:long}/reply", async (long messageId, ReplyBody body, HttpContext ctx, HuntarrDb db, WebPush push, CancellationToken ct) =>
        {
            if (body.What is not ("liked" or "done")) return Results.ValidationProblem(new Dictionary<string, string[]> { ["what"] = ["Use liked or done."] });
            var user = LikeEndpoints.UserId(ctx);
            if (await db.InboxMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == messageId && m.UserId == user && m.Subject != "", ct) is not { FromUser: { } from } message) return Results.NotFound();
            // in the database, so it is answered once
            if (await db.InboxMessages.Where(m => m.Id == messageId && !m.Answered).ExecuteUpdateAsync(u => u.SetProperty(m => m.Answered, true).SetProperty(m => m.Read, true), ct) == 0)
                return Results.Json(new { error = "You answered this already." }, statusCode: StatusCodes.Status409Conflict);
            var did = body.What == "liked" ? "likes" : message.Url.StartsWith("/media/music/", StringComparison.Ordinal) ? "listened to" : "watched";
            push.Send(PushKinds.Recommended, from, $"{ctx.User.Identity?.Name ?? "Someone"} {did} {message.Subject}", "You recommended it.", message.Url);
            return Results.NoContent();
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
        app.MapGet("/api/media/{id:guid}/recommend/{itemId:int}", (Guid id, int itemId, bool? album, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
                await Title(ctx, cache, i, client, itemId, album == true, ct) is not { } title ? Results.NotFound() : Results.Ok(await Others(db, ctx, Sees(title, ages.Of(i.Id, itemId)), ct))));

        app.MapPost("/api/media/{id:guid}/recommend/{itemId:int}", (Guid id, int itemId, bool? album, RecommendBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, WebPush push,
                TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, i) =>
            {
                var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
                if (note?.Length > MaxNote) return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [$"At most {MaxNote} characters."] });
                if (await Title(ctx, cache, i, client, itemId, album == true, ct) is not { } title) return Results.NotFound(); // its name comes from the *arr, not from the request
                var others = await Others(db, ctx, Sees(title, ages.Of(i.Id, itemId)), ct);
                return await Tell(db, push, clock, ctx, body, others, title.Url, $"recommends {title.Name}", note is null ? "" : $"“{note}”", title.Name, "You recommended it already, and they haven't read that yet.", ct);
            }));

        // MEDIA-87: who watched a movie or an episode too, on the same screen. They get a message with which they mark it for themselves.
        app.MapGet("/api/media/{id:guid}/watched-with/{itemId:int}", (Guid id, int itemId, HttpContext ctx, CancellationToken ct) =>
            Together(id, itemId, ctx, (others, _, _) => Task.FromResult(Results.Ok(others)), ct));
        app.MapPost("/api/media/{id:guid}/watched-with/{itemId:int}", (Guid id, int itemId, RecommendBody body, HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
            Together(id, itemId, ctx, (others, name, url) => Tell(db, push, clock, ctx, body, others, url, $"watched {name} with you", "Open this to mark it as watched for you too.", "", "They were told already.", ct), ct));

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

    private static InboxOut Out(InboxMessage m) => new(m.Id, m.Kind, m.Title, m.Body, m.Url, MediaPlan.Utc(m.CreatedAt), m.Read, m.Subject.Length > 0 && !m.Answered, m.FromUser);

    /// <summary>One message to those picked of <paramref name="others"/>, unless they have it unread. <paramref name="subject"/>: MEDIA-89.</summary>
    private static async Task<IResult> Tell(HuntarrDb db, WebPush push, TimeProvider clock, HttpContext ctx, RecommendBody body, List<AccountName> others, string url, string did, string text, string subject, string again, CancellationToken ct)
    {
        var to = (body.Users ?? []).Distinct().Where(u => others.Exists(o => o.Id == u)).ToList();
        if (to.Count == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["users"] = ["Pick who it is for."] });
        var (me, since) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime.AddDays(-1));
        if (await db.InboxMessages.CountAsync(m => m.FromUser == me && m.CreatedAt > since, ct) + to.Count > PerDay)
            return Results.Json(new { error = $"You can recommend {PerDay} times a day." }, statusCode: StatusCodes.Status409Conflict);
        var waiting = await db.InboxMessages.Where(m => m.FromUser == me && m.Url == url && !m.Read && to.Contains(m.UserId)).Select(m => m.UserId).ToListAsync(ct);
        to.RemoveAll(waiting.Contains);
        if (to.Count == 0) return Results.Json(new { error = again }, statusCode: StatusCodes.Status409Conflict);
        var name = await db.Users.Where(u => u.Id == me).Select(u => u.Username).SingleOrDefaultAsync(ct) ?? "Someone";
        await push.Tell(PushKinds.Recommended, to, $"{name} {did}", text, url, me, subject: subject);
        return Results.Ok(new Recommended(to.Count));
    }

    /// <summary>MEDIA-87: the item is a movie or an episode.</summary>
    private static Task<IResult> Together(Guid id, int item, HttpContext ctx, Func<List<AccountName>, string, string, Task<IResult>> then, CancellationToken ct)
    {
        var s = ctx.RequestServices;
        var db = s.GetRequiredService<HuntarrDb>();
        return LibraryEndpoints.With(null, id, db, s.GetRequiredService<ArrClientFactory>(), ct, async (client, i) =>
        {
            if (i.App == ArrApp.Lidarr) return Results.NotFound();
            var episode = i.App == ArrApp.Sonarr ? await client.Get<SonarrEpisode>($"episode/{item}", ct) : null;
            var of = episode?.SeriesId ?? item;
            if (await Title(ctx, s.GetRequiredService<ArrCache>(), i, client, of, false, ct) is not { } title) return Results.NotFound();
            return await then(await Others(db, ctx, Sees(title, s.GetRequiredService<TitleAges>().Of(id, of)), ct), episode is null ? title.Name : $"{title.Name} S{episode.SeasonNumber:00}E{episode.EpisodeNumber:00}",
                episode is null ? $"{title.Url}?watched={item}" : $"{title.Url}/{episode.SeasonNumber}?watched={item}");
        });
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
        if (what == "listen") // PLAY-47: music has no age limit
            return s.GetRequiredService<ListenRooms>().Find(code)?.Now() is { } music ? await then(await Away(music.Members, _ => true), "invites you to listen to music together", $"/media/listen?code={music.Code}") : gone;
        if (what != "watch" || s.GetRequiredService<Together>().Find(code)?.Now() is not { } room) return gone;
        return await LibraryEndpoints.With(null, room.InstanceId, db, s.GetRequiredService<ArrClientFactory>(), ct, async (client, i) =>
        {
            var item = i.App == ArrApp.Sonarr ? (await client.Get<SonarrEpisode>($"episode/{room.ItemId}", ct)).SeriesId : room.ItemId;
            return await Title(ctx, s.GetRequiredService<ArrCache>(), i, client, item, false, ct) is { } title
                ? await then(await Away(room.Members.Select(m => m.Name), Sees(title, s.GetRequiredService<TitleAges>().Of(i.Id, item))), $"invites you to watch {room.Title} together", $"/watch/{room.App}/{room.InstanceId}/{room.ItemId}?together={room.Code}") : gone;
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

    /// <param name="album">MEDIA-88: of a Lidarr, the item is an album, else an artist.</param>
    internal static async Task<NamedTitle?> Title(HttpContext ctx, ArrCache cache, Instance i, ArrClient client, int item, bool album, CancellationToken ct)
    {
        static string Named(string title, int year) => year > 0 ? $"{title} ({year})" : title;
        if (i.App == ArrApp.Radarr) return (await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Find(m => m.Id == item) is { } m ? new(Named(m.Title, m.Year), m.Certification, $"/media/movie/{i.Id}/{item}") : null;
        if (i.App == ArrApp.Sonarr) return (await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Find(s => s.Id == item) is { } s ? new(Named(s.Title, s.Year), s.Certification, $"/media/show/{i.Id}/{item}") : null;
        if (i.App != ArrApp.Lidarr) return null;
        var of = album ? (await LibraryEndpoints.AllAlbums(cache, i, client, false, ct)).Value.Find(a => a.Id == item) : null;
        if (album && of is null) return null;
        return (await LibraryEndpoints.Artists(cache, i, client, false, ct)).Value.Find(a => a.Id == (of?.ArtistId ?? item)) is { } artist
            ? new(of is null ? artist.ArtistName : $"{of.Title} by {artist.ArtistName}", null, $"/media/music/{i.Id}/{artist.Id}{(of is null ? "" : $"/{of.Id}")}", true) : null;
    }

    internal static Func<int?, bool> Sees(NamedTitle title, int? age) => limit => title.Music || AgeLimit.Allows(limit, title.Rating, age);

    /// <param name="sees">Whether an account with this age limit may.</param>
    internal static async Task<List<AccountName>> Others(HuntarrDb db, HttpContext ctx, Func<int?, bool> sees, CancellationToken ct)
    {
        var me = LikeEndpoints.UserId(ctx);
        return [.. (await db.Users.AsNoTracking().Where(u => u.Id != me).Select(u => new { u.Id, u.Username, Limit = u.Role == UserRole.User ? u.MaxAge : null }).ToListAsync(ct))
            .Where(u => sees(u.Limit)).OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(u => new AccountName(u.Id, u.Username))];
    }
}
