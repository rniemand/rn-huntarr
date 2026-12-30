using System.Collections.Concurrent;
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
public sealed partial class PlexArt(IServiceScopeFactory scopes, PlexApi api, PlexGate gate, TimeProvider clock, ILogger<PlexArt> log)
{
    /// <summary>How old what is known of Plex may get.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);
    /// <summary>A Plex that takes longer than Patience isn't asked again for a while. PLEX-14: a page has the *arr's to show, so it waits no longer than Glance;
    /// what Plex says later is kept for the next time.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5), Glance = TimeSpan.FromSeconds(2);

    private sealed record Library(PlexSettings Plex, GeneralSettings General, Dictionary<int, PlexTitle> Movies, Dictionary<int, PlexTitle> Shows, HashSet<string> Paths,
        ILookup<int, long> MovieKeys, ILookup<int, long> ShowKeys);

    private Library? _library;
    private DateTimeOffset _readAt;
    /// <summary>PLEX-14: a page waited in vain, so the next ones don't wait at all until Plex has answered something.</summary>
    private volatile bool _slow;
    private readonly ConcurrentDictionary<(Guid, string), Lazy<Task<(byte[] Bytes, string ContentType)?>>> _fetching = new();

    public bool HasShows => _library?.Shows.Count > 0;
    private bool Down => gate.Down;

