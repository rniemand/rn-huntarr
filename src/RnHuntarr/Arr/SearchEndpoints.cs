using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>LIB-26: one global search hit. <c>Path</c> is its RnHuntarr library page, <c>Link</c> its page in the *arr,
/// <c>Image</c> its poster or cover through the cover endpoint (LIB-45; an episode's show, a track's album).
/// <c>Playable</c>: something of it is downloaded (USERS-22). <c>WatchId</c>: the downloaded movie or episode to play (UI-78).</summary>
public sealed record SearchHit(ArrApp App, Guid InstanceId, string InstanceName, string Kind, string Title, string? Subtitle,
    string Path, string? Link, string? Image = null, int Score = 0, SongRef? Song = null, bool Playable = false, int? WatchId = null);

/// <summary>QUEUE-05: what a Lidarr track hit needs to be added to a playlist, or played (UI-52); null on every other hit.</summary>
public sealed record SongRef(int TrackId, int ArtistId, int AlbumId, string Artist, string Album, bool HasFile, int TrackFileId = 0);

/// <summary>QUEUE-05: one song found for a playlist.</summary>
public sealed record SongHit(Guid InstanceId, int TrackId, int ArtistId, int AlbumId, string Title, string Artist, string Album, string? Image, bool HasFile, int TrackFileId = 0);

/// <summary>LIB-70: a hit as the index keeps it: its title and subtitle already <see cref="SearchQuery.Plain"/>, so a search only compares, and
/// the id of the show, movie or artist it belongs to.</summary>
public sealed record SearchEntry(SearchHit Hit, int ItemId, string Title, string? Subtitle);

/// <summary>LIB-26: every Sonarr show and episode, Radarr movie and Lidarr artist, album and track, kept per instance for a while.
/// LIB-44: read through the library cache (CACHE-01), so a show or artist already cached costs no *arr call, and split in two
/// parts per instance: titles (shows, movies, artists, albums) and the slower deep part (episodes, tracks), built only when asked.
/// LIB-70: while a part is rebuilt, its last snapshot still answers, without the items changed since.</summary>
public sealed class SearchIndex(ArrClientFactory arr, TimeProvider clock, ILogger<SearchIndex> log)
{
    // A snapshot refreshed every 10 minutes, and dropped whenever the library cache invalidates a list (CACHE-12).
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailedTtl = TimeSpan.FromMinutes(1); // an instance that is down is not asked again on every keystroke

    /// <summary>One part of one instance. <c>Last</c> is the snapshot before <c>Build</c>, <c>Changed</c> the items it no longer
    /// speaks for. Guarded by <see cref="_parts"/>.</summary>
    private sealed class Part
    {
        public DateTimeOffset At;
        public Task<List<SearchEntry>>? Build;
        public List<SearchEntry>? Last;
        public HashSet<int> Changed = [];

        /// <summary>The build is out of date: what it found, if it finished, is now the last snapshot.</summary>
        public void Retire()
        {
            if (Build is { IsCompletedSuccessfully: true }) (Last, Changed) = (Build.Result, []);
            Build = null;
        }
    }

    private readonly Dictionary<(Guid, bool Deep), Part> _parts = [];

    /// <summary>CACHE-12: the next search rebuilds this instance's snapshot (every instance's when null), with nothing to show until then.</summary>
    public void Drop(Guid? instanceId)
    {
        lock (_parts)
            if (instanceId is not { } id) _parts.Clear();
            else foreach (var deep in new[] { false, true }) _parts.Remove((id, deep));
    }

    /// <summary>LIB-70: the next search rebuilds this instance's snapshot; until that is done the last one answers, without the
    /// shows, movies or artists in <paramref name="changed"/> (CACHE.md rule 1: nothing older than the user's last action).</summary>
    public void Refresh(Guid instanceId, IReadOnlyCollection<int> changed)
    {
        lock (_parts)
            foreach (var deep in new[] { false, true })
                if (_parts.TryGetValue((instanceId, deep), out var part))
                {
                    part.Retire();
                    part.Changed.UnionWith(changed);
                }
    }

    public Task<List<SearchEntry>> For(Instance instance, GeneralSettings general, ArrCache cache, bool deep)
    {
        var now = clock.GetUtcNow();
        lock (_parts)
        {
            if (!_parts.TryGetValue((instance.Id, deep), out var part)) _parts[(instance.Id, deep)] = part = new();
            if (part.Build is { } build && now - part.At < (build.IsFaulted ? FailedTtl : Ttl)) return build;
            part.Retire();
            part.At = now;
            // On its own thread: a build works long on what it read, and the search that starts one doesn't wait for it.
            return part.Build = Task.Run(() => Build(instance, general, cache, deep));
        }
    }

