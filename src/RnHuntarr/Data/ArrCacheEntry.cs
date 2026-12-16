namespace RnHuntarr.Data;

/// <summary>CACHE-01: one cached *arr answer (the trimmed records RnHuntarr reads, as JSON), keyed per instance ("movies", "movie/42").</summary>
public sealed class ArrCacheEntry
{
    public Guid InstanceId { get; set; }
    public string Key { get; set; } = "";
    public string Json { get; set; } = "";
    /// <summary><see cref="Arr.ArrCache.Shape"/> when stored; another value reads as a miss (CACHE-08).</summary>
    public int Shape { get; set; }
    public DateTime FetchedAt { get; set; }
    /// <summary>CACHE-04: an action changed what this holds; never served, except flagged while the *arr is down (CACHE-06).</summary>
    public bool Invalid { get; set; }
    /// <summary>CACHE-10: last served, for the pruner (updated at most daily).</summary>
    public DateTime ReadAt { get; set; }
}
