using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine.Strategies;

/// <summary>
/// Sonarr (§6.3). <c>episodes</c> mode: HUNT-SN-1 missing and HUNT-SN-4 upgrade, sampled from random pages of
/// <c>wanted/missing</c> / <c>wanted/cutoff</c>, one <c>EpisodeSearch</c> per series. <c>season_packs</c> mode:
/// HUNT-SN-2 missing and HUNT-SN-5 upgrade, one <c>SeasonSearch</c> per season. <c>shows</c> mode: HUNT-SN-3 missing. Every search is waited for.
/// </summary>
public sealed class SonarrStrategy(ILogger<SonarrStrategy> log) : IHuntStrategy
{
    public const int PageSize = 100;
    public const int MaxPages = 3;
    public const int AllPageSize = 1000;
    public const int MaxShowsInspected = 50;

    public ArrApp App => ArrApp.Sonarr;

    public Task HuntMissing(HuntContext hunt, CancellationToken ct) => hunt.Instance.MissingMode switch
    {
        "episodes" or null => EpisodesMissing(hunt, ct),
        "season_packs" => SeasonPacksMissing(hunt, ct),
        "shows" => ShowsMissing(hunt, ct),
        var mode => Unknown(mode),
    };

    public Task HuntUpgrade(HuntContext hunt, CancellationToken ct) => hunt.Instance.UpgradeMode switch
    {
        "episodes" or null => EpisodesUpgrade(hunt, ct),
        "season_packs" => SeasonPacksUpgrade(hunt, ct),
        var mode => Unknown(mode),
    };

    // Settings validation only allows known modes; this covers a hand-edited database.
    private Task Unknown(string mode)
    {
        log.LogWarning("Unknown Sonarr mode {Mode}; nothing searched", mode);
        return Task.CompletedTask;
    }

    private static async Task EpisodesMissing(HuntContext hunt, CancellationToken ct) =>
        await SearchBySeries(hunt, HuntOperation.Missing, await SamplePages(hunt, "wanted/missing", hunt.Instance.MissingCount, null, ct), ct);

    // HUNT-SN-4: unaired upgrades are always dropped, whatever skip_future says.
    private static async Task EpisodesUpgrade(HuntContext hunt, CancellationToken ct) =>
        await SearchBySeries(hunt, HuntOperation.Upgrade, await SamplePages(hunt, "wanted/cutoff", hunt.Instance.UpgradeCount, true, ct), ct);

    /// <summary>
    /// HUNT-SN-2: all of wanted/missing, monitored and (when skip_future) aired episodes only, grouped into seasons; a
    /// season with no aired missing episode is left out (DEF-09), and so is one whose episodes all still wait (STATE-09). Samples missing_count seasons not searched recently.
    /// </summary>
    private static async Task SeasonPacksMissing(HuntContext hunt, CancellationToken ct)
    {
        var all = await hunt.Client.GetAllPages<Episode>("wanted/missing?includeSeries=true", AllPageSize, ct);
        var now = hunt.Now;
        var episodes = all.Where(e => !hunt.Instance.MonitoredOnly || Monitored(e))
            .Where(e => !hunt.Instance.SkipFuture || e.AirDateUtc is { } aired && aired <= now)
            .Where(e => !hunt.IsSkipped(Key(e)) && hunt.Instance.AllowsTags(e.Series?.Tags));
        var seasons = hunt.Select(Seasons(episodes).Where(s => s.Episodes.Any(e => !hunt.IsRecent(Key(e)))), hunt.Instance.MissingCount, s => s.Key,
            released: s => hunt.LatestDue(s.Episodes, Key, e => e.AirDateUtc), skipFuture: false);
        foreach (var season in seasons)
        {
            var first = season.Episodes[0];
            var name = $"{SeriesTitle(first)} - Season {first.SeasonNumber} (contains {season.Episodes.Count} missing episodes)";
            if (!await SearchSeason(hunt, HuntOperation.Missing, season, name, ct)) return;
        }
    }

