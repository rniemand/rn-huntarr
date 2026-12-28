using System.Collections.Concurrent;
using System.Security.Cryptography;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Watch;
using Microsoft.EntityFrameworkCore;

namespace RnHuntarr.Media;

public sealed record PickCard(string Kind, Guid InstanceId, int Id, string Title, int Year, string? Poster, int Runtime, double? Rating, List<string> Genres);
/// <summary>Voted: how many titles they said something about; Done: about all.</summary>
public sealed record PickMember(string Name, int Voted, bool Done);
public sealed record PickBest(PickCard Card, int Yes);
/// <summary>Cards: a number that changes with the titles, which are read again then; Match: everybody who is there said yes; Best: once everybody is done without one; Watch: where everybody goes to watch the match in step (MEDIA-82).</summary>
public sealed record PickState(string Code, string Kind, int Cards, List<PickMember> Members, PickCard? Match, List<PickBest> Best, string? Watch = null);
/// <summary>Voted: what this member said already, so a reload goes on where it was.</summary>
public sealed record PickJoined(Guid Member, List<PickCard> Titles, List<bool?> Voted, PickState State);
/// <summary>MEDIA-84: Under: minutes, of a show an episode's; what has no known length is left out then.</summary>
public sealed record PickStart(string Kind, bool Unseen = true, int? Under = null, string? Genre = null);
public sealed record PickJoin(Guid? Member = null);
public sealed record PickVote(Guid Member, Guid InstanceId, int Id, bool Yes);
public sealed record PickWatch(Guid Member, Guid InstanceId, int Id);
public sealed record PickAgain(Guid Member, Guid InstanceId, int Id);

/// <summary>MEDIA-77: people choosing something to watch, each on their own device: the first title everybody says yes to. In memory: a restart ends it.</summary>
public sealed class Picks(TimeProvider clock)
{
    public const int MaxRooms = 50, MaxMembers = 20, Titles = 40;
    /// <summary>Who wasn't heard of for this long isn't there any more: a phone that sleeps for a moment still is.</summary>
    public static readonly TimeSpan Away = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan Empty = TimeSpan.FromMinutes(10);

    private sealed class Member(string name) { public readonly string Name = name; public DateTimeOffset Seen; public readonly Dictionary<(Guid, int), bool> Votes = []; }

    public sealed class Room
    {
        private readonly TimeProvider _clock;
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, Member> _members = [];
        private List<PickCard> _pool; // in the order everybody gets them; the first so many are what is chosen from
        private int _cards = 1;
        private (Guid, int)? _match;
        private (string Code, string Link)? _watch;
        private DateTimeOffset _heard;
        public string Code { get; }
        public string Kind { get; }
        public bool Unseen { get; }

        internal Room(string code, string kind, bool unseen, List<PickCard> pool, TimeProvider clock) => (Code, Kind, Unseen, _pool, _clock, _heard) = (code, kind, unseen, pool, clock, clock.GetUtcNow());

        private static (Guid, int) Key(PickCard c) => (c.InstanceId, c.Id);
        private List<PickCard> Deck => [.. _pool.Take(Titles)];
        private List<Member> There => [.. _members.Values.Where(m => _clock.GetUtcNow() - m.Seen < Away)];
        private void Hear(Member m) => m.Seen = _heard = _clock.GetUtcNow();

        public bool Expired { get { lock (_gate) return _clock.GetUtcNow() - _heard > Empty; } }

        /// <param name="may">The titles this account may see, and with Unseen hasn't seen: the others go, for everybody.</param>
        public PickJoined? Join(Guid? member, string name, IReadOnlySet<(Guid, int)> may)
        {
            lock (_gate)
            {
                if (member is not { } id || !_members.TryGetValue(id, out var me))
                {
                    if (There.Count >= MaxMembers) return null;
                    _members[id = Guid.NewGuid()] = me = new(name);
                }
                Hear(me);
                var before = Deck;
                _pool = [.. _pool.Where(c => may.Contains(Key(c)) || Key(c) == _match)];
                if (!Deck.SequenceEqual(before)) _cards++;
                var deck = Deck;
                return new(id, deck, [.. deck.Select(c => me.Votes.TryGetValue(Key(c), out var yes) ? yes : (bool?)null)], Now());
            }
        }

        /// <summary>null: not a member. It says this one is still there.</summary>
        public PickState? For(Guid member)
        {
            lock (_gate)
            {
                if (!_members.TryGetValue(member, out var me)) return null;
                Hear(me);
                return Now();
            }
        }

