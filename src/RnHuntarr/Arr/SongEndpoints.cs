using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

public sealed record SongGenre(string Name, int Songs);
public sealed record SongArtistCount(int Id, string Name, int Songs);
public sealed record SongFilters(List<SongGenre> Genres, List<SongArtistCount> Artists);

/// <summary>PLAY-30: picking songs by what the songs table (SONG-01) knows of them.</summary>
public static class SongEndpoints
{
    public static void MapSongEndpoints(this WebApplication app)
    {
        // What there is to pick from: the genres and artists of an instance's recorded songs. Empty until SongIndexer has read them.
        app.MapGet("/api/instances/{id:guid}/song-filters", async (Guid id, HuntarrDb db, CancellationToken ct) =>
        {
            if (!await db.Instances.AnyAsync(i => i.Id == id && i.App == ArrApp.Lidarr && i.DeletedAt == null, ct)) return Results.NotFound();
            var songs = db.Songs.Where(s => s.InstanceId == id);
            // Grouped by the whole list first: an album's songs share theirs, so few rows are read.
            var genres = (await songs.GroupBy(s => s.Genres).Select(g => new { g.Key, Songs = g.Count() }).ToListAsync(ct))
                .SelectMany(g => g.Key.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(name => (name, g.Songs)))
                .GroupBy(g => g.name).Select(g => new SongGenre(g.Key, g.Sum(x => x.Songs)));
            var artists = (await songs.GroupBy(s => new { s.ArtistId, s.Artist }).Select(g => new { g.Key.ArtistId, g.Key.Artist, Songs = g.Count() }).ToListAsync(ct))
                .Select(a => new SongArtistCount(a.ArtistId, a.Artist, a.Songs));
            return Results.Ok(new SongFilters([.. genres.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)],
                [.. artists.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)]));
        });

        // PLAY-33: a song's genres, to start a radio from. None when Lidarr has none, or the song isn't recorded yet.
        app.MapGet("/api/instances/{id:guid}/songs/{trackId:int}/genres", async (Guid id, int trackId, HuntarrDb db, CancellationToken ct) =>
        {
            if (!await db.Instances.AnyAsync(i => i.Id == id && i.App == ArrApp.Lidarr && i.DeletedAt == null, ct)) return Results.NotFound();
            var genres = await db.Songs.Where(s => s.InstanceId == id && s.TrackId == trackId).Select(s => s.Genres).FirstOrDefaultAsync(ct);
            return Results.Ok((genres ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries));
        });
    }

    /// <summary>
    /// Up to <paramref name="count"/> random songs that match every filter given, never a disliked one (LIKE-03), with their current
    /// track files; nor one by an artist the user skips (SKIP-01), unless that artist is asked for, nor from a
    /// skipped album (SKIP-02). A song whose length Lidarr doesn't know is not under any length.
    /// </summary>
    internal static async Task<IResult> Random(HuntarrDb db, ArrClientFactory arr, Guid id, int user, int count, string? genre, int? artistId, int? maxSeconds,
        CancellationToken ct)
    {
        var songs = db.Songs.AsNoTracking().Where(s => s.InstanceId == id && !db.DislikedTracks.Any(d => d.UserId == user && d.InstanceId == id && d.TrackId == s.TrackId)
            && !db.SkippedAlbums.Any(a => a.UserId == user && a.InstanceId == id && a.AlbumId == s.AlbumId));
        if (!string.IsNullOrEmpty(genre))
        {
            var whole = $"|{genre}|";
            songs = songs.Where(s => s.Genres.Contains(whole));
        }
        if (artistId is not null) songs = songs.Where(s => s.ArtistId == artistId);
        else songs = songs.Where(s => !db.SkippedArtists.Any(a => a.UserId == user && a.InstanceId == id && a.ArtistId == s.ArtistId));
        if (maxSeconds is { } max)
        {
            var ms = max * 1000L;
            songs = songs.Where(s => s.DurationMs > 0 && s.DurationMs < ms);
        }
        var ids = await songs.Select(s => s.Id).ToArrayAsync(ct);
        System.Random.Shared.Shuffle(ids);
        var picked = ids.Take(count).ToList();
        var rows = await db.Songs.AsNoTracking().Where(s => picked.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var refs = picked.Where(rows.ContainsKey).Select(i => rows[i])
            .Select(s => new TrackRef(id, s.TrackId, s.ArtistId, s.AlbumId, s.Title, s.Artist, s.Album)).ToList();
        var (tracks, errors) = await TrackLookup.Resolve(refs, db, arr, ct);
        if (errors.Count > 0) return Results.Json(new { error = errors[0] }, statusCode: StatusCodes.Status502BadGateway);
        return Results.Ok(tracks.Where(t => t is { TrackFileId: > 0 }) // its file can have gone since the last pass
            .Select(t => new ShuffleTrack(t!.TrackId, t.TrackFileId, t.Title, t.ArtistId, t.Artist, t.AlbumId, t.Album, t.AlbumImages)));
    }
}
