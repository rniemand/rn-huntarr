using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

public sealed record RatingIn(int Rating);
public sealed record RatingOut(Guid InstanceId, int TrackId, int Rating);
public sealed record PlaysOut(Guid InstanceId, int TrackId, int Count);
public sealed record SkipIn(string? Artist);
public sealed record SkippedOut(Guid InstanceId, int ArtistId, string Artist, DateTime SkippedAt);
public sealed record SkipAlbumIn(string? Album, string? Artist, int ArtistId);
public sealed record SkippedAlbumOut(Guid InstanceId, int AlbumId, int ArtistId, string Album, string Artist, DateTime SkippedAt);
public sealed record LikeIn(string? Title, string? Artist, string? Album, int ArtistId, int AlbumId);
/// <summary>LIKE-02: a like with what playing it needs now; TrackFileId is 0 when the track has no file (or Lidarr didn't answer).</summary>
public sealed record LikedSong(Guid InstanceId, int TrackId, int TrackFileId, string Title, string Artist, string Album, int ArtistId, int AlbumId,
    List<ArrImage>? AlbumImages, DateTime LikedAt);
public sealed record LikedSongs(List<LikedSong> Tracks, List<string> Errors);
/// <summary>LIKE-04: a disliked song with what playing it needs now (as a LikedSong).</summary>
public sealed record DislikedSong(Guid InstanceId, int TrackId, int TrackFileId, string Title, string Artist, string Album, int ArtistId, int AlbumId,
    List<ArrImage>? AlbumImages, DateTime DislikedAt);
public sealed record DislikedSongs(List<DislikedSong> Tracks, List<string> Errors);
/// <summary>RATE-03: a rated song with what playing it needs now (as a LikedSong).</summary>
public sealed record RatedSong(Guid InstanceId, int TrackId, int TrackFileId, string Title, string Artist, string Album, int ArtistId, int AlbumId,
    List<ArrImage>? AlbumImages, int Rating, DateTime RatedAt);
public sealed record RatedSongs(List<RatedSong> Tracks, List<string> Errors);

/// <summary>LIKE-01: liked Lidarr tracks, saved in RnHuntarr (not Lidarr), so an account sees its likes in every browser (USERS-16).</summary>
public static class LikeEndpoints
{
    /// <summary>PLAY-44: how long a device can have been away.</summary>
    public static readonly TimeSpan LatePlay = TimeSpan.FromDays(365);

    private static readonly Lock Counting = new();

