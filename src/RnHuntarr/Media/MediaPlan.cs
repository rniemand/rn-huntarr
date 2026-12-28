using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

/// <summary>MEDIA-05..07, 22: something on Home. Kind: movie, episode (Id is its id) or show (with new episodes). At: when it was watched, added or aired.
/// Code: S01E02, of an episode, or of a show's only new one; Season: where that is; New: how many are new; Picture: an episode's own (MEDIA-15).</summary>
public sealed record MediaCard(string Kind, Guid InstanceId, string? InstanceName, int Id, int SeriesId, string Title, int Year, DateTimeOffset At, string? Poster,
    string? Fanart, string? Overview, bool Watched = false, double Position = 0, double Duration = 0, string? Code = null, string? EpisodeTitle = null, int Season = 0, int New = 0, string? Picture = null,
    int Left = 0, int LeftMinutes = 0); // MEDIA-98: a show's episodes still to watch, this one too, and how long they take
/// <summary>MEDIA-31: a page of what was watched, the newest first; Total: how many there are.</summary>
public sealed record MediaHistory(List<MediaCard> Items, int Total, List<MediaUnreachable> Unreachable, bool Seen = false, string? Username = null, List<string>? Months = null); // MEDIA-110: Months: those with something ("2026-12"), the last first. // USERS-43: Seen: by the admins too; Username: whose, when an admin looks
/// <summary>MEDIA-32: Picture is TMDB's, as is Id (MEDIA-44; 0: not known, or there is no TMDB key to look it up with).</summary>
public sealed record MediaPerson(string Name, string? Role, string? Picture, int Id = 0);
/// <summary>MEDIA-44: a person of a cast, with what they are in that is here, the newest first.</summary>
public sealed record MediaPersonPage(string? Name, string? Picture, List<MediaTitle> Titles, List<MediaUnreachable> Unreachable, List<MissingFilm> Missing);
/// <summary>MEDIA-46: a film that isn't in the library. Key: its TMDB id; Asked: this account requested it.</summary>
public sealed record MissingFilm(Guid InstanceId, int Key, string Title, int Year, string? Poster, bool Asked);
/// <summary>MEDIA-32: Trailer: YouTube's id; Collection: the film series it is in, with Together its other movies that are here.</summary>
public sealed record MediaMore(string? Trailer, List<MediaPerson> Cast, string? Collection, List<MediaTitle> Together, List<MediaTitle> Similar,
    List<MediaPerson> Makers); // MEDIA-65: a movie's directors, or who created a show
public sealed record MediaRows(List<MediaCard> Continue, List<MediaCard> List, List<MediaCard> Movies, List<MediaCard> Episodes, List<MediaCard> Aired, List<MediaCard> Soon, List<MediaCard>? Leaving = null);
/// <summary>Soon: MEDIA-34, the next first; the other rows have the newest first. Leaving: CLEAN-10, the first to go first; At is that day.</summary>
public sealed record MediaHome(List<MediaCard> Continue, List<MediaCard> List, List<MediaCard> Movies, List<MediaCard> Episodes, List<MediaCard> Aired,
    List<MediaCard> Soon, List<MediaUnreachable> Unreachable, List<MediaCard> Leaving);

/// <summary>What stands in Home's rows, one instance at a time; the endpoint merges them, newest first.</summary>
public static partial class MediaPlan
{
    /// <summary>MEDIA-06/07: cards in a row.</summary>
    public const int Most = 20;
    /// <summary>How many imports are read for 20 shows: a season arrives as one per episode.</summary>
    public const int Imports = 300;
    /// <summary>MEDIA-07: a show's episodes imported this close to its newest one arrived together, and count as new.</summary>
    public static readonly TimeSpan Together = TimeSpan.FromDays(1);

    /// <summary>MEDIA-22: how many days back an episode counts as recently aired.</summary>
    public const int AiredDays = 14;
    /// <summary>MEDIA-34: how many days ahead something counts as coming soon.</summary>
    public const int SoonDays = 14;
    /// <summary>MEDIA-37: how many "Because you watched" rows, how many titles make one, and of how many titles watched last it is tried (an instance).</summary>
    public const int BecauseRows = 3, BecauseLeast = 3, BecauseOf = 6;

