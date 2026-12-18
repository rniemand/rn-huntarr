namespace RnHuntarr.Data;

/// <summary>LYR-01: a Lidarr track's lyrics, keyed like <see cref="LikedTrack"/>. Text is LRC ("[mm:ss.xx] line") when synced, else
/// plain; empty when none were found, or when the user deleted them (Removed: never looked up again unasked).</summary>
public sealed class TrackLyrics
{
    public long Id { get; set; }
    public Guid InstanceId { get; set; }
    public int TrackId { get; set; }
    public string Text { get; set; } = "";
    public bool Removed { get; set; }
    public DateTime UpdatedAt { get; set; }
}
