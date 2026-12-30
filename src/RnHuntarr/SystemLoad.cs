using System.Diagnostics;

namespace RnHuntarr;

/// <summary>
/// One second of resource use (SYS-01). Percentages are of all the host's cores; the system figures are null where
/// /proc isn't there (not Linux). Encoder = ffmpeg, ffprobe, HandBrakeCLI and mkvmerge processes RnHuntarr can see.
/// </summary>
/// <param name="CpuCores">SYS-03: each core's own use, in /proc/stat's order; null as <paramref name="Cpu"/> is.</param>
public sealed record LoadSample(
    DateTimeOffset Time,
    double? Cpu, long? MemoryUsed, long? MemoryTotal,
    double AppCpu, long AppMemory,
    double EncoderCpu, long EncoderMemory, int EncoderProcesses, IReadOnlyList<double>? CpuCores = null);

/// <param name="Encodes">ENC-27: how far each file encoding now is, 0–1; null while that isn't known.</param>
public sealed record LoadInfo(int Cores, IReadOnlyList<LoadSample> Samples, IReadOnlyList<double?>? Encodes = null);

/// <summary>SYS-01: samples once a second, but only while someone asked in the last 15 s (OPS-04: idle stays idle).</summary>
public sealed class SystemLoad(TimeProvider clock) : BackgroundService
{
    public const int HistorySize = 60;
    private static readonly string[] EncoderNames = ["ffmpeg", "ffprobe", "HandBrakeCLI", "mkvmerge"];

    private readonly Lock _gate = new();
    private readonly Queue<LoadSample> _samples = new();
    private DateTimeOffset _lastRead = DateTimeOffset.MinValue;
    private List<(long Busy, long Total)>? _lastCpu;
    private TimeSpan _lastApp;
    private Dictionary<int, TimeSpan> _lastEncoders = [];
    private long _lastTicks;
    private int _cores = Environment.ProcessorCount;

    public LoadInfo Read()
    {
        lock (_gate)
        {
            _lastRead = clock.GetUtcNow();
            return new LoadInfo(_cores, [.. _samples]);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            bool watched;
            lock (_gate) watched = clock.GetUtcNow() - _lastRead < TimeSpan.FromSeconds(15);
            if (!watched)
            {
                if (_lastTicks != 0) lock (_gate) { _samples.Clear(); _lastTicks = 0; } // a gap would draw as a flat line
                continue;
            }
            try { Sample(); } catch { /* a missing /proc file or a process that just ended: skip this second */ }
        }
    }

    private void Sample()
    {
        var ticks = Stopwatch.GetTimestamp();
        var first = _lastTicks == 0;
        var wall = Stopwatch.GetElapsedTime(_lastTicks, ticks);
        _lastTicks = ticks;

        double? cpu = null;
        List<double>? cpuCores = null;
        long? memUsed = null, memTotal = null;
        if (File.Exists("/proc/stat"))
        {
            var now = ParseStat(File.ReadAllText("/proc/stat"));
            if (_lastCpu is { } last && last.Count == now.Count && now[0].Total > last[0].Total) // another count: a core came or went
            {
                var used = now.Zip(last, (n, l) => n.Total > l.Total ? Percent(n.Busy - l.Busy, n.Total - l.Total) : 0).ToList();
                (cpu, cpuCores) = (used[0], used[1..]);
            }
            _lastCpu = now;
            _cores = Math.Max(now.Count - 1, 1);
            (memUsed, memTotal) = ParseMeminfo(File.ReadAllText("/proc/meminfo"));
        }

        using var self = Process.GetCurrentProcess();
        var appTime = self.TotalProcessorTime;
        var appCpu = first ? 0 : Share(appTime - _lastApp, wall);
        _lastApp = appTime;

        var encoders = new Dictionary<int, TimeSpan>();
        double encCpu = 0;
        long encMem = 0;
        foreach (var p in EncoderNames.SelectMany(Process.GetProcessesByName))
            using (p)
            {
                try
                {
                    var t = p.TotalProcessorTime;
                    encoders[p.Id] = t;
                    encMem += p.WorkingSet64;
                    if (!first) encCpu += Share(t - _lastEncoders.GetValueOrDefault(p.Id), wall);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } // it ended
            }
        _lastEncoders = encoders;

        if (first) return; // CPU is a difference, so the first second only sets the baseline
        var sample = new LoadSample(clock.GetUtcNow(), cpu, memUsed, memTotal, appCpu, self.WorkingSet64,
            Math.Min(encCpu, 100), encMem, encoders.Count, cpuCores);
        lock (_gate)
        {
            _samples.Enqueue(sample);
            while (_samples.Count > HistorySize) _samples.Dequeue();
        }
    }

    private double Share(TimeSpan used, TimeSpan wall) =>
        wall <= TimeSpan.Zero ? 0 : Percent(used.Ticks, (long)(wall.Ticks * (double)_cores));

    private static double Percent(long part, long whole) => Math.Round(Math.Clamp(100.0 * part / whole, 0, 100), 1);

    /// <summary>The "cpu" lines of /proc/stat, the whole machine's first and then each core's: busy and total jiffies (idle + iowait
    /// count as idle).</summary>
    public static List<(long Busy, long Total)> ParseStat(string stat) =>
        [.. stat.Split('\n').Where(l => l.StartsWith("cpu")).Select(l =>
        {
            var f = l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(long.Parse).ToArray();
            var total = f.Sum();
            return (total - f[3] - f[4], total);
        })];

    /// <summary>/proc/meminfo: used (MemTotal − MemAvailable) and total, in bytes.</summary>
    public static (long Used, long Total) ParseMeminfo(string meminfo)
    {
        long Kb(string key) => long.Parse(meminfo.Split('\n').First(l => l.StartsWith(key + ':'))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024;
        var total = Kb("MemTotal");
        return (total - Kb("MemAvailable"), total);
    }
}
