using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

/// <summary>Coming: null: no answer yet.</summary>
public sealed record NightGuest(string Name, bool? Coming);
/// <summary>MEDIA-99: Kind: movie or show. Host: who planned it; Mine: that is this account, which has no answer to give (Coming). Open: it can be started now.</summary>
public sealed record NightOut(long Id, string Kind, Guid InstanceId, int ItemId, string Title, string Note, DateTimeOffset At, string Host, bool Mine, bool? Coming, List<NightGuest> Guests, bool Open);
public sealed record NightBody(Guid InstanceId, int ItemId, DateTimeOffset At, List<int>? Users, string? Note);
public sealed record NightAnswer(bool? Coming);
/// <summary>Users: who is invited too, now.</summary>
public sealed record NightChange(DateTimeOffset At, string? Note, List<int>? Users = null);

/// <summary>MEDIA-99: watching together, planned. The room (WATCH-45) is made when the first one presses Start; which it is, is kept in memory.</summary>
public sealed class MovieNights(Together rooms, TimeProvider clock)
{
    public const int MaxNote = 200, MaxPlanned = 20, MaxDays = 365, MostPast = 50;
    /// <summary>When everyone is reminded, from when it can be started, and how long it stays on the page.</summary>
    public static readonly TimeSpan Remind = TimeSpan.FromMinutes(10), Opens = TimeSpan.FromMinutes(30), Over = TimeSpan.FromHours(6);

    private readonly Lock _gate = new();
    private readonly Dictionary<long, string> _codes = [];

    /// <summary>The room everybody goes to, however many press Start at once; null: there are too many rooms.</summary>
    private string? Room(long night, Together.Title title)
    {
        lock (_gate)
        {
            if (_codes.TryGetValue(night, out var code) && rooms.Find(code) is not null) return code;
            if (rooms.Start(title, 0, false) is not { } room) return null;
            return _codes[night] = room.Code;
        }
    }
    private Together.State? Running(long night) { lock (_gate) return _codes.TryGetValue(night, out var code) ? rooms.Find(code)?.Now() : null; }

    private static string Link(Together.State room) => $"/watch/{room.App}/{room.InstanceId}/{room.ItemId}?together={room.Code}";

    /// <summary>Tells who planned it and everyone who didn't say no, once. One that is over already is only marked.</summary>
    public async Task SendReminders(HuntarrDb db, WebPush push, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var (soon, late) = (now + Remind, now - Remind);
        foreach (var night in await db.MovieNights.AsNoTracking().Where(n => !n.Reminded && n.At <= soon).ToListAsync(ct))
        {
            if (await db.MovieNights.Where(n => n.Id == night.Id && !n.Reminded).ExecuteUpdateAsync(u => u.SetProperty(n => n.Reminded, true), ct) == 0) continue; // first: once at most, also with two checks at a time
            if (night.At < late) continue; // RnHuntarr was off
            var to = await db.MovieNightGuests.Where(g => g.NightId == night.Id && g.Coming != false).Select(g => g.UserId).ToListAsync(ct);
            await push.Tell(PushKinds.Recommended, [.. to, night.UserId], $"{night.Title} at {Local(night.At, clock):HH:mm}", "Open this to watch it together.", Page(night.Id), night.UserId, hold: false);
        }
    }