    /// <summary>
    /// HUNT-SN-3: monitored series not searched recently, shuffled; inspects at most <see cref="MaxShowsInspected"/>
    /// of them (one <c>episode?seriesId=</c> call each) until missing_count series with missing episodes are found, then
    /// searches all of a series' missing episodes in one <c>EpisodeSearch</c>. HUNT-30: with newest_first, the shows whose due
    /// missing episodes aired last come first; going by that list also keeps shows with nothing to search from using up the inspections.
    /// </summary>
    private static async Task ShowsMissing(HuntContext hunt, CancellationToken ct)
    {
        var count = hunt.Instance.MissingCount;
        var monitoredOnly = hunt.Instance.MonitoredOnly;
        var series = (await hunt.Client.Get<List<Series>>("series", ct))
            .Where(s => (!monitoredOnly || s.Monitored) && hunt.Instance.AllowsTags(s.Tags) && !hunt.IsRecent(SeriesKey(s)))
            .ToArray();
        hunt.Random.Shuffle(series);
        if (hunt.Instance.NewestFirst)
        {
            var latest = (await hunt.Client.GetAllPages<Episode>("wanted/missing?includeSeries=true", AllPageSize, ct))
                .Where(e => !monitoredOnly || Monitored(e))
                .GroupBy(e => e.SeriesId).ToDictionary(g => g.Key, g => hunt.LatestDue(g, Key, e => e.AirDateUtc));
            series = [.. series.OrderByDescending(s => latest.GetValueOrDefault(s.Id))];
        }

        var now = hunt.Now;
        var found = 0;
        foreach (var show in series.Take(MaxShowsInspected))
        {
            if (found >= count) return;
            var missing = (await hunt.Client.Get<List<Episode>>($"episode?seriesId={show.Id}", ct))
                .Where(e => !e.HasFile && (!monitoredOnly || e.Monitored))
                .Where(e => !hunt.Instance.SkipFuture || e.AirDateUtc is { } aired && aired <= now)
                .Where(e => !hunt.IsSkipped(Key(e)))
                .OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber)
                .Select(e => e with { Series = show })
                .ToList();
            if (missing.All(e => hunt.IsRecent(Key(e)))) continue; // none missing, or all still wait (STATE-09)
            found++;

            var command = new { name = "EpisodeSearch", episodeIds = missing.Select(e => e.Id).ToArray() };
            List<HistoryItem> history = [.. missing.Select(e => new HistoryItem(Name(e), Key(e), Link(e.Series), Library(e))),
                new($"{show.Title} - Complete Series ({missing.Count} episodes)", SeriesKey(show), Link(show))];
            await SearchProfile.Apply(hunt, Profile(show), ct);
            if (!await hunt.Search(HuntOperation.Missing, command, missing.Count, [SeriesKey(show), .. missing.Select(Key)], history, wait: true, ct))
                return;
        }
    }

    /// <summary>LPROF-01: the show to move to the chosen profile.</summary>
    public static (int, int)[] Profile(Series? s) => s is null ? [] : [(s.Id, s.QualityProfileId)];

    private static string SeriesKey(Series s) => $"series:{s.Id}";

    /// <summary>
    /// UPG-01: every episode the upgrade hunt samples from (both modes read <c>wanted/cutoff</c>): monitored when
    /// monitored_only, aired only (HUNT-SN-4).
    /// </summary>
    public async Task<List<UpgradeItem>> Upgrades(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        (await client.GetAllPages<Episode>("wanted/cutoff?includeSeries=true&includeEpisodeFile=true", AllPageSize, ct))
            .Where(e => (!instance.MonitoredOnly || Monitored(e)) && e.AirDateUtc is { } aired && aired <= now)
            .Select(e => new UpgradeItem(e.Id, Name(e), e.AirDateUtc, Link(e.Series), Library: Library(e), Quality: e.EpisodeFile?.Quality?.Quality?.Name, OffTag: !instance.AllowsTags(e.Series?.Tags),
                Group: instance.UpgradeMode == "season_packs" ? SeasonKey(e.SeriesId, e.SeasonNumber) : null)).ToList();

    /// <summary>MISS-01: every missing episode (monitored when monitored_only); those the missing hunt skips until aired
    /// (skip_future) are flagged rather than left out.</summary>
    public async Task<List<UpgradeItem>> Missing(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        (await client.GetAllPages<Episode>("wanted/missing?includeSeries=true", AllPageSize, ct))
            .Where(e => !instance.MonitoredOnly || Monitored(e))
            .Select(e => new UpgradeItem(e.Id, Name(e), e.AirDateUtc, Link(e.Series), MissingList.NotReleased(instance, e.AirDateUtc, now), Library(e), OffTag: !instance.AllowsTags(e.Series?.Tags),
                Group: instance.MissingMode switch { "season_packs" => SeasonKey(e.SeriesId, e.SeasonNumber), "shows" => $"series:{e.SeriesId}", _ => null })).ToList();

    /// <summary>UPG-02.</summary>
    public Task Ignore(ArrClient client, int id, CancellationToken ct) =>
        client.Put("episode/monitor", new { episodeIds = new[] { id }, monitored = false }, ct);

    /// <summary>
    /// HUNT-SN-5: samples 10 × upgrade_count aired cutoff-unmet episodes from random pages, groups them into seasons,
    /// drops recently searched seasons (DEF-09) and searches upgrade_count of them.
    /// </summary>
    private static async Task SeasonPacksUpgrade(HuntContext hunt, CancellationToken ct)
    {
        var sample = await SamplePages(hunt, "wanted/cutoff", 10 * hunt.Instance.UpgradeCount, true, ct);
        var seasons = hunt.Select(Seasons(sample), hunt.Instance.UpgradeCount, s => s.Key,
            released: s => hunt.LatestDue(s.Episodes, Key, e => e.AirDateUtc), skipFuture: false);
        foreach (var season in seasons)
        {
            var first = season.Episodes[0];
            var name = $"{SeriesTitle(first)} - S{first.SeasonNumber:00} - COMPLETE SEASON PACK";
            if (!await SearchSeason(hunt, HuntOperation.Upgrade, season, name, ct)) return;
        }
    }

    /// <summary>
    /// Fetches random pages (up to <see cref="MaxPages"/>) until <paramref name="count"/> eligible episodes are found
    /// (HUNT-28), and returns a random sample of them. HUNT-29/30: with a tag setting or newest_first it reads the whole list, as
    /// a few random pages could miss a rare tag cycle after cycle, or the latest episodes.
    /// </summary>
    private static async Task<List<Episode>> SamplePages(HuntContext hunt, string path, int count, bool? skipFuture, CancellationToken ct)
    {
        var url = path + "?includeSeries=true";
        if (hunt.Instance is { OnlyTagId: not null } or { SkipTagId: not null } or { NewestFirst: true })
            return hunt.Select((await hunt.Client.GetAllPages<Episode>(url, AllPageSize, ct)).Where(e => hunt.Instance.AllowsTags(e.Series?.Tags)),
                count, Key, Monitored, e => e.AirDateUtc, skipFuture);
        var total = (await hunt.Client.GetPage<Episode>(url, 1, 1, ct)).TotalRecords;
        var pages = Enumerable.Range(1, (total + PageSize - 1) / PageSize).ToArray();
        hunt.Random.Shuffle(pages);

        var candidates = new List<Episode>();
        var picked = new List<Episode>();
        foreach (var page in pages.Take(MaxPages))
        {
            candidates.AddRange((await hunt.Client.GetPage<Episode>(url, page, PageSize, ct)).Records);
            picked = hunt.Select(candidates, count, Key, Monitored, e => e.AirDateUtc, skipFuture);
            if (picked.Count >= count) break;
        }
        return picked;
    }

    /// <summary>False when the cap is used up.</summary>
    private static async Task<bool> SearchBySeries(HuntContext hunt, HuntOperation op, List<Episode> picked, CancellationToken ct)
    {
        foreach (var series in picked.GroupBy(e => e.SeriesId))
        {
            var episodes = series.OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToList();
            var command = new { name = "EpisodeSearch", episodeIds = episodes.Select(e => e.Id).ToArray() };
            await SearchProfile.Apply(hunt, Profile(episodes[0].Series), ct);
            if (!await hunt.Search(op, command, episodes.Count, episodes.Select(Key).ToList(),
                    episodes.Select(e => new HistoryItem(Name(e), Key(e), Link(e.Series), Library(e))).ToList(), wait: true, ct))
                return false;
        }
        return true;
    }

    /// <summary>
    /// One SeasonSearch; records the season key and every episode, one history entry for the season. STATE-11: that would search a
    /// skipped episode too, with a file or not, so a season with one has its other episodes, those due, searched one by one.
    /// </summary>
    private static async Task<bool> SearchSeason(HuntContext hunt, HuntOperation op, Season season, string name, CancellationToken ct)
    {
        var first = season.Episodes[0];
        if (hunt.HasSkips && (await hunt.Client.Get<List<Episode>>($"episode?seriesId={first.SeriesId}&seasonNumber={first.SeasonNumber}", ct))
                .Any(e => e.SeasonNumber == first.SeasonNumber && hunt.IsSkipped(Key(e))))
            return await SearchBySeries(hunt, op, season.Episodes.Where(e => !hunt.IsRecent(Key(e))).ToList(), ct);
        var command = new { name = "SeasonSearch", seriesId = first.SeriesId, seasonNumber = first.SeasonNumber };
        await SearchProfile.Apply(hunt, Profile(first.Series), ct);
        return await hunt.Search(op, command, season.Episodes.Count, [season.Key, .. season.Episodes.Select(Key)],
            [new HistoryItem(name, season.Key, Link(first.Series))], wait: true, ct);
    }

    /// <summary>HIST-08: series, season and episode keys, via the series list and batched <c>episode?episodeIds=</c>.</summary>
    public async Task<Dictionary<string, string>> Links(ArrClient client, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var seriesOf = new Dictionary<string, int>();
        foreach (var key in keys)
        {
            var (type, id) = (key.Split(':')[0], key[(key.IndexOf(':') + 1)..]);
            if (type == "series" && int.TryParse(id, out var s)) seriesOf[key] = s;
            else if (type == "season" && int.TryParse(id.Split('_')[0], out var ss)) seriesOf[key] = ss;
        }
        var episodeIds = keys.Where(k => k.StartsWith("episode:")).Select(k => int.TryParse(k[8..], out var e) ? e : 0).Where(e => e > 0).ToList();
        foreach (var batch in episodeIds.Chunk(LinkBatch))
            foreach (var e in await client.Get<List<Episode>>("episode?" + string.Join("&", batch.Select(i => $"episodeIds={i}")), ct))
                seriesOf[Key(e)] = e.SeriesId;
        if (seriesOf.Count == 0) return [];

        var series = (await client.Get<List<Series>>("series", ct)).ToDictionary(s => s.Id);
        return seriesOf.Where(k => series.ContainsKey(k.Value) && Link(series[k.Value]) is not null)
            .ToDictionary(k => k.Key, k => Link(series[k.Value])!);
    }

    public const int LinkBatch = 100;

    public sealed record Season(string Key, List<Episode> Episodes);

    private static List<Season> Seasons(IEnumerable<Episode> episodes) =>
        episodes.GroupBy(e => (e.SeriesId, e.SeasonNumber))
            .Select(g => new Season(SeasonKey(g.Key.SeriesId, g.Key.SeasonNumber), g.OrderBy(e => e.EpisodeNumber).ToList()))
            .ToList();

    private static string SeasonKey(int series, int season) => $"season:{series}_{season}";

    private static bool Monitored(Episode e) => e.Monitored && e.Series?.Monitored != false;

    private static string SeriesTitle(Episode e) => e.Series?.Title ?? $"Series {e.SeriesId}";

    private static string Key(Episode e) => $"episode:{e.Id}";

    /// <summary>LIB-23: the episode's season page in the library browser.</summary>
    private static string Library(Episode e) => $"/{e.SeriesId}/{e.SeasonNumber}";

    /// <summary>HIST-07: the series page.</summary>
    public static string? Link(Series? s) => s?.TitleSlug is { Length: > 0 } slug ? $"/series/{Uri.EscapeDataString(slug)}" : null;

    public static string Name(Episode e) =>
        $"{SeriesTitle(e)} - S{e.SeasonNumber:00}E{e.EpisodeNumber:00}{(string.IsNullOrEmpty(e.Title) ? "" : $" - {e.Title}")}";

    public sealed record Episode(
        int Id, int SeriesId, int SeasonNumber, int EpisodeNumber, string? Title, DateTimeOffset? AirDateUtc, bool Monitored,
        Series? Series, bool HasFile = false, SonarrEpisodeFile? EpisodeFile = null); // EpisodeFile: with includeEpisodeFile=true

    public sealed record Series(int Id, string? Title, bool Monitored, string? TitleSlug = null, int QualityProfileId = 0, List<int>? Tags = null);
}
