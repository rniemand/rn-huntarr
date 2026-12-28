using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Media;

/// <summary>REQ-23: asking for an artist or an album. Lidarr knows them by MusicBrainz id.</summary>
internal static class MusicRequests
{
    /// <summary>A hit of Lidarr's album lookup.</summary>
    private sealed record AlbumIn(string? Title, string? ForeignAlbumId, DateTimeOffset? ReleaseDate, string? AlbumType, string? Overview, ArtistIn? Artist);
    private sealed record ArtistIn(string? ArtistName, string? ForeignArtistId);

    /// <summary>What Lidarr has of it: the album's id is 0 for an artist. Held: downloaded, or Lidarr looks for it already.</summary>
    internal sealed record Known(int ArtistId, int AlbumId, bool Ready, bool Held, string? Cover, DateTimeOffset? Released, bool Wanted);

    internal static async Task<Dictionary<string, Known>> Library(ArrCache cache, Instance i, ArrClient client, CancellationToken ct)
    {
        var artists = (await LibraryEndpoints.Artists(cache, i, client, false, ct)).Value;
        var albums = (await LibraryEndpoints.AllAlbums(cache, i, client, false, ct)).Value;
        var all = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in artists.Where(a => a.ForeignArtistId is { Length: > 0 }))
            all.TryAdd(a.ForeignArtistId!, new(a.Id, 0, a.Statistics?.TrackFileCount > 0, true, SearchIndex.Cover(i.Id, a.Images, "poster"), null, a.Monitored));
        foreach (var a in albums.Where(a => a.ForeignAlbumId is { Length: > 0 }))
            all.TryAdd(a.ForeignAlbumId!, new(a.ArtistId, a.Id, a.Statistics?.TrackFileCount > 0, a.Monitored || a.Statistics?.TrackFileCount > 0, SearchIndex.Cover(i.Id, a.Images, "cover"), a.ReleaseDate, a.Monitored));
        return all;
    }

    internal static async Task<IResult> Search(bool album, string term, int user, HuntarrDb db, Instance instance, ArrClient client, ArrCache cache, CancellationToken ct)
    {
        var known = await Library(cache, instance, client, ct);
        var asked = (await db.MediaRequests.Where(r => r.UserId == user && r.InstanceId == instance.Id && r.Approved != false && !r.Removed && r.Mbid != "").Select(r => r.Mbid).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RequestHit Hit(string mbid, string title, int? year, string? overview, string poster, string? artist)
        {
            var here = known.GetValueOrDefault(mbid) is { Held: true } k ? k : null;
            return new(0, title, year, overview, poster, here is not null, asked.Contains(mbid), ItemId: here?.ArtistId, Mbid: mbid, Artist: artist, AlbumId: here is { AlbumId: > 0 } ? here.AlbumId : null);
        }
        List<RequestHit> hits;
        if (album)
            hits = [.. (await client.Get<List<AlbumIn>>($"album/lookup?term={Uri.EscapeDataString(term)}", ct))
                .Where(a => Guid.TryParse(a.ForeignAlbumId, out _) && !string.IsNullOrWhiteSpace(a.Title)).DistinctBy(a => a.ForeignAlbumId).Take(30)
                .Select(a => Hit(a.ForeignAlbumId!, a.Title!, a.ReleaseDate?.Year, a.Overview, $"/api/instances/{instance.Id}/album-lookup/{a.ForeignAlbumId}/image", a.Artist?.ArtistName))];
        else
            hits = [.. (await client.Get<List<LookupIn>>($"artist/lookup?term={Uri.EscapeDataString(term)}", ct)).Select(r => LookupResult.From(r, instance)).OfType<LookupResult>()
                .DistinctBy(r => r.Key).Take(30).Select(r => Hit(r.Key, r.Title, null, r.Comment ?? r.Overview, r.Poster!, null))];
        return Results.Ok(new RequestHits(instance.Id, hits));
    }

    /// <summary>Its name, and the artist's of an album; null: Lidarr doesn't know it.</summary>
    internal static async Task<(string Title, string? Artist, int Year)?> LookUp(ArrClient client, bool album, Guid mbid, CancellationToken ct)
    {
        if (!album) return (await LibraryEndpoints.LookUpArtist(client, mbid, ct))?["artistName"]?.ToString() is { Length: > 0 } name ? (name, null, 0) : null;
        return (await client.Get<List<AlbumIn>>($"album/lookup?term=lidarr:{mbid}", ct)).Find(a => mbid.ToString().Equals(a.ForeignAlbumId, StringComparison.OrdinalIgnoreCase)) is { Title.Length: > 0 } found
            ? (found.Title, found.Artist?.ArtistName ?? "", found.ReleaseDate?.Year ?? 0) : null;
    }

    /// <summary>Adds what was asked for, and has Lidarr search for it; 204, or why it couldn't.</summary>
    internal static async Task<IResult> Add(ArrClient client, MediaRequest request, DiscoverAdd body, ArrCache cache, CancellationToken ct)
    {
        var (id, mbid, album) = (request.InstanceId, Guid.Parse(request.Mbid), request.Artist is not null);
        if (!album)
        {
            var there = await client.Get<List<LidarrArtist>>($"artist?mbId={mbid}", ct);
            if (there.Exists(a => mbid.ToString().Equals(a.ForeignArtistId, StringComparison.OrdinalIgnoreCase))) return Results.NoContent(); // added by hand
            return Needs(body) ?? await LibraryEndpoints.AddArtist(client, id, mbid, body, cache, ct);
        }
        var mine = (await client.Get<List<LidarrAlbum>>($"album?foreignAlbumId={mbid}", ct)).Find(a => mbid.ToString().Equals(a.ForeignAlbumId, StringComparison.OrdinalIgnoreCase));
        if (mine is not null) // its artist is here, without this one
        {
            try { await client.Put("album/monitor", new { albumIds = new[] { mine.Id }, monitored = true }, ct); }
            finally { await cache.Invalidate(id, "artists", "albums"); }
            await client.PostCommand(new { name = "AlbumSearch", albumIds = new[] { mine.Id } }, ct);
            return Results.NoContent();
        }
        return Needs(body) ?? await LibraryEndpoints.AddAlbum(client, id, mbid, body, cache, ct);
    }

    private static IResult? Needs(DiscoverAdd body) => body.QualityProfileId is > 0 ? null
        : Results.ValidationProblem(new Dictionary<string, string[]> { ["quality_profile_id"] = ["Required."] });
}