        public PickState? Vote(Guid member, Guid instance, int item, bool yes)
        {
            lock (_gate)
            {
                if (!_members.TryGetValue(member, out var me)) return null;
                Hear(me);
                if (_match is null && Deck.Exists(c => Key(c) == (instance, item))) me.Votes[(instance, item)] = yes; // else it came too late
                return Now();
            }
        }

        /// <summary>That one won't do after all: on with the others. The second to say so changes nothing.</summary>
        public PickState? Again(Guid member, Guid instance, int item)
        {
            lock (_gate)
            {
                if (!_members.TryGetValue(member, out var me)) return null;
                Hear(me);
                if (_match == (instance, item))
                {
                    (_match, _watch) = (null, null);
                    _pool.RemoveAll(c => Key(c) == (instance, item));
                    _cards++;
                }
                return Now();
            }
        }

        /// <summary>MEDIA-82: one room for all of them, however many press it. start: makes one, with its code and address; null: there are too many.</summary>
        public PickState? Watch(Guid member, Guid instance, int item, Func<string, bool> open, Func<(string Code, string Link)?> start)
        {
            lock (_gate)
            {
                if (!_members.TryGetValue(member, out var me)) return null;
                Hear(me);
                if (_match == (instance, item) && !(_watch is { } there && open(there.Code))) _watch = start();
                return Now();
            }
        }

        public void Leave(Guid member) { lock (_gate) _members.Remove(member); }

        public PickState Now()
        {
            lock (_gate)
            {
                var (there, deck) = (There, Deck);
                int Yes(PickCard c) => there.Count(m => m.Votes.GetValueOrDefault(Key(c)));
                if (_match is null && there.Count > 1 && deck.Find(c => Yes(c) == there.Count) is { } found) _match = Key(found);
                var members = there.Select(m => (m.Name, Voted: deck.Count(c => m.Votes.ContainsKey(Key(c))))).Select(m => new PickMember(m.Name, m.Voted, m.Voted == deck.Count)).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
                return new(Code, Kind, _cards, members, _match is { } won ? _pool.Find(c => Key(c) == won) : null,
                    _match is null && there.Count > 1 && members.TrueForAll(m => m.Done) ? [.. deck.Select(c => new PickBest(c, Yes(c))).Where(b => b.Yes > 0).OrderByDescending(b => b.Yes).Take(3)] : [], _watch?.Link);
            }
        }
    }

    private readonly ConcurrentDictionary<string, Room> _rooms = new();

    public Room? Find(string code)
    {
        foreach (var (key, room) in _rooms) if (room.Expired) _rooms.TryRemove(key, out _);
        return _rooms.GetValueOrDefault(code);
    }

    /// <summary>null: too many.</summary>
    public Room? Start(string kind, bool unseen, IEnumerable<PickCard> titles)
    {
        if (_rooms.Values.Count(r => !r.Expired) >= MaxRooms) return null;
        var pool = titles.ToArray();
        Random.Shared.Shuffle(pool);
        var room = new Room(RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 10), kind, unseen, [.. pool], clock);
        return _rooms[room.Code] = room;
    }

    /// <summary>Those with somebody in them who are still choosing.</summary>
    public List<PickState> Open() => [.. _rooms.Values.Select(r => r.Now()).Where(s => s.Members.Count > 0 && s.Match is null)];
}

public static class PickEndpoints
{
    public static void MapPickEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/picks", (Picks picks) => picks.Open());

        app.MapPost("/api/media/picks", async (PickStart body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, Picks picks, CancellationToken ct) =>
        {
            if (body.Kind is not ("movie" or "show")) return Error(StatusCodes.Status400BadRequest, "kind must be movie or show.");
            var titles = (await Mine(body.Kind, body.Unseen, ctx, db, arr, cache, ct))
                .Where(t => (body.Under is not { } most || (t.Runtime > 0 && t.Runtime < most)) && (string.IsNullOrEmpty(body.Genre) || t.Genres.Contains(body.Genre)))
                .Select(t => new PickCard(t.Kind, t.InstanceId, t.Id, t.Title, t.Year, t.Poster, t.Runtime, t.Rating, t.Genres)).ToList();
            if (titles.Count < 2) return Error(StatusCodes.Status409Conflict, "There is too little to choose from.");
            return picks.Start(body.Kind, body.Unseen, titles) is { } room ? Results.Ok(room.Now()) : Error(StatusCodes.Status429TooManyRequests, "Too many people are choosing something.");
        });

