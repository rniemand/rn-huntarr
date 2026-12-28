using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>QUEUE-24: what the songs of a playlist that fills itself have in common; null or false: doesn't matter.
/// NotPlayedDays: not played by this user for so long, never included. Order: "random", "rating", "played" (the most played first) or "newest" (by the album's year).</summary>
public sealed record AutoRules(string? Genre = null, int? MinRating = null, bool Liked = false, int? NotPlayedDays = null, int? FromYear = null, int? ToYear = null,
    string? Order = null, int Limit = 100)
{
    /// <summary>MEDIA-70: liked, or rated four stars or more. For mixes only, so never kept.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Favourite { get; init; }
}

/// <summary>QUEUE-24: finds an automatic playlist's songs in the songs table (SONG-01), each time it is opened.</summary>
public static class AutoPlaylist
{
    public const int MaxSongs = 500;
    private static readonly string[] Orders = ["random", "rating", "played", "newest"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static AutoRules Read(string json) => JsonSerializer.Deserialize<AutoRules>(json, Json) ?? new();
    public static string Write(AutoRules rules) => JsonSerializer.Serialize(rules with { Genre = string.IsNullOrWhiteSpace(rules.Genre) ? null : rules.Genre.Trim() }, Json);

    /// <summary>What is wrong with the rules, or null.</summary>
    public static string? Problem(AutoRules r) =>
        r.Genre is { Length: > 200 } || r.Genre?.Contains('|') == true ? "There is no such genre."
        : r.MinRating is < 1 or > 5 ? "A rating is 1 to 5."
        : r.NotPlayedDays is < 1 or > 3650 ? "Not played for 1 to 3650 days."
        : r.FromYear is < 1000 or > 9999 || r.ToYear is < 1000 or > 9999 || r.FromYear > r.ToYear ? "These years can't be right."
        : r.Limit is < 1 or > MaxSongs ? $"A playlist that fills itself has 1 to {MaxSongs} songs."
        : r.Order is not null && !Orders.Contains(r.Order) ? "Unknown order."
        : null;

    /// <summary>Like Shuffle: without disliked songs, and skipped artists and albums (LIKE-03, SKIP-01, SKIP-02).</summary>
    private static IQueryable<Song> Matching(HuntarrDb db, int user, AutoRules r, DateTime now)
    {
        var songs = db.Songs.AsNoTracking().Where(s => db.Instances.Any(i => i.Id == s.InstanceId && i.DeletedAt == null && i.App == ArrApp.Lidarr)
            && !db.DislikedTracks.Any(d => d.UserId == user && d.InstanceId == s.InstanceId && d.TrackId == s.TrackId)
            && !db.SkippedAlbums.Any(a => a.UserId == user && a.InstanceId == s.InstanceId && a.AlbumId == s.AlbumId)
            && !db.SkippedArtists.Any(a => a.UserId == user && a.InstanceId == s.InstanceId && a.ArtistId == s.ArtistId));
        if (r.Genre is { } genre)
        {
            var whole = $"|{genre}|";
            songs = songs.Where(s => s.Genres.Contains(whole));
        }
        if (r.MinRating is { } least) songs = songs.Where(s => db.TrackRatings.Any(x => x.UserId == user && x.InstanceId == s.InstanceId && x.TrackId == s.TrackId && x.Rating >= least));
        if (r.Liked) songs = songs.Where(s => db.LikedTracks.Any(x => x.UserId == user && x.InstanceId == s.InstanceId && x.TrackId == s.TrackId));
        if (r.Favourite) songs = songs.Where(s => db.LikedTracks.Any(x => x.UserId == user && x.InstanceId == s.InstanceId && x.TrackId == s.TrackId)
            || db.TrackRatings.Any(x => x.UserId == user && x.InstanceId == s.InstanceId && x.TrackId == s.TrackId && x.Rating >= 4));
        if (r.NotPlayedDays is { } days)
        {
            var since = now.AddDays(-days);
            songs = songs.Where(s => !db.TrackPlays.Any(x => x.UserId == user && x.InstanceId == s.InstanceId && x.TrackId == s.TrackId && x.LastPlayedAt > since));
        }
        if (r.FromYear is { } from) songs = songs.Where(s => s.Year >= from);
        if (r.ToYear is { } to) songs = songs.Where(s => s.Year <= to);
        return songs;
    }

    /// <summary>QUEUE-28: four albums it has songs of, always the same ones.</summary>
    public static async Task<List<(Guid InstanceId, int AlbumId)>> Albums(HuntarrDb db, int user, AutoRules r, DateTime now, CancellationToken ct) =>
        [.. (await Matching(db, user, r, now).Select(s => new { s.InstanceId, s.AlbumId }).Distinct().OrderBy(a => a.InstanceId).ThenByDescending(a => a.AlbumId).Take(4).ToListAsync(ct)).Select(a => (a.InstanceId, a.AlbumId))];

    public static async Task<int> Count(HuntarrDb db, int user, AutoRules r, DateTime now, CancellationToken ct) => Math.Min(r.Limit, await Matching(db, user, r, now).CountAsync(ct));

    public static async Task<List<TrackRef>> Songs(HuntarrDb db, int user, AutoRules r, DateTime now, CancellationToken ct)
    {
        // ids first, as Shuffle: only the songs picked are read whole
        var songs = Matching(db, user, r, now);
        var ordered = r.Order switch
        {
            "rating" => songs.OrderByDescending(s => db.TrackRatings.Where(x => x.UserId == user && x.InstanceId == s.InstanceId && x.TrackId == s.TrackId).Max(x => (int?)x.Rating) ?? 0),
            "played" => songs.OrderByDescending(s => db.TrackPlays.Where(x => x.UserId == user && x.InstanceId == s.InstanceId && x.TrackId == s.TrackId).Max(x => (int?)x.Count) ?? 0),
            "newest" => songs.OrderByDescending(s => s.Year ?? 0),
            _ => null,
        };
        long[] ids;
        if (ordered is not null) ids = await ordered.ThenBy(s => s.Artist).ThenBy(s => s.Title).ThenBy(s => s.Id).Select(s => s.Id).Take(r.Limit).ToArrayAsync(ct);
        else
        {
            ids = await songs.Select(s => s.Id).ToArrayAsync(ct);
            Random.Shared.Shuffle(ids);
            ids = [.. ids.Take(r.Limit)];
        }
        var rows = await db.Songs.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        return [.. ids.Where(rows.ContainsKey).Select(i => rows[i]).Select(s => new TrackRef(s.InstanceId, s.TrackId, s.ArtistId, s.AlbumId, s.Title, s.Artist, s.Album))];
    }
}
