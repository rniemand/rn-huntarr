using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>
/// STATE-02/09: how long a searched item is left alone. An episode, movie or album whose searches keep leading to no import
/// waits 1, 2, 4, then 8 times <c>research_after_hours</c>. A season, show or artist always waits once: it is searched again
/// only if one of its items is due, so a new episode isn't held up by hopeless ones.
/// </summary>
public static class SearchWait
{
    public const int MaxFactor = 8;
    private static readonly string[] Items = ["episode", "movie", "album"];

    public static TimeSpan Of(string entityType, int searchCount, int hours) => TimeSpan.FromHours(hours)
        * (!Items.Contains(entityType) ? 1 : searchCount switch { <= 1 => 1, 2 => 2, 3 => 4, _ => MaxFactor });

    /// <summary>
    /// MISS-05: when the list's hunt (missing or upgrade) may next search each item (it picks at random among those due), for items it does search.
    /// One searched with its group waits for the group and for the first of the group's items to be due.
    /// </summary>
    public static Dictionary<int, DateTime> Next(IEnumerable<SearchedEntity> rows, IEnumerable<UpgradeItem> items, string itemType, int hours)
    {
        var due = rows.ToDictionary(s => $"{s.EntityType}:{s.EntityKey}", s => s.LastSearchedAt + Of(s.EntityType, s.SearchCount, hours));
        return items.Where(i => !i.NotReleased).GroupBy(i => i.Group ?? $"{itemType}:{i.Id}").SelectMany(g =>
        {
            var (group, first) = (due.GetValueOrDefault(g.Key), g.Min(i => due.GetValueOrDefault($"{itemType}:{i.Id}")));
            return g.Select(i => (i.Id, Next: group > first ? group : first));
        }).ToDictionary(i => i.Id, i => i.Next);
    }

    /// <summary>The rows still waiting: <see cref="Of"/> as a query.</summary>
    public static IQueryable<SearchedEntity> Waiting(IQueryable<SearchedEntity> rows, int hours, DateTime now)
    {
        DateTime Cutoff(int factor) => now - TimeSpan.FromHours(hours) * factor;
        var (one, two, four, max) = (Cutoff(1), Cutoff(2), Cutoff(4), Cutoff(MaxFactor));
        return rows.Where(s => s.LastSearchedAt > one || Items.Contains(s.EntityType)
            && (s.SearchCount == 2 && s.LastSearchedAt > two || s.SearchCount == 3 && s.LastSearchedAt > four
                || s.SearchCount > 3 && s.LastSearchedAt > max));
    }
}