        app.MapPost("/api/media/picks/{code}/join", async (string code, PickJoin body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, Picks picks, CancellationToken ct) =>
        {
            if (picks.Find(code) is not { } room) return Gone();
            var may = (await Mine(room.Kind, room.Unseen, ctx, db, arr, cache, ct)).Select(t => (t.InstanceId, t.Id)).ToHashSet();
            return room.Join(body.Member, ctx.User.Identity?.Name ?? "?", may) is { } joined ? Results.Ok(joined) : Error(StatusCodes.Status409Conflict, $"{Picks.MaxMembers} people are in it, which is the most.");
        });

        app.MapGet("/api/media/picks/{code}", (string code, Guid member, Picks picks) => picks.Find(code)?.For(member) is { } state ? Results.Ok(state) : Gone());
        app.MapPost("/api/media/picks/{code}/vote", (string code, PickVote body, Picks picks) => picks.Find(code)?.Vote(body.Member, body.InstanceId, body.Id, body.Yes) is { } state ? Results.Ok(state) : Gone());
        app.MapPost("/api/media/picks/{code}/again", (string code, PickAgain body, Picks picks) => picks.Find(code)?.Again(body.Member, body.InstanceId, body.Id) is { } state ? Results.Ok(state) : Gone());
        app.MapPost("/api/media/picks/{code}/watch", (string code, PickWatch body, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, Picks picks, Together rooms, CancellationToken ct) => // MEDIA-82
            picks.Find(code) is not { } room || room.For(body.Member) is not { } now ? Task.FromResult(Gone())
            : now.Match is not { } won || (won.InstanceId, won.Id) != (body.InstanceId, body.Id) ? Task.FromResult(Results.Ok(now)) // turned down meanwhile
            : LibraryEndpoints.With(null, body.InstanceId, db, arr, ct, async (client, i) =>
            {
                if (await ToPlay(ctx, db, cache, client, i, won.Id, won.Title, ct) is not { } play) return Error(StatusCodes.Status409Conflict, "It can't be played any more.");
                return room.Watch(body.Member, won.InstanceId, won.Id, c => rooms.Find(c) is not null,
                    () => rooms.Start(play, 0, false) is { } r ? (r.Code, $"/watch/{play.App}/{i.Id}/{play.ItemId}?together={r.Code}") : null) switch
                {
                    null => Gone(),
                    { Match: not null, Watch: null } => Error(StatusCodes.Status429TooManyRequests, "Too many people are watching together."),
                    var state => Results.Ok(state),
                };
            }));
        app.MapDelete("/api/media/picks/{code}/members/{member:guid}", (string code, Guid member, Picks picks) =>
        {
            picks.Find(code)?.Leave(member);
            return Results.NoContent();
        });
    }

    /// <summary>MEDIA-82, 99: a movie, or of a show the episode this account is at; null: there is none it can play.</summary>
    internal static async Task<Together.Title?> ToPlay(HttpContext ctx, HuntarrDb db, ArrCache cache, ArrClient client, Instance i, int item, string name, CancellationToken ct)
    {
        var app = i.App.ToString().ToLowerInvariant();
        if (i.App == ArrApp.Radarr) return (await MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Exists(m => m.Id == item && m.HasFile) ? new(app, i.Id, item, name) : null;
        if (!(await MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Exists(s => s.Id == item)) return null;
        var user = LikeEndpoints.UserId(ctx);
        var show = await WatchEndpoints.Show(cache, i, client, item, null, ct);
        var rows = await db.WatchProgress.AsNoTracking().Where(p => p.UserId == user && p.InstanceId == i.Id && p.SeriesId == item).ToListAsync(ct);
        return ((rows.Count > 0 ? WatchPlan.Continue(show, rows) : null) ?? ListEndpoints.First(show)) is { } e ? new(app, i.Id, e.Id, $"{name} {WatchEndpoints.Code(e.SeasonNumber, e.EpisodeNumber)}") : null;
    }

    /// <summary>What this account may see (USERS-36), didn't hide (MEDIA-97) and can be played; unseen: that it hasn't begun either.</summary>
    private static async Task<IEnumerable<MediaTitle>> Mine(string kind, bool unseen, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, CancellationToken ct) =>
        (await MediaEndpoints.Titles(ctx, db, arr, cache, null, ct)).Titles.Where(t => t.Kind == kind && t is { Here: true, Hidden: false } && !(unseen && (t.Watched || t.Started || t.Position > 0)));

    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
    private static IResult Gone() => Error(StatusCodes.Status404NotFound, "Nobody is choosing here any more.");
}
