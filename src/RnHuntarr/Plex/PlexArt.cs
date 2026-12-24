using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Plex;

/// <summary>PLEX-09: a movie or show as Plex shows it. Id as in <see cref="PlexPlay"/>; Thumb and Art are Plex's own paths, empty when it has none.</summary>
public sealed record PlexTitle(long Key, int? Id, string Thumb, string Art, string Summary, long UpdatedAt, Dictionary<int, string> Seasons);
/// <summary>PLEX-10: an episode's picture and description.</summary>
public sealed record PlexEpisode(int Season, int Episode, string Thumb, string Summary);

/// <summary>PLEX-09..11: Plex's artwork and descriptions, put over Sonarr's and Radarr's. What Plex doesn't have, or can't give now, stays theirs.</summary>
public sealed partial class PlexArt(IServiceScopeFactory scopes, PlexApi api, TimeProvider clock, ILogger<PlexArt> log)
{
    /// <summary>How old what is known of Plex may get.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);
    /// <summary>A page has the *arr's to show, so it doesn't wait long for Plex, nor for each picture of a server that doesn't answer.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5), RetryAfter = TimeSpan.FromMinutes(1);

    private sealed record Library(PlexSettings Plex, GeneralSettings General, Dictionary<int, PlexTitle> Movies, Dictionary<int, PlexTitle> Shows, HashSet<string> Paths,
        ILookup<int, long> MovieKeys, ILookup<int, long> ShowKeys);

    private readonly SemaphoreSlim _slots = new(6);
    private Library? _library;
    private DateTimeOffset _readAt, _retryAt;

    public bool HasShows => _library?.Shows.Count > 0;
    private bool Down => clock.GetUtcNow() < _retryAt;

