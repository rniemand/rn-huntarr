using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Transcode;

namespace RnHuntarr.Watch;

/// <summary>WATCH-44: the seek bar's pictures (WATCH-38) made beforehand, one every <see cref="Every"/> seconds, and kept: one file for each video. It takes the files the
/// media scan knows, the newest first, one at a time, and waits while someone watches a converted video.</summary>
public sealed class SeekPictures(IServiceScopeFactory scopes, Ffmpeg ffmpeg, WatchSessions sessions, AppPaths paths, TimeProvider clock, IConfiguration config, BackgroundJobs jobs, ILogger<SeekPictures> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan After = TimeSpan.FromMinutes(6), Limit = TimeSpan.FromHours(1);
    public const int Every = 10;
    /// <summary>The disk with the settings and the database is never filled with pictures.</summary>
    private const long KeepFree = 5L << 30;
    public TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(1);

    private string Folder => Path.Combine(paths.ConfigDir, "seek-pictures");
    /// <summary>A file that changes gets another name.</summary>
    private static string Name(string path, long size, long modified) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Path.GetFullPath(path)}|{size}|{modified}")))[..40];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("SEEK_PICTURES_BACKGROUND", true)) return;
        try
        {
            await jobs.Wait(BackgroundJobs.SeekPictures, After, ct);
            while (true)
            {
                try { await jobs.Run(BackgroundJobs.SeekPictures, () => Pass(ct), ct); }
                catch (Win32Exception) { log.LogWarning("ffmpeg isn't installed, so pictures for the seek bar can't be made. RnHuntarr's Docker image has it."); }
                catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Making pictures for the seek bar failed; trying again later"); }
                await jobs.Wait(BackgroundJobs.SeekPictures, Interval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Every file without pictures, and out with those of files that are gone. Returns how many files got theirs.</summary>
    public async Task<int> Pass(CancellationToken ct)
    {
        if (!await On(ct)) return 0;
        var files = await Use(db => db.MediaFiles.AsNoTracking().OrderByDescending(f => f.ModifiedMs).Select(f => new { f.Path, f.Size, f.ModifiedMs, Bad = f.Error != null }).ToListAsync(ct));
        Directory.CreateDirectory(Folder);
        var wanted = files.Select(f => Name(f.Path, f.Size, f.ModifiedMs)).ToHashSet();
        var here = Directory.EnumerateFiles(Folder).ToDictionary(f => Path.GetFileName(f)!);
        foreach (var (name, file) in here)
            if (!wanted.Contains(name))
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // being read: the next time
        var todo = files.Where(f => !f.Bad && !here.ContainsKey(Name(f.Path, f.Size, f.ModifiedMs))).ToList();
        var made = 0;
        for (var n = 0; n < todo.Count; n++)
        {
            jobs.Progress(BackgroundJobs.SeekPictures, n, todo.Count);
            while (sessions.Converting) await Task.Delay(TimeSpan.FromSeconds(10), clock, ct);
            if (!await On(ct)) break; // turned off meanwhile
            if (new DriveInfo(Path.GetFullPath(Folder)).AvailableFreeSpace < KeepFree)
                throw new IOException($"There is less than {KeepFree >> 30} GB free where RnHuntarr keeps its settings, so no more pictures for the seek bar are made.");
            // perhaps only a disk that isn't mounted; and one that changed is for after its next scan
            if (new FileInfo(todo[n].Path) is not { Exists: true } file || file.Length != todo[n].Size || MediaScanner.Modified(file) != todo[n].ModifiedMs) continue;
            if (await Make(todo[n].Path, Path.Combine(Folder, Name(todo[n].Path, todo[n].Size, todo[n].ModifiedMs)), ct)) made++;
            await Task.Delay(Pause, clock, ct);
        }
        if (made > 0) log.LogInformation("Made pictures for the seek bar of {Count} files", made);
        return made;
    }

    /// <summary>A file that gives none is remembered with an empty one, so it isn't tried again until it changes.</summary>
    private async Task<bool> Make(string path, string output, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        var temp = Path.Combine(Path.GetTempPath(), $"rnh-seek-{Guid.NewGuid():N}.mjpeg");
        byte[] all = [];
        try
        {
            var probe = await ffmpeg.Probe(path, limit.Token);
            if (probe.Video is not null)
            {
                await ffmpeg.Encode(Args(path, probe, temp), null, limit.Token);
                all = await File.ReadAllBytesAsync(temp, limit.Token);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is EncodeException or OperationCanceledException or IOException)
        {
            if (!File.Exists(path)) return false; // it went away halfway
            log.LogDebug("No pictures for the seek bar of {Path}: {Error}", path, e.Message);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a killed ffmpeg may still hold it
        }
        var packed = Pack(all);
        await File.WriteAllBytesAsync(output + ".tmp", packed, ct); // a reader never sees half a file; one left behind goes at the next pass
        File.Move(output + ".tmp", output, overwrite: true);
        return packed.Length > 0;
    }

    /// <summary>Only key frames are decoded. Picture n is the last of them at or before n times <see cref="Every"/>, as the ones made on demand are.</summary>
    public static List<string> Args(string path, MediaProbe probe, string output) =>
        ["-v", "error", "-nostdin", "-y", "-threads", "2", "-skip_frame", "nokey", "-i", $"file:{path}", "-map", $"0:{probe.Video!.Index}", "-an", "-sn",
            "-vf", $"fps=1/{Every.ToString(CultureInfo.InvariantCulture)}:start_time=0:round=up,scale=w='trunc(iw*sar/2)*2':h=ih,setsar=1,{WatchPlan.Filters(probe.Video, 160, 160)}",
            "-c:v", "mjpeg", "-q:v", "5", "-f", "mjpeg", output];

    /// <summary>The JPEGs one after another, led by how many there are and where each starts and the last ends, 4 bytes each. Empty without any.</summary>
    public static byte[] Pack(byte[] all)
    {
        var starts = new List<int>();
        // inside a picture FF is always followed by 00 or a restart mark, so this is nowhere else
        for (var i = 0; i + 2 < all.Length; i++) if (all[i] == 0xFF && all[i + 1] == 0xD8 && all[i + 2] == 0xFF) starts.Add(i);
        if (starts.Count == 0) return [];
        var head = 4 * (starts.Count + 2);
        var packed = new byte[head + all.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packed, starts.Count);
        for (var i = 0; i <= starts.Count; i++) BinaryPrimitives.WriteInt32LittleEndian(packed.AsSpan(4 + 4 * i), head + (i < starts.Count ? starts[i] : all.Length));
        all.CopyTo(packed, head);
        return packed;
    }

    /// <summary>The kept picture for a place in a video; null: not made, or not yet.</summary>
    public async Task<byte[]?> At(string path, double at, CancellationToken ct)
    {
        try
        {
            var video = new FileInfo(path);
            if (!video.Exists) return null;
            await using var file = File.OpenRead(Path.Combine(Folder, Name(path, video.Length, MediaScanner.Modified(video))));
            var word = new byte[8];
            if (await file.ReadAtLeastAsync(word.AsMemory(0, 4), 4, false, ct) < 4) return null;
            var n = Math.Clamp((int)(at / Every), 0, BinaryPrimitives.ReadInt32LittleEndian(word) - 1);
            file.Position = 4 + 4L * n;
            await file.ReadExactlyAsync(word, ct);
            var (from, to) = (BinaryPrimitives.ReadInt32LittleEndian(word), BinaryPrimitives.ReadInt32LittleEndian(word.AsSpan(4)));
            var jpeg = new byte[to - from];
            file.Position = from;
            await file.ReadExactlyAsync(jpeg, ct);
            return jpeg;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private Task<bool> On(CancellationToken ct) => Use(db => db.GeneralSettings.Select(s => s.VideoSeekPictures && s.VideoSeekPicturesAhead).SingleAsync(ct));
    private async Task<T> Use<T>(Func<HuntarrDb, Task<T>> use)
    {
        using var scope = scopes.CreateScope();
        return await use(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
}
