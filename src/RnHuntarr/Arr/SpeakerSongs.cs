using System.Security.Cryptography;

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
