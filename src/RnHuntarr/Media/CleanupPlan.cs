using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Health;

namespace RnHuntarr.Media;

/// <summary>CLEAN-01/03: a movie or show that could go. Reason: watched, started or unplayed. Since: when it was last played, or for an unplayed
/// one added. Continuing: a show that still gets episodes.
/// LeavesOn: CLEAN-08; Auto: the rule said so (CLEAN-12); Path: where it is, as its app sees it; KeptBy: the account that did (CLEAN-10), of one that is kept.</summary>
public sealed record CleanupTitle(string Kind, Guid InstanceId, string? InstanceName, int Id, string Title, int Year, string Reason, DateTimeOffset? Since,
    long Size, int Files, bool Continuing, bool Kept, DateTimeOffset? LeavesOn = null, string? KeptBy = null, bool Auto = false,
    [property: System.Text.Json.Serialization.JsonIgnore] string? Path = null);
/// <summary>Unchecked: played shows left out, as their episodes couldn't be read (CLEAN-02).</summary>
public sealed record CleanupTitles(List<CleanupTitle> Titles, List<MediaUnreachable> Unreachable, int Unchecked);

/// <summary>What Clean up suggests, one instance at a time, from every account's progress in it.</summary>
public static class CleanupPlan
{
    /// <param name="spared">CLEAN-02: on anyone's list, or a favourite.</param>
    public static List<CleanupTitle> Movies(Instance i, string? name, List<RadarrMovieIn> movies, IEnumerable<WatchProgress> progress,
        IReadOnlySet<int> spared, IReadOnlySet<int> kept)
    {
        var played = progress.ToLookup(p => p.ItemId);
        return [.. movies.Where(m => m.HasFile && !spared.Contains(m.Id)).Select(m =>
        {
            var rows = played[m.Id].ToList();
            return new CleanupTitle("movie", i.Id, name, m.Id, m.Title, m.Year, Reason(rows.Count > 0, rows.All(p => p.Watched)),
                Last(rows) ?? m.MovieFile?.DateAdded ?? m.Added, m.SizeOnDisk, 1, false, kept.Contains(m.Id), Path: m.MovieFile?.Path);
        })];
    }

    /// <param name="episodes">The episodes with a file, of each show that was played; a show without its entry can't be judged (CLEAN-02).</param>
    public static List<CleanupTitle> Shows(Instance i, string? name, List<SonarrSeries> shows, IEnumerable<WatchProgress> progress,
        IReadOnlyDictionary<int, IReadOnlySet<int>> episodes, IReadOnlySet<int> spared, IReadOnlySet<int> kept)
    {
        var played = progress.ToLookup(p => p.SeriesId);
        return [.. shows.Where(s => s.Statistics?.EpisodeFileCount > 0 && !spared.Contains(s.Id) && (!played.Contains(s.Id) || episodes.ContainsKey(s.Id))).Select(s =>
        {
            var rows = played[s.Id].ToList();
            var finished = rows.GroupBy(p => p.UserId).All(user => episodes[s.Id].IsSubsetOf(user.Where(p => p.Watched).Select(p => p.ItemId)));
            return new CleanupTitle("show", i.Id, name, s.Id, s.Title, s.Year, Reason(rows.Count > 0, finished),
                Last(rows) ?? (s.PreviousAiring > s.Added ? s.PreviousAiring : s.Added ?? s.PreviousAiring), s.Statistics!.SizeOnDisk, s.Statistics.EpisodeFileCount,
                s.Status is "continuing" or "upcoming", kept.Contains(s.Id), Path: s.Path);
        })];
    }

    /// <summary>
    /// CLEAN-12: what the rule picks, the longest ago first: finished by everyone who began it, last played before <paramref name="before"/>, not kept,
    /// and no show that still gets episodes. With <paramref name="low"/> only what lies on those root folders, and no more than makes room there.
    /// </summary>
    public static List<CleanupTitle> Rule(IEnumerable<CleanupTitle> titles, DateTimeOffset before, List<(Guid Instance, DiskFolder Folder)>? low, int limitGb)
    {
        var fit = titles.Where(t => t is { Reason: "watched", Kept: false, Continuing: false } && t.Since < before).OrderBy(t => t.Since).ThenBy(t => t.InstanceId).ThenBy(t => t.Id).ToList();
        if (low is null) return fit;
        var picked = new List<CleanupTitle>();
        var folders = low.OrderBy(l => l.Folder.Free).ToList();
        while (folders.Count > 0)
        {
            // Root folders with as good as the same space free are taken for one disk: if they aren't, too little goes, and never too much.
            var free = folders[0].Folder.Free;
            var disk = folders.TakeWhile(l => l.Folder.Free - free < 1L << 30).ToList();
            folders.RemoveRange(0, disk.Count);
            var need = limitGb * (1L << 30) * 1.1 - free; // DISK-02: it counts as low until then
            foreach (var t in fit.Where(t => t.Path is not null && disk.Exists(l => l.Instance == t.InstanceId && DiskSpace.Holds(l.Folder.Path, t.Path))))
            {
                if (need <= 0) break;
                picked.Add(t);
                need -= t.Size;
            }
        }
        return [.. picked.DistinctBy(t => (t.InstanceId, t.Id))]; // one root folder can be in another
    }

    private static string Reason(bool played, bool finished) => !played ? "unplayed" : finished ? "watched" : "started";
    private static DateTimeOffset? Last(List<WatchProgress> rows) => rows.Count == 0 ? null : MediaPlan.Utc(rows.Max(p => p.UpdatedAt));
}