    /// <summary>Reads which artwork Plex has, when that is too old or <paramref name="now"/>. False: it couldn't.</summary>
    public async Task<bool> Refresh(bool now, CancellationToken ct)
    {
        if (!now && _library is not null && clock.GetUtcNow() - _readAt < Every) return true;
        PlexSettings? plex = null;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            plex = await db.PlexSettings.AsNoTracking().SingleAsync(ct);
            if (!plex.Enabled || plex.ApiUrl.Length == 0 || !plex.HasApiKey) { _library = null; return true; }
            var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
            var (movies, shows) = await api.GetArt(plex, general, ct);
            // the same title can be in two libraries (4K)
            static Dictionary<int, PlexTitle> ById(List<PlexTitle> titles) => titles.Where(t => t.Id > 0).GroupBy(t => t.Id!.Value)
                .ToDictionary(g => g.Key, g => g.FirstOrDefault(t => t.Thumb.Length > 0) ?? g.First());
            static ILookup<int, long> Keys(List<PlexTitle> titles) => titles.Where(t => t.Id > 0).ToLookup(t => t.Id!.Value, t => t.Key);
            var library = new Library(plex, general, ById(movies), ById(shows), [], Keys(movies), Keys(shows));
            foreach (var t in library.Movies.Values.Concat(library.Shows.Values)) library.Paths.UnionWith([t.Thumb, t.Art, .. t.Seasons.Values]);
            (_library, _readAt) = (library, clock.GetUtcNow());
            gate.Answered();
            _slow = false;
            return true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            using var logScope = log.BeginAppScope(Logging.Plex);
            log.LogWarning("Reading artwork from Plex failed: {Error}\n  {Details}", PlexApi.Describe(e), PlexApi.Detail(e)); // PLEX-13
            if (_library?.Plex.ApiUrl != plex?.ApiUrl) _library = null; // another server's numbers mean other titles
            return false;
        }
    }

    /// <summary>PLEX-21: the TMDB number of a movie, or the TVDB number of a show, by its number in Plex; null when it isn't known.</summary>
    public int? IdOf(long key, bool movie) => (movie ? _library?.MovieKeys : _library?.ShowKeys)?.FirstOrDefault(g => g.Contains(key))?.Key;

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

    /// <summary>PLEX-10: a show's episodes in Plex; none when it isn't there or hasn't answered yet. Kept with the show's instance.</summary>
    public async Task<List<PlexEpisode>> Episodes(ArrCache cache, Instance instance, int tvdbId, CancellationToken ct)
    {
        if (_library is not { } library || library.Shows.GetValueOrDefault(tvdbId) is not { } show) return [];
        var key = $"plex/{show.Key}/{show.UpdatedAt}";
        Task<CacheResult<List<PlexEpisode>>> Read(bool again) => cache.Get(instance, key, again, Ask, CancellationToken.None); // goes on when the page doesn't wait
        try
        {
            var kept = (await cache.Values<List<PlexEpisode>>(instance.Id, [key], ct)).ContainsKey(key);
            if (!kept && Down) return [];
            var reading = Read(false);
            var read = await (kept ? reading.WaitAsync(ct) : Wait(reading, ct));
            if (kept && read.Age >= Every && !Down) Forget(Read(true));
            return read.Value;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return []; }

        async Task<List<PlexEpisode>> Ask(CancellationToken t)
        {
            var asked = api.GetEpisodeArt(library.Plex, show.Key, library.General, t);
            try { await asked.WaitAsync(Patience, clock, t); }
            catch (Exception e) { Failed(e); }
            var episodes = await asked;
            _slow = false;
            return episodes;
        }
    }

    /// <summary>PLEX-14: what a page waits for Plex. Throws when that is over; the task itself goes on.</summary>
    private async Task<T> Wait<T>(Task<T> task, CancellationToken ct)
    {
        try { return await task.WaitAsync(_slow ? TimeSpan.Zero : Glance, clock, ct); }
        catch (TimeoutException) when (!task.IsCompleted)
        {
            _slow = true;
            Forget(task);
            throw;
        }
    }

    /// <summary>Nobody waits for it any more; it has logged what went wrong itself.</summary>
    private static void Forget(Task task) => _ = task.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <summary>PLEX-11: one of the pictures named by <see cref="Over(SonarrSeries)"/> or <see cref="Episodes"/>, from the cover cache when it has it.
    /// Null: Plex can't give it now.</summary>
    public async Task<(byte[] Bytes, string ContentType)?> Picture(CoverCache covers, Guid instance, string path, int width, int height, CancellationToken ct, bool episode = false)
    {
        if (ArtPath().Match(path) is not { Success: true } m) return null;
        var name = $"plex-{m.Groups[1]}-{m.Groups[2]}-{m.Groups[3]}-{width}.jpg";
        try { return await Wait(_fetching.GetOrAdd((instance, name), _ => new(Fetch)).Value, ct); }
        catch (TimeoutException) { return covers.Kept(instance, name) is { } file ? (await File.ReadAllBytesAsync(file, ct), "image/jpeg") : null; }

        async Task<(byte[] Bytes, string ContentType)?> Fetch()
        {
            try
            {
                return await covers.Get(instance, name, async () =>
                {
                    if (_library is not { } library || Down) throw new TimeoutException("Plex doesn't answer.");
                    if (!episode && !library.Paths.Contains(path)) throw new HttpRequestException("Not in Plex.", null, HttpStatusCode.NotFound); // a made-up address
                    var picture = await api.GetPicture(library.Plex, path, width, height, Patience, library.General, CancellationToken.None);
                    _slow = false;
                    return picture;
                }, CancellationToken.None);
            }
            catch (Exception e) { Failed(e); return null; }
            finally { _fetching.TryRemove((instance, name), out _); }
        }
    }

    /// <summary>SUBS-06: has Plex pick up a subtitle saved or deleted beside a movie (its TMDB number) or episodes (their show's TVDB number); it often doesn't by itself.
    /// Null: Plex isn't connected or doesn't have it; false: it couldn't be told.</summary>
    public async Task<bool?> SubtitlesChanged(bool movie, int id, int season, List<int> episodes)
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
            if (await Knows(movie, id) is not { } library) return null;
            var keys = Keys(library, movie, id, await EpisodesOf(library, movie, id, PlexLane.Person), season, episodes);
            foreach (var key in keys) await api.Reread(library.Plex, key, "refresh", library.General, CancellationToken.None, PlexLane.Person);
            return keys.Count > 0 ? true : null;
        }
    }

    /// <summary>What is known of Plex, if it has this title; else null. Throws when that can't be said, as Plex doesn't answer.</summary>
    private async Task<Library?> Knows(bool movie, int id)
    {
        bool Known() => _library is { } l && (movie ? l.MovieKeys : l.ShowKeys).Contains(id);
        if (!Known() && clock.GetUtcNow() - _readAt > PlexGate.Rest && !await Refresh(true, CancellationToken.None)) throw new TimeoutException("Plex doesn't answer."); // it may be new there
        return Known() ? _library : null;
    }

    /// <summary>A show's episodes in every library that has it; none of a movie.</summary>
    private async Task<List<PlexItem>> EpisodesOf(Library library, bool movie, int id, PlexLane lane = PlexLane.Background)
    {
        List<PlexItem> all = [];
        if (!movie)
            foreach (var show in library.ShowKeys[id])
                try { all.AddRange(await api.GetEpisodes(library.Plex, library.Plex.ApiKey, show, library.General, CancellationToken.None, lane)); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { } // gone from Plex since
        return all;
    }

    /// <summary>Every copy: the same title can be in two libraries.</summary>
    private static List<long> Keys(Library library, bool movie, int id, List<PlexItem> all, int season, List<int> episodes) =>
        movie ? [.. library.MovieKeys[id]] : [.. all.Where(e => e.Season == season && episodes.Contains(e.Episode)).Select(e => e.Key)];

    /// <summary>PLEX-15: a file whose tracks changed. At: when.</summary>
    private sealed record Change(bool Movie, int Id, int Season, List<int> Episodes, DateTimeOffset At);
    // shortcut: kept in memory, so a restart forgets them; put them in the database if people miss it. Plex's own nightly maintenance finds them too.
    private readonly List<Change> _changes = [];
    private bool _telling;
    /// <summary>PLEX-15: Plex is told once no file has changed for Quiet, or the first one has waited for Longest; when it doesn't answer, again after RetryTell, each time
    /// twice as long up to Longest, for a day.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1), Longest = TimeSpan.FromHours(1), RetryTell = TimeSpan.FromMinutes(5), GiveUp = TimeSpan.FromDays(1);

    /// <summary>SUBS-10, PLEX-15: has Plex read a file's tracks again, some time soon: analyzing is work for it, so many at once would keep it from anything else.</summary>
    public void FileChanged(bool movie, int id, int season, List<int> episodes)
    {
        lock (_changes)
        {
            _changes.RemoveAll(c => c.Movie == movie && c.Id == id && c.Season == season && c.Episodes.SequenceEqual(episodes));
            _changes.Add(new(movie, id, season, episodes, clock.GetUtcNow()));
            if (_telling) return;
            _telling = true;
        }
        _ = Task.Run(TellAll);
    }

    private async Task TellAll()
    {
        using var logScope = log.BeginAppScope(Logging.Plex);
        var (failures, told) = (0, 0);
        while (true)
        {
            await Task.Delay(failures == 0 ? Quiet : TimeSpan.FromTicks(Math.Min(RetryTell.Ticks << Math.Min(failures - 1, 10), Longest.Ticks)), clock);
            List<Change> due;
            var now = clock.GetUtcNow();
            lock (_changes)
            {
                if (failures > 0 && _changes.RemoveAll(c => now - c.At > GiveUp) is > 0 and var given) log.LogWarning("Plex hasn't answered for a day, so it isn't told about {Count} changed files", given);
                if (_changes.Count == 0) { _telling = false; return; }
                if (failures == 0 && now - _changes.Max(c => c.At) < Quiet && now - _changes.Min(c => c.At) < Longest) continue;
                due = [.. _changes];
            }
            var asked = due[0];
            try
            {
                foreach (var title in due.GroupBy(c => (c.Movie, c.Id)))
                {
                    asked = title.First();
                    var library = await Knows(asked.Movie, asked.Id);
                    var all = library is null ? [] : await EpisodesOf(library, asked.Movie, asked.Id);
                    foreach (var change in title)
                    {
                        asked = change;
                        if (library is not null)
                            foreach (var key in Keys(library, change.Movie, change.Id, all, change.Season, change.Episodes))
                                try
                                {
                                    await api.Reread(library.Plex, key, "refresh", library.General, CancellationToken.None); // one after the other
                                    await api.Reread(library.Plex, key, "analyze", library.General, CancellationToken.None);
                                    told++;
                                }
                                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { } // gone from Plex since
                        lock (_changes) _changes.Remove(change);
                    }
                }
                if (told > 0) log.LogInformation("Told Plex about {Count} changed file{S}", told, told == 1 ? "" : "s");
                (failures, told) = (0, 0);
            }
            catch (Exception e)
            {
                int left;
                lock (_changes)
                {
                    if (_changes.Remove(asked)) _changes.Add(asked); // the others first next time, if it's this one
                    left = _changes.Count;
                }
                if (failures++ == 0) // once for as long as it lasts
                    log.LogWarning("Couldn't tell Plex about {Count} changed file{S} yet; trying again for a day: {Error}\n  {Details}", left, left == 1 ? "" : "s", PlexApi.Describe(e), PlexApi.Detail(e));
                else log.LogDebug("Plex still doesn't answer: {Error}\n  {Details}", PlexApi.Describe(e), PlexApi.Detail(e));
            }
        }
    }

    private void Failed(Exception e)
    {
        gate.Failed(PlexLane.Page, e);
        using var logScope = log.BeginAppScope(Logging.Plex);
        log.LogDebug("Artwork from Plex: {Error}\n  {Details}", PlexApi.Describe(e), PlexApi.Detail(e));
    }

    /// <summary>PLEX-17: a picture's name for an address; null: none that Plex's pictures have.</summary>
    public static string? Name(string path) => ArtPath().Match(path) is { Success: true } m ? $"{m.Groups[1]}-{m.Groups[2]}-{m.Groups[3]}" : null;

    [GeneratedRegex("^/library/metadata/([0-9]+)/(thumb|art)/([0-9]+)$")]
    private static partial Regex ArtPath();
}
