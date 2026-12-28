using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Media;

/// <summary>MEDIA-70: a mix made for this account. Covers: of a few of its songs' albums.</summary>
public sealed record MixCard(string Key, string Name, string About, int Songs, List<string> Covers);
public sealed record MixSongs(string Name, List<ResolvedTrack> Tracks, List<string> Errors);
/// <summary>MEDIA-69: Played: this account's most played songs of the artist, the most played first; Similar: artists like it that are here; Missing: the albums nothing is downloaded of.</summary>
public sealed record MediaArtistMore(List<ResolvedTrack> Played, List<MediaArtist> Similar, List<MissingAlbum> Missing);
/// <summary>REQ-31: Wanted: Lidarr looks for it; Asked: this account asked for it.</summary>
public sealed record MissingAlbum(int Id, string Title, string? Type, DateTimeOffset? ReleaseDate, string? Cover, string Mbid, bool Wanted, bool Asked);

/// <summary>MEDIA-69, 70: what the Music pages make of an account's plays, likes and ratings.</summary>
public static class Mixes
{
    /// <summary>Fewer songs than this are no mix.</summary>
    public const int Least = 10, Length = 50, MostGenres = 4, Quiet = 60;
    private const string Forgotten = "forgotten", Unheard = "unheard", Genre = "genre:";

    private static (string Name, string About, AutoRules Rules)? Of(string key) =>
        key == Forgotten ? ("Forgotten favourites", $"Songs you like, not played for {Quiet} days", new(NotPlayedDays: Quiet, Limit: Length) { Favourite = true })
        : key == Unheard ? ("New to you", "Songs you never played", new(NotPlayedDays: 3650, Limit: Length))
        : key.StartsWith(Genre, StringComparison.Ordinal) && key[Genre.Length..] is { Length: > 0 and <= 200 } genre && !genre.Contains('|') ? ($"{genre} mix", $"{genre} from all over the library", new(Genre: genre, Limit: Length))
        : null;

