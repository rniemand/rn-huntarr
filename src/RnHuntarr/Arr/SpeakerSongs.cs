using System.ComponentModel;
using System.Security.Cryptography;
using RnHuntarr.Transcode;

namespace RnHuntarr.Arr;

/// <summary>PLAY-45: songs a TV or speaker may fetch. It can't sign in, so the key in the address is the permission, for this one song. In memory: a restart ends them.</summary>
public sealed class SpeakerSongs(TimeProvider clock)
{
    /// <summary>Since it was last asked for: a paused song still goes on after a while.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromHours(3);
    public const int Most = 1000;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Path, string Type, DateTimeOffset At)> _songs = [];

    public string Add(string path, string type)
    {
        var (key, now) = (Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), clock.GetUtcNow());
        lock (_gate)
        {
            foreach (var old in _songs.Where(s => now - s.Value.At > Kept).Select(s => s.Key).ToList()) _songs.Remove(old);
            if (_songs.Count >= Most) _songs.Remove(_songs.MinBy(s => s.Value.At).Key);
            _songs[key] = (path, type, now);
        }
        return key;
    }

    /// <summary>An address for a track file of Lidarr's. What only some devices play is sent as the smaller copy: a Chromecast has no ALAC, APE or WMA, and an .m4a can be either.
    /// Key null: Gone is the path that isn't there, or null when it isn't an audio file.</summary>
    public async Task<(string? Key, string Type, string? Gone)> Open(ArrClient lidarr, int fileId, LightSongs songs, Ffmpeg ffmpeg, CancellationToken ct)
    {
        var path = (await lidarr.Get<LidarrTrackFile>($"trackfile/{fileId}", ct)).Path;
        if (path is null || !LibraryEndpoints.AudioTypes.TryGetValue(Path.GetExtension(path), out var type)) return (null, "", null);
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) return (null, "", path);
        if (!await Everywhere() && await songs.Of(path, ct) is { } copy) (path, type) = (copy, "audio/mp4");
        return (Add(path, type), type, null);

        async Task<bool> Everywhere()
        {
            var kind = Path.GetExtension(path).ToLowerInvariant();
            if (kind is not (".m4a" or ".mp4" or ".m4b")) return kind is ".mp3" or ".flac" or ".ogg" or ".opus" or ".wav" or ".aac";
            try { return (await ffmpeg.Probe(path, ct)).DefaultAudio?.Codec == "aac"; }
            catch (Exception e) when (e is EncodeException or Win32Exception) { return true; } // then there is no copy either
        }
    }

    public (string Path, string Type)? Of(string key)
    {
        lock (_gate)
        {
            if (!_songs.TryGetValue(key, out var song) || clock.GetUtcNow() - song.At > Kept) return null;
            _songs[key] = song with { At = clock.GetUtcNow() };
            return (song.Path, song.Type);
        }
    }
}