    /// <summary>MEDIA-37: the movies, or shows, this user finished something of, the last first.</summary>
    public static List<(int Id, DateTime At)> WatchedLast(IEnumerable<WatchProgress> progress) => [.. progress.Where(p => p.Watched).GroupBy(p => p.SeriesId > 0 ? p.SeriesId : p.ItemId)
        .Select(g => (g.Key, g.Max(p => p.UpdatedAt))).OrderByDescending(x => x.Item2).Take(BecauseOf)];

    /// <summary>MEDIA-40: what "Because you…" goes by: the last titles with a thumb up, then those watched last without a thumb down.</summary>
    public static List<(int Id, DateTime At, bool Liked)> Sources(IEnumerable<WatchProgress> progress, IEnumerable<TitleRating> thumbs)
    {
        var rated = thumbs.ToDictionary(r => r.ItemId);
        return [.. rated.Values.Where(r => r.Up).OrderByDescending(r => r.CreatedAt).Take(BecauseOf).Select(r => (r.ItemId, r.CreatedAt, true)),
            .. WatchedLast(progress.Where(p => !rated.ContainsKey(p.SeriesId > 0 ? p.SeriesId : p.ItemId))).Select(w => (w.Id, w.At, false))];
    }

    /// <summary>MEDIA-19: "H.264 MKV": the picture's codec, by one name for the *arr's several (x264, h264, AVC), and the kind of file. Null: not known.</summary>
    public static string? Codec(string? path, RadarrMediaInfo? info)
    {
        if (string.IsNullOrWhiteSpace(info?.VideoCodec)) return null;
        var codec = info.VideoCodec.Trim();
        var name = codec.ToLowerInvariant() switch
        {
            "x264" or "h264" or "h.264" or "avc" => "H.264",
            "x265" or "h265" or "h.265" or "hevc" => "HEVC",
            "mpeg2" => "MPEG-2",
            "vc1" => "VC-1",
            _ => codec,
        };
        return $"{name} {Path.GetExtension(path)?.TrimStart('.').ToUpperInvariant()}".TrimEnd();
    }

    /// <summary>MEDIA-20: "4K", "HDR" (Dolby Vision too) or "4K HDR"; null: neither, or not known. 4K is what the *arrs call 2160p: more than 2560×1440.</summary>
    public static string? Uhd(RadarrMediaInfo? info)
    {
        var size = info?.Resolution?.Split('x');
        var big = size?.Length == 2 && int.TryParse(size[0], out var w) && int.TryParse(size[1], out var h) && (w > 2560 || h > 1440);
        var hdr = !string.IsNullOrWhiteSpace(info?.VideoDynamicRange);
        return (big, hdr) switch { (true, true) => "4K HDR", (true, false) => "4K", (false, true) => "HDR", _ => null };
    }