    /// <summary>Reads which artwork Plex has, when that is too old or <paramref name="now"/>.</summary>
    public async Task Refresh(bool now, CancellationToken ct)
    {
        if (!now && _library is not null && clock.GetUtcNow() - _readAt < Every) return;
        PlexSettings? plex = null;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            plex = await db.PlexSettings.AsNoTracking().SingleAsync(ct);
            if (!plex.Enabled || plex.ApiUrl.Length == 0 || !plex.HasApiKey) { _library = null; return; }
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var (movies, shows) = await api.GetArt(plex, general, ct);
            // the same title can be in two libraries (4K)
            static Dictionary<int, PlexTitle> ById(List<PlexTitle> titles) => titles.Where(t => t.Id > 0).GroupBy(t => t.Id!.Value)
                .ToDictionary(g => g.Key, g => g.FirstOrDefault(t => t.Thumb.Length > 0) ?? g.First());
            static ILookup<int, long> Keys(List<PlexTitle> titles) => titles.Where(t => t.Id > 0).ToLookup(t => t.Id!.Value, t => t.Key);
            var library = new Library(plex, general, ById(movies), ById(shows), [], Keys(movies), Keys(shows));
            foreach (var t in library.Movies.Values.Concat(library.Shows.Values)) library.Paths.UnionWith([t.Thumb, t.Art, .. t.Seasons.Values]);
            (_library, _readAt, _retryAt) = (library, clock.GetUtcNow(), default);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            using var logScope = log.BeginAppScope(Logging.Plex);
            log.LogWarning("Reading artwork from Plex failed: {Error}\n  {Details}", PlexApi.Describe(e), PlexApi.Detail(e)); // PLEX-13
            if (_library?.Plex.ApiUrl != plex?.ApiUrl) _library = null; // another server's numbers mean other titles
        }
    }

    public RadarrMovieIn Over(RadarrMovieIn m) => _library?.Movies.GetValueOrDefault(m.TmdbId) is not { } p ? m
        : m with { Overview = Text(p.Summary, m.Overview), Images = Images(m.Images, m.Id, ("poster", p.Thumb), ("fanart", p.Art)) };

    public SonarrSeries Over(SonarrSeries s) => _library?.Shows.GetValueOrDefault(s.TvdbId) is not { } p ? s
        : s with
        {
            Overview = Text(p.Summary, s.Overview), Images = Images(s.Images, s.Id, ("poster", p.Thumb), ("fanart", p.Art)),
            Seasons = s.Seasons?.ConvertAll(x => x with { Images = Images(x.Images, s.Id, ("poster", p.Seasons.GetValueOrDefault(x.SeasonNumber) ?? "")) }),
        };

    private static string? Text(string plex, string? arr) => string.IsNullOrWhiteSpace(plex) ? arr : plex;

    /// <summary>The address names Plex's version of the picture, so a new one in Plex is a new address.</summary>
    private static List<ArrImage>? Images(List<ArrImage>? images, int item, params (string Type, string Path)[] plex)
    {
        var own = plex.Select(p => (p.Type, Match: ArtPath().Match(p.Path))).Where(p => p.Match.Success)
            .Select(p => new ArrImage(p.Type, $"/MediaCover/{item}/plex-{p.Match.Groups[1]}-{p.Match.Groups[2]}-{p.Match.Groups[3]}.jpg")).ToList();
        return own.Count == 0 ? images : [.. own, .. images?.Where(i => own.All(o => o.CoverType != i.CoverType)) ?? []];
    }

    /// <summary>PLEX-10: a show's episodes in Plex; none when it isn't there or Plex doesn't answer. Kept with the show's instance.</summary>
    public async Task<List<PlexEpisode>> Episodes(ArrCache cache, Instance instance, int tvdbId, CancellationToken ct)
    {
        if (_library is not { } library || library.Shows.GetValueOrDefault(tvdbId) is not { } show) return [];
        List<PlexEpisode> known = [];
        try
        {
            Task<CacheResult<List<PlexEpisode>>> Read(bool again) => cache.Get(instance, $"plex/{show.Key}/{show.UpdatedAt}", again,
                t => Down ? throw new TimeoutException("Plex doesn't answer.") : api.GetEpisodeArt(library.Plex, show.Key, library.General, t), ct).WaitAsync(Patience, clock, ct);
            var read = await Read(false);
            known = read.Value;
            return read.Age < Every || Down ? known : (await Read(true)).Value;
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { Failed(e); return known; }
    }

    /// <summary>PLEX-11: one of the pictures named by <see cref="Over(SonarrSeries)"/> or <see cref="Episodes"/>, from the cover cache when it has it.
    /// Null: Plex can't give it now.</summary>
    public async Task<(byte[] Bytes, string ContentType)?> Picture(CoverCache covers, Guid instance, string path, int width, int height, CancellationToken ct, bool episode = false)
    {
        if (ArtPath().Match(path) is not { Success: true } m) return null;
        try
        {
            return await covers.Get(instance, $"plex-{m.Groups[1]}-{m.Groups[2]}-{m.Groups[3]}-{width}.jpg", async () =>
            {
                await _slots.WaitAsync(ct);
                try
                {
                    if (_library is not { } library || Down) throw new TimeoutException("Plex doesn't answer.");
                    if (!episode && !library.Paths.Contains(path)) throw new HttpRequestException("Not in Plex.", null, HttpStatusCode.NotFound); // a made-up address
                    return await api.GetPicture(library.Plex, path, width, height, Patience, library.General, ct);
                }
                finally { _slots.Release(); }
            }, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { Failed(e); return null; }
    }

    /// <summary>SUBS-06: has Plex pick up a subtitle saved or deleted beside a movie (its TMDB number) or episodes (their show's TVDB number); it often doesn't by itself.
    /// <paramref name="inside"/>: the tracks in the file changed too. Null: Plex isn't connected or doesn't have it; false: it couldn't be told.</summary>
    public async Task<bool?> SubtitlesChanged(bool movie, int id, int season, List<int> episodes, bool inside = false)
    {
        try { return await Tell().WaitAsync(Patience, clock); } // a slow one goes on by itself
        catch (Exception e)
        {
            using var logScope = log.BeginAppScope(Logging.Plex);
            log.LogWarning("Couldn't tell Plex about changed subtitles: {Error}\n  {Details}", PlexApi.Describe(e), PlexApi.Detail(e));
            Failed(e);
            return false;
        }

        async Task<bool?> Tell()
        {
            if (Down) return false;
            bool Known() => _library is { } l && (movie ? l.MovieKeys : l.ShowKeys).Contains(id);
            if (!Known() && clock.GetUtcNow() - _readAt > RetryAfter) await Refresh(true, CancellationToken.None); // it may be new there
            if (!Known() || _library is not { } library) return null;
            var keys = (movie ? library.MovieKeys : library.ShowKeys)[id].ToList(); // every copy: the same title can be in two libraries
            if (!movie)
            {
                var shows = keys;
                keys = [];
                foreach (var show in shows)
                    keys.AddRange((await api.GetEpisodes(library.Plex, library.Plex.ApiKey, show, library.General, CancellationToken.None))
                        .Where(e => e.Season == season && episodes.Contains(e.Episode)).Select(e => e.Key));
            }
            foreach (var key in keys)
                foreach (var what in inside ? new[] { "refresh", "analyze" } : ["refresh"])
                    await api.Reread(library.Plex, key, what, library.General, CancellationToken.None);
            return keys.Count > 0 ? true : null;
        }
    }

    private void Failed(Exception e)
    {
        if (!Down && e is TimeoutException or HttpRequestException { StatusCode: null }) _retryAt = clock.GetUtcNow() + RetryAfter;
        using var logScope = log.BeginAppScope(Logging.Plex);
        log.LogDebug("Artwork from Plex: {Error}\n  {Details}", PlexApi.Describe(e), PlexApi.Detail(e));
    }

    [GeneratedRegex("^/library/metadata/([0-9]+)/(thumb|art)/([0-9]+)$")]
    private static partial Regex ArtPath();
}
