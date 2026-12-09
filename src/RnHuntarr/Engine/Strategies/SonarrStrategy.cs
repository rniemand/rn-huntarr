using RnHuntarr.Data;

namespace RnHuntarr.Engine.Strategies;

/// <summary>
/// Sonarr (§6.3). <c>episodes</c> mode: HUNT-SN-1 missing and HUNT-SN-4 upgrade, sampled from random pages of
/// <c>wanted/missing</c> / <c>wanted/cutoff</c>, one <c>EpisodeSearch</c> per series, waiting for each.
/// </summary>
public sealed class SonarrStrategy(ILogger<SonarrStrategy> log) : IHuntStrategy
{
    public const int PageSize = 100;
    public const int MaxPages = 3;

    public ArrApp App => ArrApp.Sonarr;

    public Task HuntMissing(HuntContext hunt, CancellationToken ct) => hunt.Instance.MissingMode switch
    {
        "episodes" or null => Episodes(hunt, HuntOperation.Missing, "wanted/missing", hunt.Instance.MissingCount, null, ct),
        var mode => NotYet(mode),
    };

    public Task HuntUpgrade(HuntContext hunt, CancellationToken ct) => hunt.Instance.UpgradeMode switch
    {
        // HUNT-SN-4: unaired upgrades are always dropped, whatever skip_future says.
        "episodes" or null => Episodes(hunt, HuntOperation.Upgrade, "wanted/cutoff", hunt.Instance.UpgradeCount, true, ct),
        var mode => NotYet(mode),
    };

    // shortcut: season_packs (S10) and shows (S11) are not built yet; remove when they land.
    private Task NotYet(string mode)
    {
        log.LogWarning("Sonarr mode {Mode} is not available yet; nothing searched", mode);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Fetches random pages (up to <see cref="MaxPages"/>) until enough eligible episodes are found (HUNT-28), then
    /// searches them grouped by series.
    /// </summary>
    private static async Task Episodes(HuntContext hunt, HuntOperation op, string path, int count, bool? skipFuture, CancellationToken ct)
    {
        var url = path + "?includeSeries=true";
        var total = (await hunt.Client.GetPage<Episode>(url, 1, 1, ct)).TotalRecords;
        var pages = Enumerable.Range(1, (total + PageSize - 1) / PageSize).ToArray();
        hunt.Random.Shuffle(pages);

        var candidates = new List<Episode>();
        var picked = new List<Episode>();
        foreach (var page in pages.Take(MaxPages))
        {
            candidates.AddRange((await hunt.Client.GetPage<Episode>(url, page, PageSize, ct)).Records);
            picked = hunt.Select(candidates, count, Key, e => e.Monitored && e.Series?.Monitored != false, e => e.AirDateUtc, skipFuture);
            if (picked.Count >= count) break;
        }

        foreach (var series in picked.GroupBy(e => e.SeriesId))
        {
            var episodes = series.OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToList();
            var command = new { name = "EpisodeSearch", episodeIds = episodes.Select(e => e.Id).ToArray() };
            if (!await hunt.Search(op, command, episodes.Count, episodes.Select(Key).ToList(),
                    episodes.Select(e => new HistoryItem(Name(e), Key(e))).ToList(), wait: true, ct))
                return;
        }
    }

    private static string Key(Episode e) => $"episode:{e.Id}";

    public static string Name(Episode e) =>
        $"{e.Series?.Title ?? $"Series {e.SeriesId}"} - S{e.SeasonNumber:00}E{e.EpisodeNumber:00}{(string.IsNullOrEmpty(e.Title) ? "" : $" - {e.Title}")}";

    public sealed record Episode(
        int Id, int SeriesId, int SeasonNumber, int EpisodeNumber, string? Title, DateTimeOffset? AirDateUtc, bool Monitored, Series? Series);

    public sealed record Series(int Id, string? Title, bool Monitored);
}
