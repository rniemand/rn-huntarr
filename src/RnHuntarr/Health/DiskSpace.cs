using System.Text.Json;
using RnHuntarr.Arr;

namespace RnHuntarr.Health;

/// <summary>DISK-01: the space on a root folder's disk, in bytes. <paramref name="Total"/> is null when the *arr doesn't say.
/// <paramref name="FullInDays"/>: DISK-03, at the pace of the last weeks; null: not within a year, or not known yet.</summary>
public sealed record DiskFolder(string Path, long Free, long? Total, bool Low = false, int? FullInDays = null);

/// <summary>DISK-01/02: the space left where an *arr keeps its library, and the warning when it runs low.</summary>
public static class DiskSpace
{
    public const string Source = "Disk space";
    private const long Gb = 1L << 30;

    /// <summary>The free space comes from the *arr's root folders; only Lidarr gives their total too, so it's looked up in its list of disks.</summary>
    public static async Task<List<DiskFolder>> Read(ArrClient client, CancellationToken ct)
    {
        var folders = client.Get<JsonElement>("rootfolder", ct);
        var disks = Disks(client, ct);
        await Task.WhenAll(folders, disks);
        return Folders(folders.Result, disks.Result);
    }

    public static List<DiskFolder> Folders(JsonElement folders, JsonElement disks)
    {
        var known = Items(disks).Select(d => (Path: Path(d), Free: Size(d, "freeSpace"), Total: Size(d, "totalSpace")))
            .Where(d => d.Path.Length > 0 && d.Total > 0).OrderByDescending(d => d.Path.Length).ToList();
        var found = new List<DiskFolder>();
        foreach (var f in Items(folders))
        {
            // A folder that can't be reached has no free space given; the *arr's own health says that it is missing.
            if (Path(f) is not { Length: > 0 } path || Size(f, "freeSpace") is not { } free) continue;
            if (f.TryGetProperty("accessible", out var a) && a.ValueKind == JsonValueKind.False) continue;
            var total = Size(f, "totalSpace") is > 0 and var t ? t : known
                // The longest path that holds the folder may still be another disk (a mount the *arr leaves out), so the free space must agree.
                .Where(d => Holds(d.Path, path)).Take(1).Where(d => Math.Abs((d.Free ?? 0) - free) <= Math.Max(Gb, free / 100)).Select(d => d.Total).FirstOrDefault();
            found.Add(new(path, free, total));
        }
        return [.. found.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>DISK-02: marks the low ones. A folder that was low stays so until it has a tenth more than the limit, so one hovering around it
    /// doesn't warn over and over.</summary>
    public static List<DiskFolder> Mark(List<DiskFolder> folders, int limitGb, IEnumerable<DiskFolder> before)
    {
        var low = before.Where(f => f.Low).Select(f => f.Path).ToHashSet();
        return [.. folders.Select(f => f with { Low = f.Free < limitGb * Gb * (low.Contains(f.Path) ? 1.1 : 1) })];
    }

    /// <summary>DISK-03: how long the samples are kept, how many of the last days say the pace, and how few days say nothing yet.</summary>
    public const int KeepDays = 60, PaceDays = 30, LeastDays = 7;

    /// <summary>DISK-03: how many bytes are lost a day: the median of the pace between any two days, so one big clean-up or download doesn't decide it.
    /// Null: too few days to say, or it isn't filling up.</summary>
    public static double? Pace(IReadOnlyCollection<(DateOnly Day, long Free)> samples)
    {
        var days = samples.OrderBy(s => s.Day).ToList();
        if (days.Count < 5 || days[^1].Day.DayNumber - days[0].Day.DayNumber < LeastDays) return null;
        var paces = days.SelectMany((a, i) => days.Skip(i + 1).Select(b => (a.Free - b.Free) / (double)(b.Day.DayNumber - a.Day.DayNumber))).Order().ToList();
        return paces[paces.Count / 2] is > 0 and var pace ? pace : null;
    }

    public static DiskFolder Forecast(DiskFolder folder, double? pace) => folder with { FullInDays = pace is { } p && folder.Free / p <= 365 ? (int)(folder.Free / p) : null };

    /// <summary>No free space in the message: a changed message is a new issue (HEALTH-07), and would notify each time.</summary>
    public static IEnumerable<HealthIssue> Issues(IEnumerable<DiskFolder> folders, int limitGb) =>
        folders.Where(f => f.Low).Select(f => new HealthIssue(Source, HealthLevel.Warning, $"Low disk space: {f.Path} has less than {limitGb} GB free.", null));

    private static async Task<JsonElement> Disks(ArrClient client, CancellationToken ct)
    {
        try { return await client.Get<JsonElement>("diskspace", ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return default; } // only the total is missing then
    }

    internal static bool Holds(string disk, string folder)
    {
        var root = disk.TrimEnd('/', '\\');
        return folder.StartsWith(root, StringComparison.OrdinalIgnoreCase) && (folder.Length == root.Length || folder[root.Length] is '/' or '\\');
    }

    private static IEnumerable<JsonElement> Items(JsonElement json) =>
        json.ValueKind == JsonValueKind.Array ? json.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object) : [];
    private static string Path(JsonElement e) => e.TryGetProperty("path", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static long? Size(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
}
