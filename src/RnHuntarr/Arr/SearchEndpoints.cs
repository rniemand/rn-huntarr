using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>LIB-26: one global search hit. <c>Path</c> is its RnHuntarr library page, <c>Link</c> its page in the *arr,
/// <c>Image</c> its poster or cover through the cover endpoint (LIB-45; an episode's show, a track's album).
/// <c>Playable</c>: something of it is downloaded (USERS-22).</summary>
public sealed record SearchHit(ArrApp App, Guid InstanceId, string InstanceName, string Kind, string Title, string? Subtitle,
    string Path, string? Link, string? Image = null, int Score = 0, SongRef? Song = null, bool Playable = false);

/// <summary>QUEUE-05: what a Lidarr track hit needs to be added to a playlist, or played (UI-52); null on every other hit.</summary>
public sealed record SongRef(int TrackId, int ArtistId, int AlbumId, string Artist, string Album, bool HasFile, int TrackFileId = 0);

/// <summary>QUEUE-05: one song found for a playlist.</summary>
public sealed record SongHit(Guid InstanceId, int TrackId, int ArtistId, int AlbumId, string Title, string Artist, string Album, string? Image, bool HasFile);

/// <summary>LIB-26: every Sonarr show and episode, Radarr movie and Lidarr artist, album and track, kept per instance for a while.
/// LIB-44: read through the library cache (CACHE-01), so a show or artist already cached costs no *arr call, and split in two
/// parts per instance: titles (shows, movies, artists, albums) and the slower deep part (episodes, tracks), built only when asked.</summary>
public sealed class SearchIndex(ArrClientFactory arr, TimeProvider clock, ILogger<SearchIndex> log)
{
    // A snapshot refreshed every 10 minutes, and dropped whenever the library cache invalidates a list (CACHE-12).
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailedTtl = TimeSpan.FromMinutes(1); // an instance that is down is not asked again on every keystroke
    private readonly ConcurrentDictionary<(Guid, bool Deep), (DateTimeOffset At, Task<List<SearchHit>> Hits)> _cache = new();

    /// <summary>CACHE-12: the next search rebuilds this instance's snapshot (every instance's when null).</summary>
    public void Drop(Guid? instanceId)
    {
        if (instanceId is not { } id) _cache.Clear();
        else foreach (var deep in new[] { false, true }) _cache.TryRemove((id, deep), out _);
    }

    public Task<List<SearchHit>> For(Instance instance, GeneralSettings general, ArrCache cache, bool deep)
    {
        var now = clock.GetUtcNow();
        var entry = _cache.AddOrUpdate((instance.Id, deep), _ => (now, Build(instance, general, cache, deep)),
            (_, old) => now - old.At < (old.Hits.IsFaulted ? FailedTtl : Ttl) ? old : (now, Build(instance, general, cache, deep)));
        return entry.Hits;
    }

