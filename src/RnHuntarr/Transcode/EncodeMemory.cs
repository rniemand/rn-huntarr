using System.Text.RegularExpressions;

namespace RnHuntarr.Transcode;

/// <summary>
/// VENC-21: whether there's memory for one more video encode. HandBrake takes over 1 GB per file, and when memory runs out the whole
/// server goes down, encodes included. The first encode always may start, or a small server would never encode anything.
/// </summary>
public partial class EncodeMemory(TimeProvider clock)
{
    private const long Mb = 1024 * 1024;
    /// <summary>Kept free for RnHuntarr itself and whatever else runs.</summary>
    public const long Spare = 512 * Mb;
    /// <summary>An encode takes a while to grow to its full size: until then what it will need is counted, not what it has.</summary>
    private static readonly TimeSpan Growing = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Dictionary<int, (long Need, DateTimeOffset At)> _running = [];

    /// <summary>Takes a place for the encode a lane is about to start, given back with <see cref="Leave"/>; false when there isn't enough memory now.</summary>
    public bool Enter(int lane, string source, string preset)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            var need = Need(source, preset);
            if (_running.Count > 0 && Free() is { } free
                && free < Spare + need + _running.Values.Where(r => now - r.At < Growing).Sum(r => r.Need)) return false;
            _running[lane] = (need, now);
            return true;
        }
    }

    public void Leave(int lane) { lock (_gate) _running.Remove(lane); }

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
