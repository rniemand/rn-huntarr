using System.Collections.Concurrent;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using RnHuntarr.Transcode;

namespace RnHuntarr.Arr;

/// <summary>PLAY-43: a smaller copy of a song, for mobile data and a full phone. Made when a player first asks and kept under CONFIG_DIR/songs, up to <see cref="Most"/>; those not played longest go first.</summary>
public sealed class LightSongs(AppPaths paths, Ffmpeg ffmpeg, TimeProvider clock, ILogger<LightSongs> log)
{
    /// <summary>Kbit/s. AAC, as every browser plays it, iPhones too.</summary>
    public const int Rate = 160;
    /// <summary>What isn't much larger than that is sent as it is: made again it would only sound worse.</summary>
    public const int Small = 200;
    public const long Most = 2_000_000_000;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private readonly SemaphoreSlim _two = new(2);
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _making = new();
    private readonly ConcurrentDictionary<string, bool> _asIs = new(); // small already, or ffmpeg can't read it
    private string Folder => Path.Combine(paths.ConfigDir, "songs");

    /// <summary>The copy's path; null: play the file itself.</summary>
    public async Task<string?> Of(string path, CancellationToken ct)
    {
        var file = new FileInfo(path);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}")))[..32];
        if (_asIs.ContainsKey(key)) return null;
        var kept = Path.Combine(Folder, key + ".m4a");
        if (File.Exists(kept))
        {
            // not the time it was written: that is what the browser knows the file by while it reads it in parts
            try { File.SetLastAccessTimeUtc(kept, clock.GetUtcNow().UtcDateTime); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return kept;
        }
        // made to the end when the player goes away: it asks again for the same one
        return await _making.GetOrAdd(key, k => new(() => Task.Run(async () =>
        {
            try { return await Make(file, k, kept); }
            finally { _making.TryRemove(k, out _); }
        }, CancellationToken.None))).Value.WaitAsync(ct);
    }

    private async Task<string?> Make(FileInfo file, string key, string kept)
    {
        using var limit = new CancellationTokenSource(Timeout);
        var temp = $"{kept}.{Guid.NewGuid():N}.tmp";
        try
        {
            await _two.WaitAsync(limit.Token);
            try
            {
                if (File.Exists(kept)) return kept;
                if (await ffmpeg.Duration(file.FullName, limit.Token) is { TotalSeconds: > 0 and var seconds } && file.Length * 8 / seconds / 1000 <= Small)
                {
                    _asIs[key] = true;
                    return null;
                }
                var (rate, _) = await ffmpeg.AudioShape(file.FullName, limit.Token);
                Directory.CreateDirectory(Folder);
                await ffmpeg.Encode(Arguments(file.FullName, temp, rate), null, limit.Token);
                File.Move(temp, kept, overwrite: true);
                Prune(kept);
                return kept;
            }
            finally { _two.Release(); }
        }
        catch (EncodeException e)
        {
            log.LogDebug("No smaller copy of {Path}: {Error}", file.FullName, e.Message);
            _asIs[key] = true;
        }
        catch (Win32Exception) { } // no ffmpeg here
        catch (OperationCanceledException) { } // too slow this time
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("The smaller copy of a song can't be kept: {Error}", e.Message); } // a full disk
        try { File.Delete(temp); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>The index in front, so it plays before all of it is there; 48 kHz at most, which is all that can be heard.</summary>
    public static List<string> Arguments(string path, string output, int rate) =>
        ["-v", "error", "-nostdin", "-y", "-i", $"file:{path}", "-map", "0:a:0", "-c:a", "aac", "-b:a", $"{Rate}k", "-ac", "2",
            .. rate > 48000 ? ["-ar", rate % 44100 == 0 ? "44100" : "48000"] : Array.Empty<string>(), "-movflags", "+faststart", "-f", "mp4", $"file:{output}"];

    private void Prune(string but)
    {
        var files = new DirectoryInfo(Folder).GetFiles();
        var size = files.Sum(f => f.Length);
        foreach (var f in Gone([.. files.Where(f => f.FullName != but).Select(f => (f, f.Length, f.LastAccessTimeUtc))], size - Most))
            try { f.Delete(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // being played on Windows
    }

    /// <summary>Those to delete to win back <paramref name="over"/> bytes.</summary>
    public static List<T> Gone<T>(List<(T File, long Size, DateTime Used)> files, long over)
    {
        var gone = new List<T>();
        foreach (var (file, size, _) in files.OrderBy(f => f.Used))
        {
            if (over <= 0) break;
            gone.Add(file);
            over -= size;
        }
        return gone;
    }
}