    private static string Page(long night) => $"/media/nights?night={night}";
    private static DateTime Local(DateTime at, TimeProvider clock) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at, DateTimeKind.Utc), clock.LocalTimeZone);
    private static string When(DateTime at, TimeProvider clock) => Local(at, clock).ToString("dddd d MMMM, HH:mm", CultureInfo.InvariantCulture);

    /// <summary>What this account planned or was asked to, not over yet, the next first; or what is over (MEDIA-103), the last first.</summary>
    internal static async Task<List<NightOut>> Of(int user, HuntarrDb db, TimeProvider clock, CancellationToken ct, bool past = false)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now - Over;
        var mine = db.MovieNights.AsNoTracking().Where(n => n.At > since != past && (n.UserId == user || db.MovieNightGuests.Any(g => g.NightId == n.Id && g.UserId == user)))
            .Join(db.Instances.Where(i => i.DeletedAt == null), n => n.InstanceId, i => i.Id, (n, i) => new { n, i.App });
        var nights = await (past ? mine.OrderByDescending(x => x.n.At).Take(MostPast) : mine.OrderBy(x => x.n.At)).ToListAsync(ct);
        var ids = nights.ConvertAll(x => x.n.Id);
        var guests = (await db.MovieNightGuests.AsNoTracking().Where(g => ids.Contains(g.NightId)).Join(db.Users, g => g.UserId, u => u.Id, (g, u) => new { g.NightId, g.UserId, g.Coming, u.Username }).ToListAsync(ct)).ToLookup(g => g.NightId);
        var hosts = nights.Select(x => x.n.UserId).Distinct().ToList();
        var names = await db.Users.Where(u => hosts.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
        return nights.ConvertAll(x => new NightOut(x.n.Id, x.App == ArrApp.Radarr ? "movie" : "show", x.n.InstanceId, x.n.ItemId, x.n.Title, x.n.Note, MediaPlan.Utc(x.n.At), names.GetValueOrDefault(x.n.UserId, "?"), x.n.UserId == user,
            guests[x.n.Id].FirstOrDefault(g => g.UserId == user)?.Coming, [.. guests[x.n.Id].OrderBy(g => g.Username, StringComparer.OrdinalIgnoreCase).Select(g => new NightGuest(g.Username, g.Coming))], !past && x.n.At <= now + Opens));
    }

    public static void MapNightEndpoints(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/nights", (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) => Of(LikeEndpoints.UserId(ctx), db, clock, ct));

        app.MapGet("/api/media/nights/past", (HttpContext ctx, HuntarrDb db, TimeProvider clock, CancellationToken ct) => Of(LikeEndpoints.UserId(ctx), db, clock, ct, past: true));

        app.MapPost("/api/media/nights", (NightBody body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, WebPush push, TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(null, body.InstanceId, db, arr, ct, async (client, i) =>
            {
                var (user, now, at, note) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime, body.At.UtcDateTime, body.Note?.Trim() ?? "");
                if (Wrong(at, note, now) is { } wrong) return wrong;
                if (i.App == ArrApp.Lidarr || await Inbox.Title(ctx, cache, i, client, body.ItemId, false, ct) is not { } title) return Results.NotFound(); // its name comes from the *arr
                var others = await Inbox.Others(db, ctx, Inbox.Sees(title, ages.Of(i.Id, body.ItemId)), ct);
                var to = (body.Users ?? []).Distinct().Where(u => others.Exists(o => o.Id == u)).ToList();
                if (to.Count == 0) return Bad("users", "Pick who it is for.");
                if (await db.MovieNights.CountAsync(n => n.UserId == user && n.At > now, ct) >= MaxPlanned) return Error(StatusCodes.Status409Conflict, $"You planned {MaxPlanned} already, which is the most.");
                var night = new MovieNight { UserId = user, InstanceId = i.Id, ItemId = body.ItemId, Title = title.Name, Note = note, At = at, CreatedAt = now, Reminded = at <= now + Remind }; // the invitation is news enough then
                await using (var all = await db.Database.BeginTransactionAsync(ct))
                {
                    db.MovieNights.Add(night);
                    await db.SaveChangesAsync(ct);
                    db.MovieNightGuests.AddRange(to.Select(u => new MovieNightGuest { NightId = night.Id, UserId = u }));
                    await db.SaveChangesAsync(ct);
                    await all.CommitAsync(ct);
                }
                await push.Tell(PushKinds.Recommended, to, $"{Name(ctx)} invites you to {title.Name}", $"{When(at, clock)}{(note.Length > 0 ? $". “{note}”" : "")}. Open this to answer.", Page(night.Id), user);
                return Results.Ok(new { night.Id });
            }));

        app.MapPost("/api/media/nights/{nightId:long}/answer", async (long nightId, NightAnswer body, HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
        {
            if (body.Coming is not { } coming) return Bad("coming", "Required.");
            var user = LikeEndpoints.UserId(ctx);
            if (await db.MovieNights.AsNoTracking().SingleOrDefaultAsync(n => n.Id == nightId, ct) is not { } night) return Gone();
            var mine = db.MovieNightGuests.Where(g => g.NightId == nightId && g.UserId == user);
            if (!await mine.AnyAsync(ct)) return Gone();
            // told once for each change of mind
            if (await mine.Where(g => g.Coming == null || g.Coming != coming).ExecuteUpdateAsync(u => u.SetProperty(g => g.Coming, coming), ct) > 0)
                push.Send(PushKinds.Recommended, night.UserId, $"{Name(ctx)} {(coming ? "comes" : "can't come")} to {night.Title}", When(night.At, clock), Page(nightId));
            return Results.NoContent();
        });

        // Another time, or another note. Who said yes still comes, and is told; who said no is asked again, as it may suit them now.
        app.MapPut("/api/media/nights/{nightId:long}", async (long nightId, NightChange body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TitleAges ages, WebPush push, TimeProvider clock, CancellationToken ct) =>
        {
            var (user, now, at, note) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime, body.At.UtcDateTime, body.Note?.Trim() ?? "");
            if (await db.MovieNights.SingleOrDefaultAsync(n => n.Id == nightId && n.UserId == user, ct) is not { } night || night.At <= now - Over) return Gone();
            var moved = Math.Abs((at - night.At).TotalMinutes) >= 1; // the page's field has whole minutes
            if (Wrong(moved ? at : now, note, now) is { } wrong) return wrong;
            var invited = await db.MovieNightGuests.Where(g => g.NightId == nightId).Select(g => g.UserId).ToListAsync(ct);
            List<int> more = [];
            if (body.Users is { Count: > 0 } users)
            {
                var asked = await LibraryEndpoints.With(null, night.InstanceId, db, arr, ct, async (client, i) =>
                {
                    if (await Inbox.Title(ctx, cache, i, client, night.ItemId, false, ct) is not { } title) return Results.NotFound();
                    more = [.. (await Inbox.Others(db, ctx, Inbox.Sees(title, ages.Of(i.Id, night.ItemId)), ct)).Select(o => o.Id).Intersect(users).Except(invited)];
                    return Results.NoContent();
                });
                if (asked is not Microsoft.AspNetCore.Http.HttpResults.NoContent) return asked;
            }
            db.MovieNightGuests.AddRange(more.Select(u => new MovieNightGuest { NightId = nightId, UserId = u }));
            night.Note = note;
            if (moved) (night.At, night.Reminded) = (at, at <= now + Remind);
            await db.SaveChangesAsync(ct);
            var text = $"{When(night.At, clock)}{(note.Length > 0 ? $". “{note}”" : "")}";
            if (more.Count > 0) await push.Tell(PushKinds.Recommended, more, $"{Name(ctx)} invites you to {night.Title}", $"{text}. Open this to answer.", Page(nightId), user);
            if (!moved) return Results.NoContent();
            await db.MovieNightGuests.Where(g => g.NightId == nightId && g.Coming == false).ExecuteUpdateAsync(u => u.SetProperty(g => g.Coming, (bool?)null), CancellationToken.None);
            await push.Tell(PushKinds.Recommended, invited, $"{Name(ctx)} moved {night.Title}", $"Now {text}. Open this if you can't come, or now can.", Page(nightId), user);
            return Results.NoContent();
        });

        app.MapDelete("/api/media/nights/{nightId:long}", async (long nightId, HttpContext ctx, HuntarrDb db, WebPush push, TimeProvider clock, CancellationToken ct) =>
        {
            var user = LikeEndpoints.UserId(ctx);
            if (await db.MovieNights.AsNoTracking().SingleOrDefaultAsync(n => n.Id == nightId && n.UserId == user, ct) is not { } night) return Gone();
            var to = await db.MovieNightGuests.Where(g => g.NightId == nightId && g.Coming != false).Select(g => g.UserId).ToListAsync(ct);
            if (await db.MovieNights.Where(n => n.Id == nightId).ExecuteDeleteAsync(ct) == 0) return Gone();
            await db.MovieNightGuests.Where(g => g.NightId == nightId).ExecuteDeleteAsync(CancellationToken.None);
            if (to.Count > 0 && night.At > clock.GetUtcNow().UtcDateTime) await push.Tell(PushKinds.Recommended, to, $"{Name(ctx)} called off {night.Title}", When(night.At, clock), "/media/nights", user);
            return Results.NoContent();
        });

        // Where everybody goes to watch it in step: of a show, the episode whoever starts it is at.
        app.MapPost("/api/media/nights/{nightId:long}/start", async (long nightId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, MovieNights nights, TimeProvider clock, CancellationToken ct) =>
        {
            if ((await Of(LikeEndpoints.UserId(ctx), db, clock, ct)).Find(n => n.Id == nightId) is not { } night) return Gone();
            if (!night.Open) return Error(StatusCodes.Status409Conflict, "It can be started half an hour before.");
            if (nights.Running(nightId) is { } there) return Results.Ok(new { url = Link(there) });
            return await LibraryEndpoints.With(null, night.InstanceId, db, arr, ct, async (client, i) =>
            {
                if (await PickEndpoints.ToPlay(ctx, db, cache, client, i, night.ItemId, night.Title, ct) is not { } play) return Error(StatusCodes.Status409Conflict, "It isn't here to play.");
                return nights.Room(nightId, play) is null || nights.Running(nightId) is not { } room ? Error(StatusCodes.Status429TooManyRequests, "Too many people are watching together.") : Results.Ok(new { url = Link(room) });
            });
        });
    }

    private static IResult? Wrong(DateTime at, string note, DateTime now) =>
        at < now - TimeSpan.FromMinutes(1) || at > now.AddDays(MaxDays) ? Bad("at", "Pick a day and time from now on, at most a year ahead.")
        : note.Length > MaxNote ? Bad("note", $"At most {MaxNote} characters.") : null;
    private static string Name(HttpContext ctx) => ctx.User.Identity?.Name ?? "Someone";
    private static IResult Bad(string field, string error) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });
    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
    private static IResult Gone() => Error(StatusCodes.Status404NotFound, "This was called off, or is over.");
}