    private async Task<List<SearchHit>> Build(Instance i, GeneralSettings general, ArrCache cache, bool deep)
    {
        // Not the request's token: a closed dialog must not cancel a build other searches wait on.
        var ct = CancellationToken.None;
        var client = arr.Create(i, general);
        var url = i.ApiUrl.TrimEnd('/');
        // The library pages' own cache entries, so search and pages share one copy (and a stale one is still good enough to search).
        async Task<T> Cached<T>(string key, string path) => (await cache.Get(i, key, false, t => client.Get<T>(path, t), ct)).Value;
        string? Link(string page, string? key) => key is { Length: > 0 } ? $"{url}/{page}/{Uri.EscapeDataString(key)}" : null;
        SearchHit Hit(string kind, string title, string? subtitle, string path, string? link, List<ArrImage>? images, string type, bool playable) =>
            new(i.App, i.Id, i.Name, kind, title, subtitle, $"/{i.App.ToString().ToLowerInvariant()}/{i.Id}{path}", link, Cover(i.Id, images, type), Playable: playable);
        if (deep) await For(i, general, cache, false); // the lists it needs are then in the cache; asked of the *arr once
        var hits = new ConcurrentBag<SearchHit>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct };
        try
        {
            switch (i.App)
            {
                case ArrApp.Sonarr:
                    var series = await Cached<List<SonarrSeries>>("series", "series");
                    if (!deep)
                        foreach (var s in series) hits.Add(Hit("Show", s.Title, s.Year > 0 ? s.Year.ToString() : null, $"/{s.Id}", Link("series", s.TitleSlug), s.Images, "poster", s.Statistics?.EpisodeFileCount > 0));
                    else
                        await Parallel.ForEachAsync(series, parallel, async (s, token) =>
                        {
                            var episodes = await LibraryEndpoints.Episodes(cache, i, client, s.Id, false, token);
                            foreach (var e in episodes.Value.Episodes)
                                if (!string.IsNullOrWhiteSpace(e.Title))
                                    hits.Add(Hit("Episode", e.Title, $"{s.Title} · S{e.SeasonNumber:00}E{e.EpisodeNumber:00}",
                                        $"/{s.Id}/{e.SeasonNumber}", Link("series", s.TitleSlug), s.Images, "poster", e.HasFile));
                        });
                    break;
                case ArrApp.Radarr:
                    if (!deep)
                        foreach (var m in await Cached<List<RadarrMovieIn>>("movies", "movie"))
                            hits.Add(Hit("Movie", m.Title, m.Year > 0 ? m.Year.ToString() : null, $"/{m.Id}", Link("movie", m.TitleSlug), m.Images, "poster", m.HasFile));
                    break;
                case ArrApp.Lidarr:
                    var artists = (await Cached<List<LidarrArtist>>("artists", "artist")).ToDictionary(a => a.Id);
                    var albums = (await Cached<List<LidarrAlbum>>("albums", "album")).ToDictionary(a => a.Id);
                    if (!deep)
                    {
                        foreach (var a in artists.Values) hits.Add(Hit("Artist", a.ArtistName, null, $"/{a.Id}", Link("artist", a.ForeignArtistId), a.Images, "poster", a.Statistics?.TrackFileCount > 0));
                        foreach (var a in albums.Values)
                            hits.Add(Hit("Album", a.Title, artists.GetValueOrDefault(a.ArtistId)?.ArtistName, $"/{a.ArtistId}/{a.Id}", Link("album", a.ForeignAlbumId), a.Images, "cover", a.Statistics?.TrackFileCount > 0));
                    }
                    else
                        await Parallel.ForEachAsync(artists.Values, parallel, async (artist, token) =>
                        {
                            var tracks = await cache.Get(i, $"tracks/artist/{artist.Id}", false,
                                t => client.Get<List<LidarrTrack>>($"track?artistId={artist.Id}", t), token);
                            foreach (var t in tracks.Value)
                                if (!string.IsNullOrWhiteSpace(t.Title) && albums.TryGetValue(t.AlbumId, out var album))
                                    hits.Add(Hit("Track", t.Title, $"{artist.ArtistName} · {album.Title}", $"/{artist.Id}/{album.Id}",
                                        Link("album", album.ForeignAlbumId), album.Images, "cover", t.HasFile)
                                        with { Song = new(t.Id, artist.Id, album.Id, artist.ArtistName, album.Title, t.HasFile, t.TrackFileId) });
                        });
                    break;
            }
        }
        catch (Exception e)
        {
            log.LogWarning("Global search could not read {App} instance {Name}: {Reason}", i.App, i.Name, ArrErrors.Describe(e, i.App));
            throw; // faulted: a search a minute later tries again
        }
        return [.. hits];
    }

    /// <summary>The cover endpoint's URL for the image of <paramref name="type"/>, as the UI's <c>cover()</c> builds it; null when the *arr has none.</summary>
    public static string? Cover(Guid instanceId, List<ArrImage>? images, string type)
    {
        var url = images?.FirstOrDefault(m => m.CoverType == type)?.Url;
        var at = url?.IndexOf("MediaCover/", StringComparison.Ordinal) ?? -1;
        return url is null || at < 0 ? null : $"/api/instances/{instanceId}/cover/{url[(at + "MediaCover/".Length)..].Split('?')[0]}";
    }

    /// <summary>How well <paramref name="query"/> matches a hit, best first; 0 = no match. The title counts most; the subtitle
    /// (show, artist, album, SxxEyy) only lets every word of the query be found somewhere.</summary>
    public static int Score(string query, string title, string? subtitle)
    {
        var q = query.Trim().ToLowerInvariant();
        var t = title.ToLowerInvariant();
        if (q.Length == 0) return 0;
        var score = t == q ? 1000
            : t.StartsWith(q) ? 800
            : t.Contains(' ' + q) ? 600
            : t.Contains(q) ? 400
            : q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All($"{t} {subtitle?.ToLowerInvariant()}".Contains) ? 200
            : 0;
        return score == 0 ? 0 : score - Math.Min(t.Length - Math.Min(q.Length, t.Length), 199); // closer in length ranks higher
    }

    /// <summary>Shows, movies and artists before albums, before episodes and tracks, at the same score.</summary>
    public static int Rank(string kind) => kind switch { "Album" => 1, "Episode" or "Track" => 2, _ => 0 };
}

public static class SearchEndpoints
{
    private const int Limit = 10;