    public static void MapMixEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/mixes", async (HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var (user, now) = (LikeEndpoints.UserId(ctx), clock.GetUtcNow().UtcDateTime);
            // the genres it plays most; before it played anything there are none to go by
            var genres = (await db.TrackPlays.AsNoTracking().Where(p => p.UserId == user).Join(db.Songs, p => new { p.InstanceId, p.TrackId }, s => new { s.InstanceId, s.TrackId }, (p, s) => new { s.Genres, p.Count }).ToListAsync(ct))
                .SelectMany(p => p.Genres.Split('|', StringSplitOptions.RemoveEmptyEntries).Distinct().Select(g => (Genre: g, p.Count))).GroupBy(g => g.Genre)
                .OrderByDescending(g => g.Sum(x => x.Count)).ThenBy(g => g.Key, StringComparer.Ordinal).Take(MostGenres).Select(g => Genre + g.Key);
            var found = new List<(MixCard Card, List<TrackRef> Some)>();
            foreach (var key in genres.Prepend(Unheard).Prepend(Forgotten))
            {
                var (name, about, rules) = Of(key)!.Value;
                if (await AutoPlaylist.Count(db, user, rules, now, ct) is var count && count < Least) continue;
                found.Add((new(key, name, about, count, []), await AutoPlaylist.Songs(db, user, rules with { Limit = 12 }, now, ct)));
            }
            var art = new Dictionary<(Guid, int), string>();
            if (found.Count > 0) // an extra: without Lidarr the mixes still show
                await MediaEndpoints.Every<bool>(db, arr, ct, async (i, _, client) =>
                {
                    var albums = await LibraryEndpoints.AllAlbums(cache, i, client, false, ct);
                    lock (art) foreach (var a in albums.Value) if (SearchIndex.Cover(i.Id, a.Images, "cover") is { } cover) art[(i.Id, a.Id)] = cover;
                    return ([albums], true);
                }, music: true);
            return found.Select(f => f.Card with { Covers = [.. f.Some.Select(t => art.GetValueOrDefault((t.InstanceId, t.AlbumId))).OfType<string>().Distinct().Take(4)] }).ToList();
        });

        app.MapGet("/api/media/mixes/{key}", async (string key, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, TimeProvider clock, CancellationToken ct) =>
        {
            if (Of(key) is not { } mix) return Results.NotFound();
            var (tracks, errors) = await TrackLookup.Resolve(await AutoPlaylist.Songs(db, LikeEndpoints.UserId(ctx), mix.Rules, clock.GetUtcNow().UtcDateTime, ct), db, arr, ct);
            return Results.Ok(new MixSongs(mix.Name, [.. tracks.OfType<ResolvedTrack>()], errors));
        });

        // MEDIA-69: apart from the artist's page, which doesn't wait for it.
        app.MapGet("/api/media/{id:guid}/artists/{artistId:int}/more", (Guid id, int artistId, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, ArrCache cache, IHttpClientFactory http, TimeProvider clock, CancellationToken ct) =>
            LibraryEndpoints.With(ArrApp.Lidarr, id, db, arr, ct, async (client, i) =>
            {
                var user = LikeEndpoints.UserId(ctx);
                var most = await db.TrackPlays.AsNoTracking().Where(p => p.UserId == user && p.InstanceId == id)
                    .Join(db.Songs.Where(s => s.ArtistId == artistId), p => new { p.InstanceId, p.TrackId }, s => new { s.InstanceId, s.TrackId }, (p, s) => new { Song = s, p.Count, p.LastPlayedAt })
                    .OrderByDescending(x => x.Count).ThenByDescending(x => x.LastPlayedAt).Take(10).Select(x => x.Song).ToListAsync(ct);
                var artists = (await LibraryEndpoints.Artists(cache, i, client, false, ct)).Value;
                if (artists.Find(a => a.Id == artistId) is not { } artist) return Results.NotFound();
                var others = artists.Where(a => a.Id != artistId && a.Statistics?.TrackFileCount > 0).ToList();
                var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
                var like = !Guid.TryParse(artist.ForeignArtistId, out var mbid) ? null
                    : await MediaEndpoints.KeptMore(cache, i, $"similar/{mbid}", t => ListenBrainz.GetSimilar(http, mbid, 100, general, clock, t), ct);
                var known = others.Where(a => a.ForeignArtistId is not null).DistinctBy(a => a.ForeignArtistId!.ToLowerInvariant()).ToDictionary(a => a.ForeignArtistId!.ToLowerInvariant());
                var similar = (like ?? []).Select(s => known.GetValueOrDefault(s.Mbid)).OfType<LidarrArtist>().Take(MediaPlan.Most).ToList();
                if (similar.Count == 0 && artist.Genres is { Count: > 0 } genres) // else those with at least two genres in common
                    similar = [.. others.Select(a => (Artist: a, Shared: (a.Genres ?? []).Intersect(genres, StringComparer.OrdinalIgnoreCase).Count())).Where(a => a.Shared >= 2)
                        .OrderByDescending(a => a.Shared).ThenBy(a => a.Artist.ArtistName, StringComparer.OrdinalIgnoreCase).Take(12).Select(a => a.Artist)];
                var (tracks, _) = await TrackLookup.Resolve([.. most.Select(s => new TrackRef(s.InstanceId, s.TrackId, s.ArtistId, s.AlbumId, s.Title, s.Artist, s.Album))], db, arr, ct);
                var asked = (await db.MediaRequests.Where(r => r.UserId == user && r.InstanceId == id && r.Approved != false && !r.Removed && r.Mbid != "").Select(r => r.Mbid).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = (await LibraryEndpoints.ArtistAlbums(cache, i, client, artistId, false, ct)).Value.Where(a => a.Statistics is not { TrackFileCount: > 0 } && a.ForeignAlbumId is { Length: > 0 })
                    .OrderByDescending(a => a.AlbumType == "Album").ThenByDescending(a => a.ReleaseDate)
                    .Select(a => new MissingAlbum(a.Id, a.Title, a.AlbumType, a.ReleaseDate, SearchIndex.Cover(id, a.Images, "cover"), a.ForeignAlbumId!, a.Monitored, asked.Contains(a.ForeignAlbumId!)));
                return Results.Ok(new MediaArtistMore([.. tracks.OfType<ResolvedTrack>().Where(t => t.TrackFileId > 0)],
                    [.. similar.Select(a => new MediaArtist(id, null, a.Id, a.ArtistName, SearchIndex.Cover(id, a.Images, "poster"), a.Statistics!.TrackFileCount, a.Genres ?? []))], [.. missing]));
            }, item: "artist"));
    }
}
