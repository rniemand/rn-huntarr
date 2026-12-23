using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>STAT-07: how many searches of the last 30 days have a known result, and how many of those ended in an import.</summary>
public sealed record SearchResultsDto(int Missing, int MissingImported, int Upgrades, int UpgradesImported);

/// <summary>NOTIFY-15: an item whose downloads just became <see cref="SearchWait.Failing"/> in a row, and whether an upgrade search found the last.</summary>
public sealed record FailingItem(string Name, bool Upgrade);

/// <summary>
/// HIST-10: what came of each search, from the *arr's own history: a release grabbed soon after it, then that item's import.
/// </summary>
public static class SearchResults
{
    /// <summary>A grab this soon after a search counts as its result; a search with none by then found nothing.</summary>
    public static readonly TimeSpan GrabWindow = TimeSpan.FromHours(1);
    /// <summary>The *arr's clock may run behind RnHuntarr's.</summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RatePeriod = TimeSpan.FromDays(30);
    private const string Failed = "downloadFailed";
    private const int KeyBatch = 500;

    private static readonly HashSet<string> Imports = ["downloadFolderImported", "trackFileImported", "downloadImported"];

    /// <summary>imported, failed, grabbed, none, waiting (searched less than an hour ago), or null for a row from before results were kept.</summary>
    public static string? Of(HistoryEntry h, DateTime now) =>
        !h.ResultTracked ? null
        : h.ImportedAt is not null ? "imported"
        : h.FailedAt is not null ? "failed"
        : h.GrabbedAt is not null ? "grabbed"
        : now - h.Timestamp < GrabWindow ? "waiting" : "none";

    /// <summary>The rows <see cref="Of"/> gives this result.</summary>
    public static IQueryable<HistoryEntry> Where(IQueryable<HistoryEntry> rows, string result, DateTime now)
    {
        var settled = now - GrabWindow;
        return result switch
        {
            "imported" => rows.Where(h => h.ImportedAt != null),
            "grabbed" => rows.Where(h => h.GrabbedAt != null && h.FailedAt == null && h.ImportedAt == null),
            "failed" => rows.Where(h => h.FailedAt != null && h.ImportedAt == null),
            "waiting" => rows.Where(h => h.ResultTracked && h.GrabbedAt == null && h.Timestamp > settled),
            "none" => rows.Where(h => h.ResultTracked && h.GrabbedAt == null && h.Timestamp <= settled),
            _ => rows.Where(h => false),
        };
    }

    /// <summary>STAT-07, per instance. A search under an hour old is left out even once imported: counting only the quick finds would flatter the rate. Those with no settled search have no entry.</summary>
    public static Dictionary<Guid, SearchResultsDto> Rates(HuntarrDb db, DateTime now)
    {
        var (from, settled) = (now - RatePeriod, now - GrabWindow);
        return db.History.AsNoTracking().Where(h => h.ResultTracked && h.Timestamp >= from && h.Timestamp <= settled)
            .GroupBy(h => h.InstanceId)
            .Select(g => new
            {
                g.Key,
                Missing = g.Count(h => h.Operation == "missing"),
                MissingImported = g.Count(h => h.Operation == "missing" && h.ImportedAt != null),
                Upgrades = g.Count(h => h.Operation == "upgrade"),
                UpgradesImported = g.Count(h => h.Operation == "upgrade" && h.ImportedAt != null),
            })
            .ToDictionary(g => g.Key, g => new SearchResultsDto(g.Missing, g.MissingImported, g.Upgrades, g.UpgradesImported));
    }

    /// <summary>Whether any search of this instance could still get a result.</summary>
    public static Task<bool> AnyOpen(HuntarrDb db, Guid instanceId, CancellationToken ct) =>
        db.History.AnyAsync(h => h.InstanceId == instanceId && h.ResultTracked && h.ImportedAt == null, ct);