    public static void MapSearchEndpoints(this IEndpointRouteBuilder app)
    {
        // LIB-26: an empty q only warms the indexes (the dialog sends one on opening) and returns [].
        // LIB-44: library (sonarr, radarr or lidarr) searches only that kind of library; deep=false leaves out episodes and tracks.
        app.MapGet("/api/search", async (string? q, string? library, bool? deep, HttpContext ctx, HuntarrDb db, SearchIndex index, ArrCache cache, CancellationToken ct) =>
        {
            var admin = Auth.IsAdmin(ctx); // USERS-22: a user finds what can be played, without its page in the *arr
            ArrApp[] all = [ArrApp.Sonarr, ArrApp.Radarr, ArrApp.Lidarr];
            if (library is { Length: > 0 } && !all.Any(a => a.ToString().Equals(library, StringComparison.OrdinalIgnoreCase)))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["library"] = ["library must be sonarr, radarr or lidarr."] });
            var apps = all.Where(a => library is not { Length: > 0 } || a.ToString().Equals(library, StringComparison.OrdinalIgnoreCase)).ToArray();
            var instances = await db.Instances.AsNoTracking()
                .Where(i => i.DeletedAt == null && (admin || i.Enabled) && i.ApiUrl != "" && i.ApiKey != "" && apps.Contains(i.App))
                .ToListAsync(ct);
            var general = await db.GeneralSettings.SingleAsync(ct);
            var builds = instances.Select(i => index.For(i, general, cache, false))
                .Concat(deep == false ? [] : instances.Select(i => index.For(i, general, cache, true))).ToList();
            if (string.IsNullOrWhiteSpace(q)) return Results.Ok(Array.Empty<SearchHit>());
            // One 5 s wait for them all: a slow part keeps building for the next search; a failed one is logged by the index.
            await Task.WhenAny(Task.WhenAll(builds), Task.Delay(TimeSpan.FromSeconds(5), ct));
            ct.ThrowIfCancellationRequested();
            return Results.Ok(builds.Where(b => b.IsCompletedSuccessfully).SelectMany(b => b.Result)
                .Where(h => admin || h.Playable).Select(h => admin ? h : h with { Link = null })
                .Select(h => h with { Score = SearchIndex.Score(q, h.Title, h.Subtitle) })
                .Where(h => h.Score > 0)
                .OrderByDescending(h => h.Score).ThenBy(h => SearchIndex.Rank(h.Kind)).ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
                .Take(Limit).ToList());
        });

        // QUEUE-05: Lidarr songs for a playlist, matched on title, artist and album (every word somewhere), best first.
        // field narrows it to the title, artist or album; artist and album list every song they match (up to ListLimit),
        // grouped by artist and album, so a whole discography can be ticked. complete is false while some instance's tracks
        // are still being read (the next search may find more).
        app.MapGet("/api/songs", async (string? q, string? field, HuntarrDb db, SearchIndex index, ArrCache cache, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(q)) return Results.Ok(new { songs = Array.Empty<SongHit>(), complete = true });
            var instances = await db.Instances.AsNoTracking()
                .Where(i => i.DeletedAt == null && i.ApiUrl != "" && i.ApiKey != "" && i.App == ArrApp.Lidarr).ToListAsync(ct);
            var general = await db.GeneralSettings.SingleAsync(ct);
            var builds = instances.Select(i => index.For(i, general, cache, true)).ToList();
            await Task.WhenAny(Task.WhenAll(builds), Task.Delay(TimeSpan.FromSeconds(5), ct));
            ct.ThrowIfCancellationRequested();
            var tracks = builds.Where(b => b.IsCompletedSuccessfully).SelectMany(b => b.Result).Where(h => h.Song is not null);
            var scored = field switch
            {
                "title" => tracks.Select(h => (Hit: h, Score: SearchIndex.Score(q, h.Title, null))),
                "artist" => tracks.Select(h => (Hit: h, Score: SearchIndex.Score(q, h.Song!.Artist, null))),
                "album" => tracks.Select(h => (Hit: h, Score: SearchIndex.Score(q, h.Song!.Album, null))),
                _ => tracks.Select(h => (Hit: h, Score: SearchIndex.Score(q, h.Title, h.Subtitle))),
            };
            scored = scored.Where(x => x.Score > 0);
            var ordered = field is "artist" or "album"
                ? scored.OrderByDescending(x => x.Score).ThenBy(x => x.Hit.Song!.Artist, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.Hit.Song!.Album, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase)
                    .Take(ListLimit)
                : scored.OrderByDescending(x => x.Score).ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase).Take(SongLimit);
            var songs = ordered
                .Select(x => new SongHit(x.Hit.InstanceId, x.Hit.Song!.TrackId, x.Hit.Song.ArtistId, x.Hit.Song.AlbumId, x.Hit.Title,
                    x.Hit.Song.Artist, x.Hit.Song.Album, x.Hit.Image, x.Hit.Song.HasFile))
                .ToList();
            return Results.Ok(new { songs, complete = builds.All(b => b.IsCompleted) });
        });
    }

    private const int SongLimit = 100;
    private const int ListLimit = 2000; // shortcut: a cap on an artist/album listing; page it if a match ever tops this
}
