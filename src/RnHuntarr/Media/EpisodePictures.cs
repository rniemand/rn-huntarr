using System.Collections.Concurrent;
using System.ComponentModel;
using RnHuntarr.Arr;
using RnHuntarr.Transcode;
using RnHuntarr.Watch;

namespace RnHuntarr.Media;

/// <summary>MEDIA-15: a frame of an episode's file, made when it's first asked for and kept with the instance's covers.</summary>
// shortcut: a replaced file's old picture (some 30 KB) stays until the instance's covers go, delete it if that ever adds up.
public sealed class EpisodePictures(Ffmpeg ffmpeg, WatchSessions sessions, CoverCache covers, TimeProvider clock, ILogger<EpisodePictures> log)
{
    /// <summary>How long a file that gave no picture is left alone.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
    /// <summary>Leaving the player asks for pictures just before its stream ends.</summary>
    private static readonly TimeSpan PlayerLeaves = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _slots = new(2);
    private readonly SemaphoreSlim _seeks = new(2);
    // two episodes can share a file: whoever asks for the same one waits for the first. By the id's remainder, so there is nothing to clean up.
    private readonly SemaphoreSlim[] _same = [.. Enumerable.Range(0, 16).Select(_ => new SemaphoreSlim(1))];
    private readonly ConcurrentDictionary<(Guid, int), DateTimeOffset> _failed = new();

    /// <summary>The picture's path; null when there is none, or none now.</summary>
    /// <param name="ct">The page was left: what's waiting or being made for it stops.</param>
    public async Task<string?> Get(Guid instance, int fileId, string path, CancellationToken ct)
    {
        var picture = covers.Episode(instance, fileId);
        if (File.Exists(picture)) return picture;
        if (_failed.TryGetValue((instance, fileId), out var at) && clock.GetUtcNow() - at < RetryAfter) return null;
        for (var until = clock.GetUtcNow() + PlayerLeaves; sessions.Converting;)
        {
            if (clock.GetUtcNow() >= until) return null;
            await Task.Delay(TimeSpan.FromMilliseconds(200), clock, ct);
        }
        var same = _same[(uint)fileId % _same.Length];
        await same.WaitAsync(ct);
        try
        {
            await _slots.WaitAsync(ct);
            try
            {
                if (File.Exists(picture)) return picture;
                if (sessions.Converting) return null;
                return await Make(path, picture, ct) ? picture : Failed();
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is EncodeException or OperationCanceledException or Win32Exception or IOException or UnauthorizedAccessException)
            {
                log.LogWarning("Can't make a picture of {File}: {Reason}", Path.GetFileName(path), e is OperationCanceledException ? $"it took over {Limit.TotalSeconds} s" : e.Message);
                return Failed();
            }
            finally { _slots.Release(); }
        }
        finally { same.Release(); }

        string? Failed()
        {
            _failed[(instance, fileId)] = clock.GetUtcNow();
            return null;
        }
    }

    /// <summary>WATCH-38: the picture at a place in a video being watched, null when there is none. Not kept: the browser does.</summary>
    public async Task<byte[]?> At(string path, MediaProbe probe, double at, CancellationToken ct)
    {
        if (probe.Video is null) return null;
        await _seeks.WaitAsync(ct);
        var temp = Path.Combine(Path.GetTempPath(), $"rnh-seek-{Guid.NewGuid():N}.jpg");
        try
        {
            using var limit = new CancellationTokenSource(Limit, clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
            await ffmpeg.Encode(WatchPlan.Picture(path, probe, temp, at), null, linked.Token);
            return File.Exists(temp) && await File.ReadAllBytesAsync(temp, ct) is { Length: > 0 } jpeg ? jpeg : null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is EncodeException or OperationCanceledException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return null; // the bar shows the time alone
        }
        finally
        {
            _seeks.Release();
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a killed ffmpeg may still hold it
        }
    }

    private async Task<bool> Make(string path, string picture, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(Limit, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        var probe = await ffmpeg.Probe(path, linked.Token);
        if (probe.Video is null) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(picture)!);
        var temp = $"{picture}.{Guid.NewGuid():N}.tmp"; // a reader never sees half a file
        try
        {
            await ffmpeg.Encode(WatchPlan.Picture(path, probe, temp), null, linked.Token);
            if (new FileInfo(temp) is not { Exists: true, Length: > 0 }) return false; // no picture there: the file claims to be longer than it is
            File.Move(temp, picture, overwrite: true);
            return true;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a killed ffmpeg may still hold it
        }
    }
}