    internal static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));
    /// <summary>WATCH-07: opened for a moment isn't begun: it would start from the beginning.</summary>
    internal static bool HasPlace(WatchProgress p) => WatchPlan.StartAt(p.Position, p.Duration) > 0;

    public static MediaRows Movies(Instance i, string? name, List<RadarrMovieIn> movies, IEnumerable<WatchProgress> progress, IEnumerable<MediaListItem> list,
        List<RadarrCalendarMovie> calendar, DateTimeOffset now)
    {
        var places = progress.ToDictionary(p => p.ItemId);
        MediaCard Card(RadarrMovieIn m, DateTimeOffset at) => new("movie", i.Id, name, m.Id, 0, m.Title, m.Year, at, SearchIndex.Cover(i.Id, m.Images, "poster"),
            SearchIndex.Cover(i.Id, m.Images, "fanart"), m.Overview, places.GetValueOrDefault(m.Id)?.Watched ?? false,
            places.GetValueOrDefault(m.Id)?.Position ?? 0, places.GetValueOrDefault(m.Id)?.Duration ?? 0);
        var here = movies.Where(m => m.HasFile).ToList();
        return new([.. here.Where(m => places.TryGetValue(m.Id, out var p) && HasPlace(p) && !p.Hidden).Select(m => Card(m, Utc(places[m.Id].UpdatedAt)))],
            [.. here.Join(list, m => m.Id, l => l.ItemId, (m, l) => Card(m, Utc(l.CreatedAt)))],
            [.. here.Select(m => Card(m, m.MovieFile?.DateAdded ?? m.Added ?? default)).OrderByDescending(c => c.At).Take(Most)], [], [], Soon());

        // MEDIA-34: when it can be had, which is not when it is in cinemas
        List<MediaCard> Soon()
        {
            var known = movies.ToDictionary(m => m.Id);
            return [.. calendar.Where(m => m.Monitored && !m.HasFile && known.ContainsKey(m.Id))
                .Select(m => (known[m.Id], At: new[] { m.DigitalRelease, m.PhysicalRelease }.Where(d => d > now && d <= now.AddDays(SoonDays)).Min()))
                .Where(m => m.At is not null).Select(m => Card(m.Item1, m.At!.Value))];
        }
    }

    /// <summary>MEDIA-31: what was watched (each time: <see cref="Rewatch.All"/>) or begun of the titles that are still here (ids of movies, or of shows), newest first. Episodes with the same moment, a file
    /// of several or a season marked as watched, are one entry.</summary>
    public static List<List<WatchProgress>> Watched(IEnumerable<WatchProgress> progress, IReadOnlySet<int> here) =>
        [.. progress.Where(p => (p.Watched || HasPlace(p)) && here.Contains(p.SeriesId > 0 ? p.SeriesId : p.ItemId))
            .GroupBy(p => (p.SeriesId, p.UpdatedAt, Movie: p.SeriesId > 0 ? 0 : p.ItemId)).Select(g => g.ToList())];

    /// <summary>MEDIA-31: its card; without the episode (gone from Sonarr since, or Sonarr doesn't answer) it is about the show.</summary>
    public static MediaCard Seen(Instance i, string? name, SonarrSeries show, List<WatchProgress> rows, List<SonarrEpisode> episodes)
    {
        var those = episodes.Where(e => rows.Exists(p => p.ItemId == e.Id)).ToList();
        var card = new MediaCard("show", i.Id, name, show.Id, show.Id, show.Title, show.Year, Utc(rows[0].UpdatedAt), SearchIndex.Cover(i.Id, show.Images, "poster"), null, null,
            rows.TrueForAll(p => p.Watched), Season: those.Count == 0 ? 0 : those.Max(e => e.SeasonNumber), New: those.Count);
        return those is not [var e] ? card : card with { Kind = "episode", Id = e.Id, New = 0, Code = WatchEndpoints.Code(e.SeasonNumber, e.EpisodeNumber), EpisodeTitle = e.Title,
            Position = rows[0].Position, Duration = rows[0].Duration };
    }

    /// <summary>MEDIA-32: titles like one: those TMDB recommends with it first, then those that share most of its genres.</summary>
    public static List<T> Similar<T>(List<string>? genres, IEnumerable<T> others, IReadOnlyList<int> recommended, Func<T, (int TmdbId, List<string>? Genres, double? Rating)> of)
    {
        var rank = recommended.Distinct().Select((id, n) => (id, n)).ToDictionary(x => x.id, x => x.n);
        var mine = genres ?? [];
        return [.. others.Select(t =>
            {
                var (tmdb, theirs, rating) = of(t);
                var both = mine.Intersect(theirs ?? []).Count();
                return (t, Rank: rank.GetValueOrDefault(tmdb, int.MaxValue), Alike: both == 0 ? 0 : (double)both / mine.Union(theirs!).Count(), rating);
            })
            .Where(x => x.Rank < int.MaxValue || x.Alike >= 0.5).OrderBy(x => x.Rank).ThenByDescending(x => x.Alike).ThenByDescending(x => x.rating).Take(Most).Select(x => x.t)];
    }

    /// <summary>MEDIA-32: only what is certainly a YouTube id goes into a link.</summary>
    public static string? Trailer(string? id) => id is not null && YouTubeId().IsMatch(id) ? id : null;
    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9_-]{6,20}\z")]
    private static partial System.Text.RegularExpressions.Regex YouTubeId();

    /// <summary>MEDIA-32: a TMDB picture at the size of a small card; from anywhere else, none (the CSP allows no other).</summary>
    public static string? Face(string? url) => url is not null && TmdbPicture().Match(url) is { Success: true } m ? $"https://image.tmdb.org/t/p/w185/{m.Groups[1].Value}" : null;
    [System.Text.RegularExpressions.GeneratedRegex(@"^https://image\.tmdb\.org/t/p/\w+/([\w-]+\.(?:jpg|jpeg|png))\z")]
    private static partial System.Text.RegularExpressions.Regex TmdbPicture();

    /// <summary>MEDIA-14: the shows on My List; At is when they were put there.</summary>
    public static List<MediaCard> Listed(Instance i, string? name, List<SonarrSeries> shows, IEnumerable<MediaListItem> list) =>
        [.. shows.Where(s => s.Statistics?.EpisodeFileCount > 0).Join(list, s => s.Id, l => l.ItemId, (s, l) => new MediaCard("show", i.Id, name, s.Id, s.Id, s.Title, s.Year,
            Utc(l.CreatedAt), SearchIndex.Cover(i.Id, s.Images, "poster"), SearchIndex.Cover(i.Id, s.Images, "fanart"), s.Overview))];

    /// <summary>CLEAN-10: the titles with a day on which they are deleted.</summary>
    public static List<MediaCard> Leaving(Instance i, string? name, List<RadarrMovieIn> movies, IEnumerable<LeavingTitle> leaving) =>
        [.. movies.Where(m => m.HasFile).Join(leaving, m => m.Id, l => l.ItemId, (m, l) => new MediaCard("movie", i.Id, name, m.Id, 0, m.Title, m.Year, Utc(l.LeavesOn),
            SearchIndex.Cover(i.Id, m.Images, "poster"), SearchIndex.Cover(i.Id, m.Images, "fanart"), m.Overview))];
    public static List<MediaCard> Leaving(Instance i, string? name, List<SonarrSeries> shows, IEnumerable<LeavingTitle> leaving) =>
        Listed(i, name, shows, leaving.Select(l => new MediaListItem { ItemId = l.ItemId, CreatedAt = l.LeavesOn }));

    /// <summary>MEDIA-06: the shows watched latest, whose episodes are worth reading.</summary>
    public static List<SonarrSeries> Begun(List<SonarrSeries> shows, IEnumerable<WatchProgress> progress)
    {
        var latest = progress.GroupBy(p => p.SeriesId).Where(g => g.Any(p => p.Watched || HasPlace(p)) && g.Any(p => !p.Hidden)).ToDictionary(g => g.Key, g => g.Max(p => p.UpdatedAt));
        return [.. shows.Where(s => latest.ContainsKey(s.Id) && s.Statistics?.EpisodeFileCount > 0).OrderByDescending(s => latest[s.Id]).Take(Most)];
    }

    /// <summary>MEDIA-06: the episode a show goes on with; null when nothing is left.</summary>
    public static MediaCard? GoOn(Instance i, string? name, SonarrSeries show, List<SonarrEpisode> episodes, IEnumerable<WatchProgress> progress)
    {
        var rows = progress.Where(p => p.SeriesId == show.Id).ToList();
        if (WatchPlan.Continue(episodes, rows) is not { } e) return null;
        var place = rows.Find(p => p.ItemId == e.Id);
        var seen = rows.Where(p => p.Watched).Select(p => p.ItemId).ToHashSet();
        var left = episodes.Where(x => x.HasFile && (x.Id == e.Id || !seen.Contains(x.Id) && x.SeasonNumber > 0)).ToList();
        return new("episode", i.Id, name, e.Id, show.Id, show.Title, show.Year, Utc(rows.Max(p => p.UpdatedAt)), SearchIndex.Cover(i.Id, show.Images, "poster"),
            SearchIndex.Cover(i.Id, show.Images, "fanart"), string.IsNullOrWhiteSpace(e.Overview) ? show.Overview : e.Overview, place?.Watched ?? false,
            place?.Position ?? 0, place?.Duration ?? 0, WatchEndpoints.Code(e.SeasonNumber, e.EpisodeNumber), e.Title, e.SeasonNumber,
            Picture: $"/api/instances/{i.Id}/series/{show.Id}/episodes/{e.Id}/picture?file={e.EpisodeFileId}",
            Left: left.Count, LeftMinutes: Math.Max(0, left.Sum(x => x.Runtime > 0 ? x.Runtime : show.Runtime) - (int)((place?.Position ?? 0) / 60)));
    }

    /// <summary>MEDIA-07: the shows with the newest episodes, each once.</summary>
    public static List<MediaCard> Episodes(Instance i, string? name, List<SonarrSeries> shows, List<SonarrImport> imports)
    {
        var here = shows.Where(s => s.Statistics?.EpisodeFileCount > 0).ToDictionary(s => s.Id);
        // an old Sonarr may not know the filter; one whose file is gone isn't new
        return [.. imports.Where(e => e.EventType == "downloadFolderImported" && e.Episode is null or { HasFile: true } && here.ContainsKey(e.SeriesId))
            .GroupBy(e => e.SeriesId).Select(g =>
            {
                var at = g.Max(e => e.Date);
                var arrived = g.Where(e => at - e.Date <= Together).OrderByDescending(e => e.Date).DistinctBy(e => e.EpisodeId).ToList(); // an upgrade is imported again
                var (show, one) = (here[g.Key], arrived is [{ Episode: { } only }] ? only : null);
                return new MediaCard("show", i.Id, name, show.Id, show.Id, show.Title, show.Year, at, SearchIndex.Cover(i.Id, show.Images, "poster"),
                    SearchIndex.Cover(i.Id, show.Images, "fanart"), show.Overview, Code: one is null ? null : WatchEndpoints.Code(one.SeasonNumber, one.EpisodeNumber),
                    EpisodeTitle: one?.Title, Season: arrived.Max(e => e.Episode?.SeasonNumber ?? 0), New: arrived.Count);
            }).OrderByDescending(c => c.At).Take(Most)];
    }

    /// <summary>MEDIA-22: the shows whose downloaded episodes aired last, each once. A season released in one go counts together, as in MEDIA-07.</summary>
    public static List<MediaCard> Aired(Instance i, string? name, List<SonarrSeries> shows, List<SonarrCalendarIn> calendar, DateTimeOffset now)
    {
        var here = shows.Where(s => s.Statistics?.EpisodeFileCount > 0).ToDictionary(s => s.Id);
        return [.. calendar.Where(e => e.HasFile && e.AirDateUtc <= now && e.AirDateUtc > now.AddDays(-AiredDays) && here.ContainsKey(e.SeriesId))
            .GroupBy(e => e.SeriesId).Select(g =>
            {
                var at = g.Max(e => e.AirDateUtc!.Value);
                var together = g.Where(e => at - e.AirDateUtc <= Together).ToList();
                var (show, one) = (here[g.Key], together is [var only] ? only : null);
                return new MediaCard("show", i.Id, name, show.Id, show.Id, show.Title, show.Year, at, SearchIndex.Cover(i.Id, show.Images, "poster"),
                    SearchIndex.Cover(i.Id, show.Images, "fanart"), show.Overview, Code: one is null ? null : WatchEndpoints.Code(one.SeasonNumber, one.EpisodeNumber),
                    EpisodeTitle: one?.Title, Season: together.Max(e => e.SeasonNumber), New: together.Count);
            }).OrderByDescending(c => c.At).Take(Most)];
    }

    /// <summary>MEDIA-34: the next episode of each show that airs within <see cref="SoonDays"/>.</summary>
    public static List<MediaCard> Soon(Instance i, string? name, List<SonarrSeries> shows, List<SonarrCalendarIn> calendar, DateTimeOffset now)
    {
        var here = shows.ToDictionary(s => s.Id);
        return [.. calendar.Where(e => e.Monitored && !e.HasFile && e.AirDateUtc > now && e.AirDateUtc <= now.AddDays(SoonDays) && here.ContainsKey(e.SeriesId))
            .GroupBy(e => e.SeriesId).Select(g =>
            {
                var next = g.OrderBy(e => e.AirDateUtc).ThenBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).First();
                var show = here[g.Key];
                // not a season to open: nothing of it may be here yet
                return new MediaCard("show", i.Id, name, show.Id, show.Id, show.Title, show.Year, next.AirDateUtc!.Value, SearchIndex.Cover(i.Id, show.Images, "poster"),
                    SearchIndex.Cover(i.Id, show.Images, "fanart"), show.Overview, Code: WatchEndpoints.Code(next.SeasonNumber, next.EpisodeNumber), EpisodeTitle: next.Title);
            })];
    }
}
