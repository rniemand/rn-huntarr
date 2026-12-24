using System.ComponentModel;
using System.Numerics;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

/// <summary>WATCH-43: finds the intro of episodes whose files don't name it: the stretch of sound that a season's episodes share. It takes the files the media scan
/// knows, one at a time, and only while the setting is on, as it reads the first minutes of each.</summary>
public sealed class IntroFinder(IServiceScopeFactory scopes, Ffmpeg ffmpeg, TimeProvider clock, IConfiguration config, BackgroundJobs jobs, ILogger<IntroFinder> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan After = TimeSpan.FromMinutes(5), Timeout = TimeSpan.FromMinutes(5);
    /// <summary>The other episodes one is compared with: those next to it, as an intro can change halfway.</summary>
    private const int Others = 4;
    /// <summary>With this many tried, one without an intro isn't tried again.</summary>
    private const int Enough = 3;
    public TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(1);

    private sealed record Item(Guid InstanceId, int FileId, int MediaId, int Season, string Path, long Size, long ModifiedMs);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("INTROS_BACKGROUND", true)) return;
        try
        {
            await Task.Delay(After, clock, ct);
            while (true)
            {
                try { await jobs.Run(BackgroundJobs.Intros, () => Pass(ct), ct); }
                catch (Win32Exception) { log.LogWarning("ffmpeg isn't installed, so intros can't be found. RnHuntarr's Docker image has it."); }
                catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Finding intros failed; trying again later"); }
                await Task.Delay(Interval, clock, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Every season with episodes not compared yet. Returns how many intros it found.</summary>
    public async Task<int> Pass(CancellationToken ct)
    {
        if (!await On(ct)) return 0;
        var files = await Use(db => db.MediaFiles.AsNoTracking().Where(f => f.Season > 0 && f.Error == null)
            .Select(f => new Item(f.InstanceId, f.FileId, f.MediaId, f.Season, f.Path, f.Size, f.ModifiedMs)).ToListAsync(ct));
        var known = (await Use(db => db.EpisodeIntros.AsNoTracking().ToListAsync(ct))).ToDictionary(i => (i.InstanceId, i.FileId));
        var there = files.Select(f => (f.InstanceId, f.FileId)).ToHashSet();
        foreach (var gone in known.Keys.Where(k => !there.Contains(k)))
            await Use(db => db.EpisodeIntros.Where(i => i.InstanceId == gone.InstanceId && i.FileId == gone.FileId).ExecuteDeleteAsync(ct));

        var seasons = files.GroupBy(f => (f.InstanceId, f.MediaId, f.Season)).Select(g => g.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList())
            .Select(s => (Files: s, New: s.Where(f => s.Count > 1 && (known.GetValueOrDefault((f.InstanceId, f.FileId)) is not { } i || i.Size != f.Size || i.ModifiedMs != f.ModifiedMs
                || i.To == 0 && i.Tried < Math.Min(Enough, s.Count - 1))).ToList())).Where(s => s.New.Count > 0).ToList();
        var (found, done) = (0, 0);
        foreach (var (season, fresh) in seasons)
        {
            jobs.Progress(BackgroundJobs.Intros, done++, seasons.Count);
            var prints = new Dictionary<int, uint[]?>();
            async Task<uint[]?> Print(Item f)
            {
                if (prints.TryGetValue(f.FileId, out var had)) return had;
                return prints[f.FileId] = await Fingerprint(f.Path, ct);
            }
            foreach (var file in fresh)
            {
                if (!File.Exists(file.Path)) continue; // perhaps only a disk that isn't mounted
                if (!await On(ct)) return found; // turned off meanwhile
                var at = season.IndexOf(file);
                var (tried, matches) = (0, new List<(double From, double To)>());
                if (await Print(file) is { } mine)
                    foreach (var other in season.Where(f => f != file).OrderBy(f => Math.Abs(season.IndexOf(f) - at)).Take(Others))
                        if (await Print(other) is { } its)
                        {
                            tried++;
                            if (Shared(mine, its) is { } match) matches.Add(match);
                        }
                var intro = Agreed(matches, tried);
                if (intro is not null) found++;
                await Use(async db =>
                {
                    if (await db.EpisodeIntros.FindAsync([file.InstanceId, file.FileId], ct) is not { } row) db.EpisodeIntros.Add(row = new() { InstanceId = file.InstanceId, FileId = file.FileId });
                    (row.Size, row.ModifiedMs, row.From, row.To, row.Tried) = (file.Size, file.ModifiedMs, intro?.From ?? 0, intro?.To ?? 0, mineUnreadable() ? Enough : tried);
                    return await db.SaveChangesAsync(ct);
                });
                bool mineUnreadable() => prints[file.FileId] is null; // not again until the file changes
            }
        }
        if (seasons.Count > 0) log.LogInformation("Compared the sound of {Seasons} seasons: found {Found} intros", seasons.Count, found);
        return found;
    }

    /// <summary>The first 40% of an episode, 10 minutes at most; null when it can't be read.</summary>
    private async Task<uint[]?> Fingerprint(string path, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            if (!File.Exists(path)) return null;
            var probe = await ffmpeg.Probe(path, limit.Token);
            return probe.DefaultAudio is { } audio ? await ffmpeg.Fingerprint(path, audio.Index, Math.Min(600, probe.Duration * 0.4), limit.Token) : null;
        }
        catch (EncodeException e) { log.LogDebug("No sound to compare in {Path}: {Error}", path, e.Message); return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { log.LogDebug("Reading the sound of {Path} took too long", path); return null; }
        finally { await Task.Delay(Pause, clock, ct); }
    }

    /// <summary>What a fingerprint's numbers are apart, in seconds.</summary>
    public const double Step = 1365 / 11025.0;
    private const double Shortest = 15, Longest = 150;
    /// <summary>Of a number's 32 bits, how many may differ in the same sound encoded twice; other sound differs in about 16.</summary>
    private const int Differ = 6;
    private const int Gap = (int)(3.5 / Step);

    /// <summary>The longest stretch, in the first one's time, that both have, wherever it is in each; null: none as long as an intro.</summary>
    public static (double From, double To)? Shared(uint[] a, uint[] b)
    {
        // how far apart the two have it: where the same numbers are. One that is there often is silence or a steady tone, and says nothing
        var places = b.Select((v, j) => (v, j)).GroupBy(x => x.v).Where(g => g.Count() <= 20).ToDictionary(g => g.Key, g => g.Select(x => x.j).ToList());
        var shifts = new Dictionary<int, int>();
        for (var i = 0; i < a.Length; i++)
            foreach (var j in places.GetValueOrDefault(a[i]) ?? []) shifts[i - j] = shifts.GetValueOrDefault(i - j) + 1;
        (int From, int To) best = (0, 0);
        foreach (var shift in shifts.OrderByDescending(s => s.Value).Take(20).Select(s => s.Key))
        {
            var (from, last) = (-1, -1);
            for (var i = Math.Max(0, shift); i < Math.Min(a.Length, b.Length + shift); i++)
            {
                if (BitOperations.PopCount(a[i] ^ b[i - shift]) > Differ) continue;
                if (from < 0 || i - last > Gap) from = i;
                last = i;
                if (last - from > best.To - best.From && a.AsSpan(from, last - from + 1).ToArray().Distinct().Count() * 4 > last - from) best = (from, last);
            }
        }
        // a number is about the 2.5 s after it: skipping a moment less is better than a moment of the story
        var (start, end) = (best.From * Step + 1, best.To * Step - 2);
        return end - start is >= Shortest and <= Longest ? (start, end) : null;
    }

    /// <summary>The stretch two others agree on: one shared with a single episode can be a scene shown again. With only one or two to compare with, one will do.</summary>
    public static (double From, double To)? Agreed(List<(double From, double To)> matches, int tried)
    {
        static bool Same((double From, double To) a, (double From, double To) b) =>
            Math.Min(a.To, b.To) - Math.Max(a.From, b.From) >= 0.7 * (Math.Max(a.To, b.To) - Math.Min(a.From, b.From));
        return matches.Select(m => (Match: m, By: matches.Count(o => Same(m, o)))).Where(m => m.By >= (tried >= Enough ? 2 : 1))
            .OrderByDescending(m => m.By).ThenByDescending(m => m.Match.To - m.Match.From).Select(m => ((double, double)?)m.Match).FirstOrDefault();
    }

    /// <summary>The intro found in a file, while it is still that file.</summary>
    public static async Task<SkipPart?> Of(HuntarrDb db, Guid instance, int fileId, string path, CancellationToken ct) =>
        await db.EpisodeIntros.AsNoTracking().SingleOrDefaultAsync(i => i.InstanceId == instance && i.FileId == fileId && i.To > 0, ct) is { } intro && new FileInfo(path).Length == intro.Size
            ? new("intro", intro.From, intro.To) : null;

    private Task<bool> On(CancellationToken ct) => Use(db => db.GeneralSettings.Select(s => s.FindIntros).SingleAsync(ct));
    private async Task<T> Use<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = scopes.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
}