    /// <summary>PLAY-29: one more play of a song, at <paramref name="now"/>.</summary>
    public static void CountPlay(HuntarrDb db, TimeProvider clock, int user, Guid id, int trackId, DateTime now)
    {
        // One at a time: a play counted but not yet put on its day looks like one from before the days were kept, and would be put there twice.
        using var turn = Counting.EnterScope();
        var mine = db.TrackPlays.Where(p => p.UserId == user && p.InstanceId == id && p.TrackId == trackId);
        // Added to in the database, so plays from two browsers at once both count.
        bool Bump() => mine.ExecuteUpdate(s => s.SetProperty(p => p.Count, p => p.Count + 1).SetProperty(p => p.LastPlayedAt, p => p.LastPlayedAt > now ? p.LastPlayedAt : now)) > 0;
        var before = mine.AsNoTracking().Select(p => new { p.Count, p.LastPlayedAt }).SingleOrDefault();
        if (!Bump())
        {
            db.TrackPlays.Add(new TrackPlay { UserId = user, InstanceId = id, TrackId = trackId, Count = 1, LastPlayedAt = now });
            try { db.SaveChanges(); }
            catch (DbUpdateException) when (Bump()) { db.ChangeTracker.Clear(); } // another browser's first play got in between
        }
        // PLAY-39
        DateOnly Day(DateTime at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at, DateTimeKind.Utc), clock.LocalTimeZone));
        var days = db.ListenedDays.Where(d => d.UserId == user && d.InstanceId == id && d.TrackId == trackId);
        void Heard(DateOnly day, int count)
        {
            bool More() => days.Where(d => d.Day == day).ExecuteUpdate(s => s.SetProperty(d => d.Count, d => d.Count + count)) > 0;
            if (More()) return;
            var row = db.ListenedDays.Add(new() { UserId = user, InstanceId = id, TrackId = trackId, Day = day, Count = count });
            try { db.SaveChanges(); }
            catch (DbUpdateException) when (More()) { row.State = EntityState.Detached; }
        }
        if (before is not null && !days.Any()) Heard(Day(before.LastPlayedAt), before.Count);
        Heard(Day(now), 1);
    }

    /// <summary>The likes, the newest first, each with its track as it is now (null: its Lidarr is gone).</summary>
    internal static async Task<(List<LikedTrack> Likes, List<ResolvedTrack?> Found, List<string> Errors)> Liked(int user, HuntarrDb db, ArrClientFactory arr, CancellationToken ct)
    {
        var likes = await db.LikedTracks.AsNoTracking().Where(l => l.UserId == user).OrderByDescending(l => l.LikedAt).ThenByDescending(l => l.Id).ToListAsync(ct);
        var (found, errors) = await TrackLookup.Resolve(likes.Select(l => new TrackRef(l.InstanceId, l.TrackId, l.ArtistId, l.AlbumId, l.Title, l.Artist, l.Album)).ToList(), db, arr, ct);
        return (likes, found, errors);
    }

    public static void MapLikeEndpoints(this WebApplication app)
    {
        // Every like on a Lidarr instance that still exists, newest first.
        app.MapGet("/api/likes", (HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            return db.LikedTracks.AsNoTracking()
                .Where(l => l.UserId == user && db.Instances.Any(i => i.Id == l.InstanceId && i.DeletedAt == null))
                .OrderByDescending(l => l.LikedAt).ThenByDescending(l => l.Id).ToList();
        });

        // LIKE-02: the Liked songs playlist: every like, newest first, with its current track file and album cover (TrackLookup).
        app.MapGet("/api/likes/tracks", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            var (likes, found, errors) = await Liked(UserId(ctx), db, arr, ct);
            return Results.Ok(new LikedSongs(likes.Zip(found).Where(x => x.Second is not null).Select(x =>
            {
                var t = x.Second!;
                return new LikedSong(t.InstanceId, t.TrackId, t.TrackFileId, t.Title, t.Artist, t.Album, t.ArtistId, t.AlbumId, t.AlbumImages, x.First.LikedAt);
            }).ToList(), errors));
        });

        // Idempotent: liking a liked track refreshes its names and keeps its date.
        app.MapPut("/api/instances/{id:guid}/likes/{trackId:int}", (Guid id, int trackId, LikeIn body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr)) return Results.NotFound();
            var user = UserId(ctx);
            var like = db.LikedTracks.SingleOrDefault(l => l.UserId == user && l.InstanceId == id && l.TrackId == trackId);
            if (like is null) db.LikedTracks.Add(like = new LikedTrack { UserId = user, InstanceId = id, TrackId = trackId, LikedAt = clock.GetUtcNow().UtcDateTime });
            db.DislikedTracks.Where(d => d.UserId == user && d.InstanceId == id && d.TrackId == trackId).ExecuteDelete(); // LIKE-03: liking undoes a dislike
            (like.Title, like.Artist, like.Album) = (Clip(body.Title), Clip(body.Artist), Clip(body.Album));
            (like.ArtistId, like.AlbumId) = (body.ArtistId, body.AlbumId);
            db.SaveChanges();
            return Results.Ok(like);
        });

        app.MapDelete("/api/instances/{id:guid}/likes/{trackId:int}", (Guid id, int trackId, HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            db.LikedTracks.Where(l => l.UserId == user && l.InstanceId == id && l.TrackId == trackId).ExecuteDelete();
            return Results.NoContent();
        });

        // LIKE-03: disliked tracks, newest first, as saved (no Lidarr call): for the Disliked songs tab and the player.
        app.MapGet("/api/dislikes", (HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            return db.DislikedTracks.AsNoTracking()
                .Where(d => d.UserId == user && db.Instances.Any(i => i.Id == d.InstanceId && i.DeletedAt == null))
                .OrderByDescending(d => d.DislikedAt).ThenByDescending(d => d.Id).ToList();
        });

        // The same for the Disliked songs page, with what playing them needs now, as Liked songs have it.
        app.MapGet("/api/dislikes/tracks", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            var user = UserId(ctx);
            var dislikes = await db.DislikedTracks.AsNoTracking().Where(d => d.UserId == user).OrderByDescending(d => d.DislikedAt).ThenByDescending(d => d.Id).ToListAsync(ct);
            var (found, errors) = await TrackLookup.Resolve(dislikes.Select(d => new TrackRef(d.InstanceId, d.TrackId, d.ArtistId, d.AlbumId, d.Title, d.Artist, d.Album)).ToList(), db, arr, ct);
            return Results.Ok(new DislikedSongs([.. dislikes.Zip(found).Where(x => x.Second is not null).Select(x =>
            {
                var t = x.Second!;
                return new DislikedSong(t.InstanceId, t.TrackId, t.TrackFileId, t.Title, t.Artist, t.Album, t.ArtistId, t.AlbumId, t.AlbumImages, x.First.DislikedAt);
            })], errors));
        });

        // Idempotent, like a like; disliking undoes a like.
        app.MapPut("/api/instances/{id:guid}/dislikes/{trackId:int}", (Guid id, int trackId, LikeIn body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr)) return Results.NotFound();
            var user = UserId(ctx);
            var dislike = db.DislikedTracks.SingleOrDefault(d => d.UserId == user && d.InstanceId == id && d.TrackId == trackId);
            if (dislike is null)
                db.DislikedTracks.Add(dislike = new DislikedTrack { UserId = user, InstanceId = id, TrackId = trackId, DislikedAt = clock.GetUtcNow().UtcDateTime });
            (dislike.Title, dislike.Artist, dislike.Album) = (Clip(body.Title), Clip(body.Artist), Clip(body.Album));
            (dislike.ArtistId, dislike.AlbumId) = (body.ArtistId, body.AlbumId);
            db.LikedTracks.Where(l => l.UserId == user && l.InstanceId == id && l.TrackId == trackId).ExecuteDelete();
            db.SaveChanges();
            return Results.Ok(dislike);
        });

        app.MapDelete("/api/instances/{id:guid}/dislikes/{trackId:int}", (Guid id, int trackId, HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            db.DislikedTracks.Where(d => d.UserId == user && d.InstanceId == id && d.TrackId == trackId).ExecuteDelete();
            return Results.NoContent();
        });

        // LIB-34: favourite Radarr movies. Idempotent both ways.
        // RATE-01: the signed-in user's song ratings (1–5). Without a session (a bypass mode) they're the single account's.
        app.MapGet("/api/ratings", (HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            return db.TrackRatings.AsNoTracking().Where(r => r.UserId == user)
                .Select(r => new RatingOut(r.InstanceId, r.TrackId, r.Rating)).ToList();
        });

        // RATE-03: the Top rated list: the user's songs rated `min` (1–5, default 4) or more, best first, then the latest rated.
        app.MapGet("/api/ratings/tracks", async (int? min, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            var (user, floor) = (UserId(ctx), Math.Clamp(min ?? 4, 1, 5));
            var rated = await db.TrackRatings.AsNoTracking().Where(r => r.UserId == user && r.Rating >= floor)
                .OrderByDescending(r => r.Rating).ThenByDescending(r => r.RatedAt).ThenByDescending(r => r.Id).ToListAsync(ct);
            var (found, errors) = await TrackLookup.Resolve(rated.Select(r => new TrackRef(r.InstanceId, r.TrackId, 0, 0, "", "", "")).ToList(), db, arr, ct);
            return Results.Ok(new RatedSongs(rated.Zip(found).Where(x => x.Second is not null).Select(x =>
            {
                var t = x.Second!;
                return new RatedSong(t.InstanceId, t.TrackId, t.TrackFileId, t.Title, t.Artist, t.Album, t.ArtistId, t.AlbumId, t.AlbumImages, x.First.Rating, x.First.RatedAt);
            }).ToList(), errors));
        });

        app.MapPut("/api/instances/{id:guid}/ratings/{trackId:int}", (Guid id, int trackId, RatingIn body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (body.Rating is < 1 or > 5)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["rating"] = ["A rating is 1 to 5."] });
            if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr)) return Results.NotFound();
            var user = UserId(ctx);
            var rating = db.TrackRatings.SingleOrDefault(r => r.UserId == user && r.InstanceId == id && r.TrackId == trackId);
            if (rating is null) db.TrackRatings.Add(rating = new TrackRating { UserId = user, InstanceId = id, TrackId = trackId });
            (rating.Rating, rating.RatedAt) = (body.Rating, clock.GetUtcNow().UtcDateTime);
            db.SaveChanges();
            return Results.Ok(new RatingOut(rating.InstanceId, rating.TrackId, rating.Rating));
        });

        app.MapDelete("/api/instances/{id:guid}/ratings/{trackId:int}", (Guid id, int trackId, HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            db.TrackRatings.Where(r => r.UserId == user && r.InstanceId == id && r.TrackId == trackId).ExecuteDelete();
            return Results.NoContent();
        });

        // PLAY-29: how often the signed-in user has played each song (as for ratings, a bypass mode counts as the single account).
        app.MapGet("/api/plays", (HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            return db.TrackPlays.AsNoTracking().Where(p => p.UserId == user).Select(p => new PlaysOut(p.InstanceId, p.TrackId, p.Count)).ToList();
        });

        app.MapPost("/api/instances/{id:guid}/plays/{trackId:int}", (Guid id, int trackId, DateTimeOffset? at, HttpContext ctx, HuntarrDb db, ListenBrainzPlays listens, TimeProvider clock) =>
        {
            if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr)) return Results.NotFound();
            var (user, now) = (UserId(ctx), clock.GetUtcNow().UtcDateTime);
            // PLAY-44: played without the server, and told when it was back. A device's clock can be ahead.
            if (at?.UtcDateTime is { } heard && heard < now)
            {
                if (now - heard > LatePlay) return Results.ValidationProblem(new Dictionary<string, string[]> { ["at"] = ["That is too long ago."] });
                now = heard;
            }
            CountPlay(db, clock, user, id, trackId, now);
            listens.Add(db, user, id, trackId, now);
            return Results.Ok(new PlaysOut(id, trackId, db.TrackPlays.AsNoTracking().Where(p => p.UserId == user && p.InstanceId == id && p.TrackId == trackId).Select(p => p.Count).Single()));
        });

        // SKIP-01: the artists the signed-in user leaves out of Shuffle and continuous play, newest first (users as for ratings).
        app.MapGet("/api/skipped-artists", (HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            return db.SkippedArtists.AsNoTracking().Where(a => a.UserId == user && db.Instances.Any(i => i.Id == a.InstanceId && i.DeletedAt == null))
                .OrderByDescending(a => a.SkippedAt).ThenByDescending(a => a.Id)
                .Select(a => new SkippedOut(a.InstanceId, a.ArtistId, a.Artist, a.SkippedAt)).ToList();
        });

        // Idempotent: skipping a skipped artist refreshes the name and keeps the date.
        app.MapPut("/api/instances/{id:guid}/skipped-artists/{artistId:int}", (Guid id, int artistId, SkipIn body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr)) return Results.NotFound();
            var user = UserId(ctx);
            var skip = db.SkippedArtists.SingleOrDefault(a => a.UserId == user && a.InstanceId == id && a.ArtistId == artistId);
            if (skip is null)
                db.SkippedArtists.Add(skip = new SkippedArtist { UserId = user, InstanceId = id, ArtistId = artistId, SkippedAt = clock.GetUtcNow().UtcDateTime });
            skip.Artist = Clip(body.Artist);
            db.SaveChanges();
            return Results.Ok(new SkippedOut(skip.InstanceId, skip.ArtistId, skip.Artist, skip.SkippedAt));
        });

        app.MapDelete("/api/instances/{id:guid}/skipped-artists/{artistId:int}", (Guid id, int artistId, HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            db.SkippedArtists.Where(a => a.UserId == user && a.InstanceId == id && a.ArtistId == artistId).ExecuteDelete();
            return Results.NoContent();
        });

        // SKIP-02: the same for albums.
        app.MapGet("/api/skipped-albums", (HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            return db.SkippedAlbums.AsNoTracking().Where(a => a.UserId == user && db.Instances.Any(i => i.Id == a.InstanceId && i.DeletedAt == null))
                .OrderByDescending(a => a.SkippedAt).ThenByDescending(a => a.Id)
                .Select(a => new SkippedAlbumOut(a.InstanceId, a.AlbumId, a.ArtistId, a.Album, a.Artist, a.SkippedAt)).ToList();
        });

        app.MapPut("/api/instances/{id:guid}/skipped-albums/{albumId:int}", (Guid id, int albumId, SkipAlbumIn body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Lidarr)) return Results.NotFound();
            var user = UserId(ctx);
            var skip = db.SkippedAlbums.SingleOrDefault(a => a.UserId == user && a.InstanceId == id && a.AlbumId == albumId);
            if (skip is null)
                db.SkippedAlbums.Add(skip = new SkippedAlbum { UserId = user, InstanceId = id, AlbumId = albumId, SkippedAt = clock.GetUtcNow().UtcDateTime });
            (skip.Album, skip.Artist, skip.ArtistId) = (Clip(body.Album), Clip(body.Artist), body.ArtistId);
            db.SaveChanges();
            return Results.Ok(new SkippedAlbumOut(skip.InstanceId, skip.AlbumId, skip.ArtistId, skip.Album, skip.Artist, skip.SkippedAt));
        });

        app.MapDelete("/api/instances/{id:guid}/skipped-albums/{albumId:int}", (Guid id, int albumId, HttpContext ctx, HuntarrDb db) =>
        {
            var user = UserId(ctx);
            db.SkippedAlbums.Where(a => a.UserId == user && a.InstanceId == id && a.AlbumId == albumId).ExecuteDelete();
            return Results.NoContent();
        });

        // LIB-34, LIB-103
        foreach (var (kind, arr) in new[] { ("movies", ArrApp.Radarr), ("series", ArrApp.Sonarr), ("artists", ArrApp.Lidarr) })
        {
            var path = $"/api/instances/{{id:guid}}/{kind}/{{itemId:int}}/favorite";
            app.MapPut(path, (Guid id, int itemId, HuntarrDb db, TimeProvider clock) =>
            {
                if (!db.Instances.Any(i => i.Id == id && i.DeletedAt == null && i.App == arr)) return Results.NotFound();
                if (!db.FavoriteMovies.Any(f => f.InstanceId == id && f.MovieId == itemId))
                {
                    db.FavoriteMovies.Add(new FavoriteMovie { InstanceId = id, MovieId = itemId, CreatedAt = clock.GetUtcNow().UtcDateTime });
                    db.SaveChanges();
                }
                return Results.NoContent();
            });
            app.MapDelete(path, (Guid id, int itemId, HuntarrDb db) =>
            {
                db.FavoriteMovies.Where(f => f.InstanceId == id && f.MovieId == itemId).ExecuteDelete();
                return Results.NoContent();
            });
        }
    }

    /// <summary>The signed-in account's id; a bypass request (no account) counts as the first account (USERS-02).</summary>
    internal static int UserId(HttpContext ctx) =>
        int.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : User.FirstId;

    private static string Clip(string? s) => (s ?? "").Trim() is var t && t.Length > 300 ? t[..300] : t;
}