    /// <summary>LIB-70: what a part can answer now: its build when done, else its last snapshot. <c>Complete</c> is false while
    /// it is being built.</summary>
    public (IEnumerable<SearchEntry> Entries, bool Complete) Now(Guid instanceId, bool deep)
    {
        lock (_parts)
        {
            if (!_parts.TryGetValue((instanceId, deep), out var part)) return ([], false); // dropped since it was asked for
            if (part.Build is { IsCompletedSuccessfully: true } build)
            {
                part.Last = null;
                return (build.Result, true);
            }
            var changed = part.Changed.ToHashSet();
            return (part.Last?.Where(e => !changed.Contains(e.ItemId)) ?? [], part.Build?.IsCompleted ?? false);
        }
    }

    private async Task<List<SearchEntry>> Build(Instance i, GeneralSettings general, ArrCache cache, bool deep)
    {
        // Not the request's token: a closed dialog must not cancel a build other searches wait on.
        var ct = CancellationToken.None;
        var client = arr.Create(i, general);
        var url = i.ApiUrl.TrimEnd('/');
        // The library pages' own cache entries, so search and pages share one copy (and a stale one is still good enough to search).
        string? Link(string page, string? key) => key is { Length: > 0 } ? $"{url}/{page}/{Uri.EscapeDataString(key)}" : null;
        SearchEntry Entry(int itemId, SearchHit h) => new(h, itemId, SearchQuery.Plain(h.Title), h.Subtitle is null ? null : SearchQuery.Plain(h.Subtitle));
        SearchHit Hit(string kind, string title, string? subtitle, string path, string? link, List<ArrImage>? images, string type, bool playable) =>
            new(i.App, i.Id, i.Name, kind, title, subtitle, $"/{i.App.ToString().ToLowerInvariant()}/{i.Id}{path}", link, Cover(i.Id, images, type), Playable: playable);
        if (deep) await For(i, general, cache, false); // the lists it needs are then in the cache; asked of the *arr once
        var hits = new ConcurrentBag<SearchEntry>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct };
        try
        {
            switch (i.App)
            {
                case ArrApp.Sonarr:
                    var series = (await LibraryEndpoints.AllSeries(cache, i, client, false, ct)).Value;
                    if (!deep)
                        foreach (var s in series) hits.Add(Entry(s.Id, Hit("Show", s.Title, s.Year > 0 ? s.Year.ToString() : null, $"/{s.Id}", Link("series", s.TitleSlug), s.Images, "poster", s.Statistics?.EpisodeFileCount > 0)));
                    else
                        await Parallel.ForEachAsync(series, parallel, async (s, token) =>
                        {
                            var episodes = await LibraryEndpoints.Episodes(cache, i, client, s.Id, false, token);
                            foreach (var e in episodes.Value.Episodes)
                                if (!string.IsNullOrWhiteSpace(e.Title))
                                    hits.Add(Entry(s.Id, Hit("Episode", e.Title, $"{s.Title} · S{e.SeasonNumber:00}E{e.EpisodeNumber:00}",
                                        $"/{s.Id}/{e.SeasonNumber}", Link("series", s.TitleSlug), s.Images, "poster", e.HasFile) with { WatchId = e.HasFile ? e.Id : null }));
                        });
                    break;
                case ArrApp.Radarr:
                    if (!deep)
                        foreach (var m in (await LibraryEndpoints.AllMovies(cache, i, client, false, ct)).Value)
                            hits.Add(Entry(m.Id, Hit("Movie", m.Title, m.Year > 0 ? m.Year.ToString() : null, $"/{m.Id}", Link("movie", m.TitleSlug), m.Images, "poster", m.HasFile) with { WatchId = m.HasFile ? m.Id : null }));
                    break;
                case ArrApp.Lidarr:
                    var (artistList, albumList) = (LibraryEndpoints.Artists(cache, i, client, false, ct), LibraryEndpoints.AllAlbums(cache, i, client, false, ct));
                    await Task.WhenAll(artistList, albumList);
                    var artists = artistList.Result.Value.ToDictionary(a => a.Id);
                    var albums = albumList.Result.Value.ToDictionary(a => a.Id);
                    if (!deep)
                    {
                        foreach (var a in artists.Values) hits.Add(Entry(a.Id, Hit("Artist", a.ArtistName, null, $"/{a.Id}", Link("artist", a.ForeignArtistId), a.Images, "poster", a.Statistics?.TrackFileCount > 0)));
                        foreach (var a in albums.Values)
                            hits.Add(Entry(a.ArtistId, Hit("Album", a.Title, artists.GetValueOrDefault(a.ArtistId)?.ArtistName, $"/{a.ArtistId}/{a.Id}", Link("album", a.ForeignAlbumId), a.Images, "cover", a.Statistics?.TrackFileCount > 0)));
                    }
                    else
                        await Parallel.ForEachAsync(artists.Values, parallel, async (artist, token) =>
                        {
                            var tracks = await cache.Get(i, $"tracks/artist/{artist.Id}", false,
                                t => client.Get<List<LidarrTrack>>($"track?artistId={artist.Id}", t), token);
                            foreach (var t in tracks.Value)
                                if (!string.IsNullOrWhiteSpace(t.Title) && albums.TryGetValue(t.AlbumId, out var album))
                                    hits.Add(Entry(artist.Id, Hit("Track", t.Title, $"{artist.ArtistName} · {album.Title}", $"/{artist.Id}/{album.Id}",
                                        Link("album", album.ForeignAlbumId), album.Images, "cover", t.HasFile)
                                        with { Song = new(t.Id, artist.Id, album.Id, artist.ArtistName, album.Title, t.HasFile, t.TrackFileId) }));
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

    /// <summary>How well <paramref name="query"/> matches a hit, best first; 0 = no match.</summary>
    public static int Score(string query, string title, string? subtitle) =>
        new SearchQuery(query).Score(SearchQuery.Plain(title), subtitle is null ? null : SearchQuery.Plain(subtitle));

    /// <summary>Shows, movies and artists before albums, before episodes and tracks, at the same score.</summary>
    public static int Rank(string kind) => kind switch { "Album" => 1, "Episode" or "Track" => 2, _ => 0 };
}

/// <summary>LIB-70: a query made ready once, then scored against every entry.</summary>
public sealed class SearchQuery
{
    private readonly string _q, _wordStart;
    private readonly string[] _words;

    public SearchQuery(string query)
    {
        _q = Plain(query);
        _wordStart = ' ' + _q;
        _words = _q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>LIB-105: lower case, accents and apostrophes gone, other punctuation one space, as the UI's <c>spaced()</c>; a name of
    /// nothing but punctuation stays as it is.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark || c is '\'' or '’') continue;
            else if (char.IsLetterOrDigit(c) || char.IsSurrogate(c)) plain.Append(char.ToLowerInvariant(c));
            else if (plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
        if (plain.Length > 0 && plain[^1] == ' ') plain.Length--;
        return plain.Length > 0 ? plain.ToString() : text.Trim().ToLowerInvariant();
    }

    /// <summary>The word runs across words of the text, from where one starts: "spiderman" in "spider man", not "hear" in "the ark".</summary>
    private static bool Across(string text, string word)
    {
        for (var start = 0; start < text.Length; start++)
        {
            if (start > 0 && text[start - 1] != ' ') continue;
            var at = 0;
            for (var i = start; i < text.Length && at < word.Length; i++)
                if (text[i] == word[at]) at++;
                else if (text[i] != ' ') break;
            if (at == word.Length) return true;
        }
        return false;
    }

    private static bool Has(string text, string word) => text.Contains(word, StringComparison.Ordinal) || Across(text, word);

    /// <summary>How well it matches a title and subtitle made <see cref="Plain"/>, best first; 0 = no match. The title counts most; the
    /// subtitle (show, artist, album, SxxEyy) only lets every word of the query be found somewhere.</summary>
    public int Score(string title, string? subtitle)
    {
        if (_q.Length == 0) return 0;
        var at = title.IndexOf(_q, StringComparison.Ordinal);
        var score = at == 0 ? (title.Length == _q.Length ? 1000 : 800)
            : at > 0 ? (title[at - 1] == ' ' || title.Contains(_wordStart, StringComparison.Ordinal) ? 600 : 400)
            : Across(title, _q) ? 400
            : EveryWord(title, subtitle) ? 200
            : 0;
        return score == 0 ? 0 : score - Math.Min(title.Length - Math.Min(_q.Length, title.Length), 199); // closer in length ranks higher
    }

    /// <summary>LIB-107: how many letters must change for a title made <see cref="Plain"/> to match; null when it takes too many. As the UI's <c>typos()</c>.</summary>
    public int? Typos(string title)
    {
        if (_words.Length == 0) return null;
        var parts = title.Split(' ');
        var total = 0;
        foreach (var word in _words)
        {
            if (Has(title, word)) continue;
            var (most, best) = (Slips(word), int.MaxValue);
            foreach (var part in parts)
            {
                best = Math.Min(best, Edits(word, part, most));
                if (word.Length >= 5 && part.Length > word.Length) best = Math.Min(best, Edits(word, part[..word.Length], most)); // not typed to its end
            }
            if (best > most) { total = int.MaxValue; break; }
            total += best;
        }
        var (whole, of) = (string.Concat(_words), string.Concat(parts)); // "spidermn": Spider-Man
        total = Math.Min(total, Edits(whole, of, Math.Min(1, Slips(whole))));
        return total == int.MaxValue ? null : total;
    }

    private static int Slips(string word) => word.Length < 4 ? 0 : word.Length < 8 ? 1 : 2;

    /// <summary>Letters added, left out, changed, or swapped with the next one; int.MaxValue when more than <paramref name="most"/>.</summary>
    private static int Edits(string a, string b, int most)
    {
        if (Math.Abs(a.Length - b.Length) > most) return int.MaxValue;
        var (before, last, row) = (new int[b.Length + 1], Enumerable.Range(0, b.Length + 1).ToArray(), new int[b.Length + 1]);
        for (var i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                row[j] = Math.Min(Math.Min(last[j], row[j - 1]) + 1, last[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) row[j] = Math.Min(row[j], before[j - 2] + 1);
            }
            (before, last, row) = (last, row, before);
        }
        return last[b.Length] <= most ? last[b.Length] : int.MaxValue;
    }

    private bool EveryWord(string title, string? subtitle)
    {
        foreach (var word in _words)
            if (!Has(title, word) && (subtitle is null || !Has(subtitle, word))) return false;
        return true;
    }
}

public static class SearchEndpoints
{
    private const int Limit = 10;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan QuickWait = TimeSpan.FromMilliseconds(200);

    public static void MapSearchEndpoints(this IEndpointRouteBuilder app)
    {
        // LIB-26: an empty q only warms the indexes (the dialog sends one on opening) and returns [].
        // LIB-44: library (sonarr, radarr or lidarr) searches only that kind of library; deep=false leaves out episodes and tracks.
        // MEDIA-39: kind keeps one kind of hit; playable=true what is downloaded, for an admin too.
        // LIB-107: X-Search-Close says nothing had the words, and these are named almost like them.
        // LIB-70: quick=true answers with what is there; X-Search-Partial says some part is still being read, so ask again.
        app.MapGet("/api/search", async (string? q, string? library, bool? deep, bool? quick, string? kind, bool? playable, HttpContext ctx, HuntarrDb db, ArrClientFactory arr, SearchIndex index, ArrCache cache, CancellationToken ct) =>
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
            // One wait for them all: a slow part keeps building for the next search; a failed one is logged by the index.
            await Task.WhenAny(Task.WhenAll(builds), Task.Delay(quick == true ? QuickWait : Wait, ct));
            ct.ThrowIfCancellationRequested();
            var parts = instances.SelectMany(i => deep == false ? new[] { index.Now(i.Id, false) } : [index.Now(i.Id, false), index.Now(i.Id, true)]).ToList();
            if (parts.Any(p => !p.Complete)) ctx.Response.Headers["X-Search-Partial"] = "true";
            if (AgeLimit.Of(ctx) is not null) // USERS-36: only what is in the lists this account sees; those of an instance that doesn't answer go without
            {
                var seen = (await Media.MediaEndpoints.Every<HashSet<(Guid, int)>>(db, arr, ct, async (i, _, client) => ([], i.App == ArrApp.Radarr
                    ? [.. (await Media.MediaEndpoints.Films(ctx, cache, i, client, false, ct)).Value.Select(m => (i.Id, m.Id))]
                    : [.. (await Media.MediaEndpoints.Series(ctx, cache, i, client, false, ct)).Value.Select(s => (i.Id, s.Id))]))).SelectMany(r => r.Value ?? []).ToHashSet();
                parts = parts.ConvertAll(p => (p.Entries.Where(e => e.Hit.App == ArrApp.Lidarr || seen.Contains((e.Hit.InstanceId, e.ItemId))), p.Complete));
            }
            var query = new SearchQuery(q);
            var entries = parts.SelectMany(p => p.Entries).Where(e => (admin && playable != true || e.Hit.Playable) && (kind is null || e.Hit.Kind == kind)).ToList();
            var hits = entries
                .Select(e => (e.Hit, Score: query.Score(e.Title, e.Subtitle)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenBy(x => SearchIndex.Rank(x.Hit.Kind)).ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase)
                .Take(Limit).Select(x => x.Hit with { Score = x.Score, Link = admin ? x.Hit.Link : null }).ToList();
            if (hits.Count > 0 || parts.Any(p => !p.Complete)) return Results.Ok(hits);
            // LIB-107: nothing has it: the names a slip or two away, not those of episodes and tracks, of which there are too many
            hits = [.. entries.Where(e => SearchIndex.Rank(e.Hit.Kind) < 2).Select(e => (e.Hit, Typos: query.Typos(e.Title))).Where(x => x.Typos is not null)
                .OrderBy(x => x.Typos).ThenBy(x => SearchIndex.Rank(x.Hit.Kind)).ThenBy(x => x.Hit.Title.Length).ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase)
                .Take(Limit).Select(x => x.Hit with { Link = admin ? x.Hit.Link : null })];
            if (hits.Count > 0) ctx.Response.Headers["X-Search-Close"] = "true";
            return Results.Ok(hits);
        });

        // QUEUE-05: Lidarr songs for a playlist, matched on title, artist and album (every word somewhere), best first.
        // field narrows it to the title, artist or album; artist and album list every song they match (up to ListLimit),
        // grouped by artist and album, so a whole discography can be ticked. complete is false while some instance's tracks
        // are still being read (the next search may find more).
        app.MapGet("/api/songs", async (string? q, string? field, HuntarrDb db, SearchIndex index, ArrCache cache, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(q)) return Results.Ok(new { songs = new List<SongHit>(), complete = true });
            var (songs, complete) = await Songs(q, field, db, index, cache, ct);
            return Results.Ok(new { songs, complete });
        });
    }

    internal static async Task<(List<SongHit> Songs, bool Complete)> Songs(string q, string? field, HuntarrDb db, SearchIndex index, ArrCache cache, CancellationToken ct)
    {
        var instances = await db.Instances.AsNoTracking()
            .Where(i => i.DeletedAt == null && i.ApiUrl != "" && i.ApiKey != "" && i.App == ArrApp.Lidarr).ToListAsync(ct);
        var general = await db.GeneralSettings.SingleAsync(ct);
        var builds = instances.Select(i => index.For(i, general, cache, true)).ToList();
        await Task.WhenAny(Task.WhenAll(builds), Task.Delay(Wait, ct));
        ct.ThrowIfCancellationRequested();
        var parts = instances.Select(i => index.Now(i.Id, true)).ToList();
        var tracks = parts.SelectMany(p => p.Entries).Where(e => e.Hit.Song is not null);
        var query = new SearchQuery(q);
        var scored = field switch
        {
            "title" => tracks.Select(e => (e.Hit, Score: query.Score(e.Title, null))),
            "artist" => tracks.Select(e => (e.Hit, Score: query.Score(SearchQuery.Plain(e.Hit.Song!.Artist), null))),
            "album" => tracks.Select(e => (e.Hit, Score: query.Score(SearchQuery.Plain(e.Hit.Song!.Album), null))),
            _ => tracks.Select(e => (e.Hit, Score: query.Score(e.Title, e.Subtitle))),
        };
        scored = scored.Where(x => x.Score > 0);
        var ordered = field is "artist" or "album"
            ? scored.OrderByDescending(x => x.Score).ThenBy(x => x.Hit.Song!.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Hit.Song!.Album, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase)
                .Take(ListLimit)
            : scored.OrderByDescending(x => x.Score).ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase).Take(SongLimit);
        var songs = ordered
            .Select(x => new SongHit(x.Hit.InstanceId, x.Hit.Song!.TrackId, x.Hit.Song.ArtistId, x.Hit.Song.AlbumId, x.Hit.Title,
                x.Hit.Song.Artist, x.Hit.Song.Album, x.Hit.Image, x.Hit.Song.HasFile, x.Hit.Song.TrackFileId))
            .ToList();
        return (songs, parts.All(p => p.Complete));
    }

    private const int SongLimit = 100;
    private const int ListLimit = 2000; // shortcut: a cap on an artist/album listing; page it if a match ever tops this
}