    /// <summary>Notes the grabs, failed downloads and imports among <paramref name="events"/> on the searches they belong to. Safe to repeat.</summary>
    /// <returns>The items that keep failing from now on (NOTIFY-15), each told once until it is imported.</returns>
    public static async Task<List<FailingItem>> Record(HuntarrDb db, Instance instance, IEnumerable<HistoryEvent> events, CancellationToken ct)
    {
        var relevant = events.Where(e => e.EventType is { } t && (t is "grabbed" or Failed || Imports.Contains(t)))
            .Select(e => (Event: e, Keys: Keys(instance.App, e))).Where(e => e.Keys.Length > 0).OrderBy(e => e.Event.Date).ToList();
        var searches = new List<HistoryEntry>();
        foreach (var keys in relevant.SelectMany(e => e.Keys).Distinct().Chunk(KeyBatch))
            searches.AddRange(await db.History.AsNoTracking()
                .Where(h => h.InstanceId == instance.Id && h.ResultTracked && keys.Contains(h.EntityKey)).ToListAsync(ct));
        var byKey = searches.OrderByDescending(h => h.Timestamp).ThenByDescending(h => h.Id).ToLookup(h => h.EntityKey);

        var failing = new List<FailingItem>();
        // STATE-09: found after all, even if the download failed, so the item's wait starts from the bottom again, unless its
        // downloads keep failing (STATE-10)
        foreach (var item in relevant.Where(e => e.Event.EventType != "grabbed").GroupBy(e => e.Keys[0]))
        {
            var (type, id) = (item.Key.Split(':')[0], item.Key.Split(':')[1]);
            var rows = db.SearchedEntities.Where(s => s.InstanceId == instance.Id && s.EntityType == type && s.EntityKey == id);
            if (await rows.AsNoTracking().SingleOrDefaultAsync(ct) is not { } row) continue;
            var (searchedAt, failures, failedAt, found) = (row.LastSearchedAt, row.FailedCount, row.FailedAt, false);
            foreach (var (e, _) in item)
            {
                var at = e.Date.UtcDateTime;
                if (at < searchedAt) continue;
                found = true;
                if (e.EventType != Failed) (failures, failedAt) = (0, null);
                else if (failedAt is null || failedAt < searchedAt) (failures, failedAt) = (failures + 1, at);
            }
            if (found && (row.SearchCount, row.FailedCount, row.FailedAt) != (0, failures, failedAt)
                && await rows.Where(s => s.LastSearchedAt == searchedAt).ExecuteUpdateAsync(s => s // not if it was searched again meanwhile
                    .SetProperty(x => x.SearchCount, 0).SetProperty(x => x.FailedCount, failures).SetProperty(x => x.FailedAt, failedAt), ct) > 0
                && row.FailedCount < SearchWait.Failing && failures >= SearchWait.Failing)
            {
                // The item's own search, or else its season's, show's or artist's; with the history cleared, the release that failed.
                var last = item.Last();
                var search = last.Keys.SelectMany(k => byKey[k]).FirstOrDefault();
                failing.Add(new(search?.DisplayName ?? last.Event.SourceTitle ?? item.Key, search?.Operation == "upgrade"));
            }
        }

        foreach (var (e, keys) in relevant)
        {
            var at = e.Date.UtcDateTime;
            foreach (var key in keys)
            {
                // The newest that fits: an earlier search of the same item had its own chance.
                if (e.EventType == "grabbed")
                {
                    // HIST-11: after a failed download, the release the *arr grabs in its place is the result.
                    if (byKey[key].FirstOrDefault(h => at - h.Timestamp >= -ClockSkew) is not { } search
                        || !(search.GrabbedAt is null ? at - search.Timestamp <= GrabWindow
                            : search.FailedAt is { } failed && at >= failed && at - failed <= GrabWindow)) continue;
                    (search.GrabbedAt, search.FailedAt) = (at, null);
                    await db.History.Where(h => h.Id == search.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(h => h.GrabbedAt, at).SetProperty(h => h.FailedAt, (DateTime?)null), ct);
                }
                else if (e.EventType == Failed)
                {
                    if (byKey[key].FirstOrDefault(h => h.GrabbedAt <= at) is not { ImportedAt: null, FailedAt: null } search) continue;
                    search.FailedAt = at;
                    await db.History.Where(h => h.Id == search.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.FailedAt, at), ct);
                }
                else if (byKey[key].FirstOrDefault(h => h.GrabbedAt <= at) is { ImportedAt: null } search)
                {
                    search.ImportedAt = at;
                    await db.History.Where(h => h.Id == search.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.ImportedAt, at), ct);
                }
            }
        }
        return failing;
    }

    /// <summary>The history keys a search for this item may have been written under: its own first, or its season's, show's or artist's.</summary>
    private static string[] Keys(ArrApp app, HistoryEvent e) => app switch
    {
        ArrApp.Sonarr => [$"episode:{e.EpisodeId}", $"series:{e.SeriesId}", .. e.Episode is { } ep ? new[] { $"season:{e.SeriesId}_{ep.SeasonNumber}" } : []],
        ArrApp.Radarr => [$"movie:{e.MovieId}"],
        ArrApp.Lidarr => [$"album:{e.AlbumId}", $"artist:{e.ArtistId}"],
        _ => [],
    };
}
