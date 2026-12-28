using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Watch;

/// <summary>PLAY-51: a song a guest asked for. By: the name they gave, or empty.</summary>
public sealed record GuestSong(long Id, string By, SongHit Song);
/// <summary>What the host's player says as it asks for new songs: After: the last one it has; what plays, and what is next.</summary>
public sealed record GuestsTake(long After, string? Title, string? Artist, List<string>? Next);
public sealed record GuestsStart(string? Origin);
/// <summary>QrCode: null: the address is one that no phone can open. Taken: the last song the host's player had, to go on after.</summary>
public sealed record GuestsOut(string Url, string? QrCode, DateTimeOffset Ends, long Taken);
/// <summary>Here: the host's player is open, so songs arrive at once.</summary>
public sealed record GuestView(string Host, bool Here, string? Title, string? Artist, List<string> Next);
public sealed record GuestCode(string? Code);
public sealed record GuestSearch(string? Code, string? Q);
public sealed record GuestAdd(string? Code, Guid InstanceId, int TrackId, string? Name);

/// <summary>PLAY-51: guests without an account add songs to the queue of whoever let them. They reach nothing else: titles to search in, and what plays. In memory: a restart ends it.</summary>
public sealed class Guests(TimeProvider clock)
{
    public const string Limit = "guests";
    public const int PermitsPerMinute = 600; // for everybody behind one address, as at a party
    public const int MostSongs = 500, MostWaiting = 100, MaxName = 30;
    public static readonly TimeSpan Lasts = TimeSpan.FromHours(12), Again = TimeSpan.FromMinutes(30), Here = TimeSpan.FromSeconds(20);

    private sealed class Party(int user, string host, string code, DateTimeOffset ends)
    {
        public readonly int User = user;
        public readonly string Host = host, Code = code;
        public readonly DateTimeOffset Ends = ends;
        public readonly List<(GuestSong Song, DateTimeOffset At)> Songs = [];
        public long Taken; // the last one the player has
        public GuestsTake? Now;
        public DateTimeOffset SeenAt;
    }

    private readonly Lock _gate = new();
    private readonly List<Party> _parties = [];

