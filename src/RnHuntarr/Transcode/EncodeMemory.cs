using System.Text.RegularExpressions;

namespace RnHuntarr.Transcode;

/// <summary>
/// VENC-21: whether there's memory, and threads (VENC-22), for one more encode. HandBrake takes over 1 GB and some 10 threads per core for a
/// file. When either runs out the whole server goes down, encodes included: .NET ends with "Out of memory." when it can't start a thread.
/// The first video and the first song may always start, or a small server would never encode anything.
/// </summary>
public partial class EncodeMemory(TimeProvider clock)
{
    private const long Mb = 1024 * 1024;
    /// <summary>Kept free for RnHuntarr itself, now using <paramref name="own"/> bytes, and whatever else runs: room to grow to 1.5 GB, which it nears when
    /// a big library's longest lists are open at once (1.3 GB measured), and never under 512 MB.</summary>
    public static long Spare(long own) => Math.Max(512 * Mb, 1536 * Mb - own);
    /// <summary>An encode takes a while to grow to its full size: until then what it will need is counted, not what it has.</summary>
    private static readonly TimeSpan Growing = TimeSpan.FromSeconds(30);

    /// <summary>VENC-22: threads kept free for RnHuntarr itself, which starts some for every busy page.</summary>
    public static int SpareThreads(int cores) => 64 + 4 * cores;

    private readonly record struct Take(bool Video, long Memory, int Threads, DateTimeOffset At);
    private readonly Lock _gate = new();
    private readonly Dictionary<(bool Video, int Lane), Take> _running = [];

    /// <summary>Takes a place for the encode a lane is about to start, given back with <see cref="Leave"/>; false when there isn't enough memory or
    /// there aren't enough threads now. <paramref name="preset"/> is null for a song.</summary>
    public bool Enter(int lane, string source, string? preset)
    {
        lock (_gate)
        {
            var video = preset is not null;
            var need = new Take(video, preset is null ? SongMemory : Need(source, preset), Threads(video, Cores), clock.GetUtcNow());
            var growing = _running.Values.Where(r => need.At - r.At < Growing).ToList();
            if (_running.Values.Any(r => r.Video == video)
                && (Free() is { } free && free < Spare(Own()) + need.Memory + growing.Sum(r => r.Memory)
                    || FreeThreads() is { } threads && threads < SpareThreads(Cores) + need.Threads + growing.Sum(r => r.Threads))) return false;
            _running[(video, lane)] = need;
            return true;
        }
    }

    public void Leave(int lane, bool video) { lock (_gate) _running.Remove((video, lane)); }

    private const long SongMemory = 128 * Mb;

    /// <summary>VENC-22: the threads an encode starts, a little above what was measured: HandBrake 84 on 8 cores and 145 on 16, ffmpeg 21 on 16.</summary>
    public static int Threads(bool video, int cores) => video ? 30 + 9 * cores : 8 + cores;

    /// <summary>The cores HandBrake and ffmpeg see and start threads for: all those the container may run on. A CPU limit (<c>--cpus</c>), which
    /// .NET's own count follows, doesn't change that.</summary>
    protected virtual int Cores { get; } = CoresOf(File.Exists("/proc/self/status") ? File.ReadAllText("/proc/self/status") : "") ?? Environment.ProcessorCount;

    /// <summary>The number of cores in /proc/self/status's mask ("Cpus_allowed:	ffff,ffffffff").</summary>
    public static int? CoresOf(string status) =>
        status.Split('\n').FirstOrDefault(l => l.StartsWith("Cpus_allowed:", StringComparison.Ordinal)) is { } line
            && line["Cpus_allowed:".Length..].Where(char.IsAsciiHexDigit).Sum(c => int.PopCount(Convert.ToInt32(c.ToString(), 16))) is > 0 and var n ? n : null;

    /// <summary>What an encode takes, as measured with HandBrake 1.x's presets: 1.2 to 1.5 GB for 1080p, 2 GB from 4K, 4.9 GB to 4K.</summary>
    public static long Need(string source, string preset) =>
        FourK().IsMatch(preset) ? 5120 * Mb : FourK().IsMatch(Path.GetFileName(source)) ? 2048 * Mb : 1536 * Mb;

    [GeneratedRegex(@"\b(2160p\d*|4k|uhd)\b", RegexOptions.IgnoreCase)] private static partial Regex FourK();

    /// <summary>Bytes free: the machine's, or what's left of the container's limit when that is less. Null when unknown (not Linux).</summary>
    protected virtual long? Free()
    {
        try
        {
            if (!File.Exists("/proc/meminfo")) return null;
            var (used, total) = SystemLoad.ParseMeminfo(File.ReadAllText("/proc/meminfo"));
            var free = total - used;
            var left = Container("/sys/fs/cgroup/memory.max", "/sys/fs/cgroup/memory.current", "/sys/fs/cgroup/memory.stat", "inactive_file")
                ?? Container("/sys/fs/cgroup/memory/memory.limit_in_bytes", "/sys/fs/cgroup/memory/memory.usage_in_bytes",
                    "/sys/fs/cgroup/memory/memory.stat", "total_inactive_file");
            return left < free ? left : free;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException) { return null; }
    }

    /// <summary>The memory RnHuntarr itself uses now, without the files it only reads; 0 when unknown.</summary>
    protected virtual long Own()
    {
        try { return File.Exists("/proc/self/status") ? OwnOf(File.ReadAllText("/proc/self/status")) : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The bytes in /proc/self/status's "RssAnon:	  123456 kB"; 0 without that line.</summary>
    public static long OwnOf(string status) =>
        status.Split('\n').FirstOrDefault(l => l.StartsWith("RssAnon:", StringComparison.Ordinal)) is { } line
            && long.TryParse(line["RssAnon:".Length..].Replace("kB", "").Trim(), out var kb) ? kb * 1024 : 0;

    /// <summary>VENC-22: how many more threads the container may start (Docker's PIDs limit counts threads); null without a limit, or when unknown.</summary>
    protected virtual int? FreeThreads()
    {
        try
        {
            foreach (var dir in new[] { "/sys/fs/cgroup", "/sys/fs/cgroup/pids" })
                if (File.Exists($"{dir}/pids.max") && File.Exists($"{dir}/pids.current"))
                    return int.TryParse(File.ReadAllText($"{dir}/pids.max"), out var max) ? max - int.Parse(File.ReadAllText($"{dir}/pids.current")) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { }
        return null;
    }

    /// <summary>For the log at the start: what the guard goes by.</summary>
    public string Describe() => $"{Cores} CPU cores, {(Free() is { } free ? $"{free / Mb:N0} MB of memory free" : "free memory unknown")}, "
        + (FreeThreads() is { } threads ? $"{threads:N0} threads left of the container's limit" : "no thread limit found");

    private static long? Container(string limit, string used, string stat, string cache) =>
        File.Exists(limit) && File.Exists(used) && File.Exists(stat) ? Left(File.ReadAllText(limit), File.ReadAllText(used), File.ReadAllText(stat), cache) : null;

    /// <summary>What's left of a container's limit; null without one ("max"). Files the system only keeps to read them faster
    /// (<paramref name="cache"/>) count as free: an encode reads and writes gigabytes of them.</summary>
    public static long? Left(string limit, string used, string stat, string cache)
    {
        if (!long.TryParse(limit.Trim(), out var max)) return null;
        var line = stat.Split('\n').FirstOrDefault(l => l.StartsWith(cache + ' ', StringComparison.Ordinal));
        return Math.Max(0, max - long.Parse(used.Trim()) + (line is null ? 0 : long.Parse(line[(cache.Length + 1)..])));
    }
}
