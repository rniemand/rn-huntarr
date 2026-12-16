using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>LIB-26: one global search hit. <c>Path</c> is its RnHuntarr library page, <c>Link</c> its page in the *arr.</summary>
public sealed record SearchHit(ArrApp App, Guid InstanceId, string InstanceName, string Kind, string Title, string? Subtitle,
    string Path, string? Link, int Score = 0);

// The fields the index needs that the library records leave out.
public sealed record SearchEpisode(int SeriesId, int SeasonNumber, int EpisodeNumber, string? Title);
public sealed record SearchAlbum(int Id, int ArtistId, string Title, string? ForeignAlbumId);
public sealed record SearchTrack(int AlbumId, string? Title);

/// <summary>LIB-26: every Sonarr show and episode, Radarr movie and Lidarr artist, album and track, kept per instance for a while
/// because Sonarr and Lidarr list episodes and tracks only per show / artist.</summary>
public sealed class SearchIndex(ArrClientFactory arr, TimeProvider clock, ILogger<SearchIndex> log)
{
    // A whole-library snapshot refreshed every 10 minutes, and dropped whenever the library cache invalidates a list (CACHE-12).
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailedTtl = TimeSpan.FromMinutes(1); // an instance that is down is not asked again on every keystroke
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, Task<List<SearchHit>> Hits)> _cache = new();

    /// <summary>CACHE-12: the next search rebuilds this instance's snapshot (every instance's when null).</summary>
    public void Drop(Guid? instanceId)
    {
        if (instanceId is { } id) _cache.TryRemove(id, out _); else _cache.Clear();
    }

    public Task<List<SearchHit>> For(Instance instance, GeneralSettings general)
    {
        var now = clock.GetUtcNow();
        var entry = _cache.AddOrUpdate(instance.Id, _ => (now, Build(instance, general)),
            (_, old) => now - old.At < (old.Hits.IsFaulted ? FailedTtl : Ttl) ? old : (now, Build(instance, general)));
        return entry.Hits;
    }

    private async Task<List<SearchHit>> Build(Instance i, GeneralSettings general)
    {
        // Not the request's token: a closed dialog must not cancel a build other searches wait on.
        var ct = CancellationToken.None;
        var client = arr.Create(i, general);
        var url = i.ApiUrl.TrimEnd('/');
        string? Link(string page, string? key) => key is { Length: > 0 } ? $"{url}/{page}/{Uri.EscapeDataString(key)}" : null;
        SearchHit Hit(string kind, string title, string? subtitle, string path, string? link) =>
            new(i.App, i.Id, i.Name, kind, title, subtitle, $"/{i.App.ToString().ToLowerInvariant()}/{i.Id}{path}", link);
        var hits = new ConcurrentBag<SearchHit>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct };
        try
        {
            switch (i.App)
            {
                case ArrApp.Sonarr:
                    var series = await client.Get<List<SonarrSeries>>("series", ct);
                    foreach (var s in series) hits.Add(Hit("Show", s.Title, s.Year > 0 ? s.Year.ToString() : null, $"/{s.Id}", Link("series", s.TitleSlug)));
                    await Parallel.ForEachAsync(series, parallel, async (s, token) =>
                    {
                        foreach (var e in await client.Get<List<SearchEpisode>>($"episode?seriesId={s.Id}", token))
                            if (!string.IsNullOrWhiteSpace(e.Title))
                                hits.Add(Hit("Episode", e.Title, $"{s.Title} · S{e.SeasonNumber:00}E{e.EpisodeNumber:00}",
                                    $"/{s.Id}/{e.SeasonNumber}", Link("series", s.TitleSlug)));
                    });
                    break;
                case ArrApp.Radarr:
                    foreach (var m in await client.Get<List<RadarrMovieIn>>("movie", ct))
                        hits.Add(Hit("Movie", m.Title, m.Year > 0 ? m.Year.ToString() : null, $"/{m.Id}", Link("movie", m.TitleSlug)));
                    break;
                case ArrApp.Lidarr:
                    var artists = (await client.Get<List<LidarrArtist>>("artist", ct)).ToDictionary(a => a.Id);
                    var albums = (await client.Get<List<SearchAlbum>>("album", ct)).ToDictionary(a => a.Id);
                    foreach (var a in artists.Values) hits.Add(Hit("Artist", a.ArtistName, null, $"/{a.Id}", Link("artist", a.ForeignArtistId)));
                    foreach (var a in albums.Values)
                        hits.Add(Hit("Album", a.Title, artists.GetValueOrDefault(a.ArtistId)?.ArtistName, $"/{a.ArtistId}/{a.Id}", Link("album", a.ForeignAlbumId)));
                    await Parallel.ForEachAsync(artists.Values, parallel, async (artist, token) =>
                    {
                        foreach (var t in await client.Get<List<SearchTrack>>($"track?artistId={artist.Id}", token))
                            if (!string.IsNullOrWhiteSpace(t.Title) && albums.TryGetValue(t.AlbumId, out var album))
                                hits.Add(Hit("Track", t.Title, $"{artist.ArtistName} · {album.Title}", $"/{artist.Id}/{album.Id}",
                                    Link("album", album.ForeignAlbumId)));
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
        app.MapGet("/api/search", async (string? q, HuntarrDb db, SearchIndex index, CancellationToken ct) =>
        {
            var instances = await db.Instances.AsNoTracking()
                .Where(i => i.DeletedAt == null && i.ApiUrl != "" && i.ApiKey != ""
                    && (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr || i.App == ArrApp.Lidarr))
                .ToListAsync(ct);
            var general = await db.GeneralSettings.SingleAsync(ct);
            var builds = instances.Select(i => index.For(i, general)).ToList();
            if (string.IsNullOrWhiteSpace(q)) return Results.Ok(Array.Empty<SearchHit>());
            var all = new List<SearchHit>();
            foreach (var build in builds)
            {
                try { all.AddRange(await build.WaitAsync(TimeSpan.FromSeconds(5), ct)); } // a slow instance keeps building for the next search
                catch (Exception) when (!ct.IsCancellationRequested) { } // logged by the index (or still building); search the others
            }
            return Results.Ok(all
                .Select(h => h with { Score = SearchIndex.Score(q, h.Title, h.Subtitle) })
                .Where(h => h.Score > 0)
                .OrderByDescending(h => h.Score).ThenBy(h => SearchIndex.Rank(h.Kind)).ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
                .Take(Limit).ToList());
        });
    }
}