    private Party? Of(int user) { _parties.RemoveAll(p => p.Ends <= clock.GetUtcNow()); return _parties.Find(p => p.User == user); }
    private Party? Of(string? code)
    {
        _parties.RemoveAll(p => p.Ends <= clock.GetUtcNow());
        return code is not { Length: > 0 and <= 100 } ? null : _parties.Find(p => CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(p.Code), System.Text.Encoding.UTF8.GetBytes(code)));
    }

    /// <summary>The account's own, a new one when it has none.</summary>
    public (string Code, DateTimeOffset Ends, long Taken) Start(int user, string host)
    {
        lock (_gate)
        {
            if (Of(user) is not { } p) _parties.Add(p = new(user, host, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), clock.GetUtcNow() + Lasts));
            return (p.Code, p.Ends, p.Taken);
        }
    }
    public bool On(int user) { lock (_gate) return Of(user) is not null; }
    public void Stop(int user) { lock (_gate) _parties.RemoveAll(p => p.User == user); }

    /// <summary>null: guests are off.</summary>
    public List<GuestSong>? Take(int user, GuestsTake now)
    {
        lock (_gate)
        {
            if (Of(user) is not { } p) return null;
            (p.Now, p.SeenAt, p.Taken) = (now with { Title = Clip(now.Title), Artist = Clip(now.Artist), Next = [.. (now.Next ?? []).Take(10).Select(n => Clip(n)!)] }, clock.GetUtcNow(), Math.Max(p.Taken, now.After));
            return [.. p.Songs.Where(s => s.Song.Id > now.After).Select(s => s.Song)];
        }
    }

    public GuestView? Look(string? code)
    {
        lock (_gate) return Of(code) is not { } p ? null : new(p.Host, clock.GetUtcNow() - p.SeenAt < Here, p.Now?.Title, p.Now?.Artist, p.Now?.Next ?? []);
    }

    /// <summary>What stands in the way; null: it is on its way.</summary>
    public string? Add(string code, SongHit song, string? name)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (Of(code) is not { } p) return Over;
            if (p.Songs.Exists(s => (s.Song.Song.InstanceId, s.Song.Song.TrackId) == (song.InstanceId, song.TrackId) && now - s.At < Again)) return "Somebody asked for that one just now.";
            if (p.Songs.Count >= MostSongs || p.Songs.Count(s => s.Song.Id > p.Taken) >= MostWaiting) return "That is enough songs for now.";
            p.Songs.Add((new(p.Songs.Count + 1, name?.Trim() is { Length: > 0 } by ? by[..Math.Min(by.Length, MaxName)] : "", song), now));
            return null;
        }
    }

    public const string Over = "Adding songs is over. Ask for a new link.";
    private static string? Clip(string? s) => s is { Length: > 300 } ? s[..300] : s;

    public static void MapGuestEndpoints(IEndpointRouteBuilder app)
    {
        // the host's
        app.MapGet("/api/guests", (HttpContext ctx, Guests guests) => new GuestsOn(guests.On(LikeEndpoints.UserId(ctx))));
        app.MapPost("/api/guests", async (GuestsStart body, HttpContext ctx, HuntarrDb db, Guests guests, CancellationToken ct) =>
        {
            var outside = await db.GeneralSettings.Select(g => g.PublicUrl).SingleAsync(ct);
            var origin = outside.Length > 0 ? outside : body.Origin;
            if (origin is not { Length: <= 200 } || !Instance.IsHttpUrl(origin)) return Results.BadRequest(new { error = "That isn't an address." });
            var (code, ends, taken) = guests.Start(LikeEndpoints.UserId(ctx), ctx.User.Identity?.Name ?? "?");
            var url = $"{origin.TrimEnd('/')}/guest#{code}"; // behind the #, which browsers don't send, so it is in no log
            ctx.Response.Headers.CacheControl = "no-store";
            if (new Uri(origin).IsLoopback) return Results.Ok(new GuestsOut(url, null, ends, taken));
            using var qr = QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M);
            return Results.Ok(new GuestsOut(url, "data:image/png;base64," + Convert.ToBase64String(new PngByteQRCode(qr).GetGraphic(6)), ends, taken));
        });
        app.MapDelete("/api/guests", (HttpContext ctx, Guests guests) => { guests.Stop(LikeEndpoints.UserId(ctx)); return Results.NoContent(); });
        app.MapPost("/api/guests/take", (GuestsTake body, HttpContext ctx, Guests guests) => guests.Take(LikeEndpoints.UserId(ctx), body) is { } songs ? Results.Ok(new GuestSongs(songs)) : Gone());

        // the guests'; POST, so the code isn't in an address
        var guest = app.MapGroup("/api/guest").AllowAnonymous().RequireRateLimiting(Limit);
        guest.MapPost("", (GuestCode body, Guests guests) => guests.Look(body.Code) is { } view ? Results.Ok(view) : Gone());
        guest.MapPost("/songs", async (GuestSearch body, Guests guests, HuntarrDb db, SearchIndex index, ArrCache cache, CancellationToken ct) =>
        {
            if (guests.Look(body.Code) is null) return Gone();
            if (body.Q is not { Length: <= 200 } q || string.IsNullOrWhiteSpace(q)) return Results.Ok(new GuestFound([], true));
            var (songs, complete) = await SearchEndpoints.Songs(q, null, db, index, cache, ct);
            return Results.Ok(new GuestFound([.. songs.Where(s => s.HasFile && s.TrackFileId > 0).Take(30).Select(s => new GuestHit(s.InstanceId, s.TrackId, s.Title, s.Artist, s.Album))], complete));
        });
        guest.MapPost("/add", (GuestAdd body, Guests guests, SearchIndex index) =>
        {
            if (guests.Look(body.Code) is null) return Gone();
            // looked up here: what the player gets is never a guest's own words
            if (index.Now(body.InstanceId, true).Entries.FirstOrDefault(e => e.Hit.Song is { HasFile: true, TrackFileId: > 0 } s && s.TrackId == body.TrackId)?.Hit is not { Song: { } song } hit)
                return Results.Json(new { error = "That song isn't there any more. Search again." }, statusCode: StatusCodes.Status404NotFound);
            return guests.Add(body.Code!, new(hit.InstanceId, song.TrackId, song.ArtistId, song.AlbumId, hit.Title, song.Artist, song.Album, hit.Image, true, song.TrackFileId), body.Name) is { } why
                ? Results.Json(new { error = why }, statusCode: StatusCodes.Status409Conflict) : Results.NoContent();
        });
    }

    private static IResult Gone() => Results.Json(new { error = Over }, statusCode: StatusCodes.Status404NotFound);
}

public sealed record GuestsOn(bool On);
public sealed record GuestSongs(List<GuestSong> Songs);
public sealed record GuestHit(Guid InstanceId, int TrackId, string Title, string Artist, string Album);
/// <summary>Complete: false: the songs are still being read, so there may be more.</summary>
public sealed record GuestFound(List<GuestHit> Songs, bool Complete);
