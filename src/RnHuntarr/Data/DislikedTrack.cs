namespace RnHuntarr.Data;

/// <summary>LIKE-03: a Lidarr track an account disliked (USERS-16): skipped in the player and left out of Shuffle and continuous play. Keyed and
/// snapshotted like <see cref="LikedTrack"/>, so the Disliked songs list needs no call to Lidarr.</summary>
public sealed class DislikedTrack
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int TrackId { get; set; }
    public int ArtistId { get; set; }
    public int AlbumId { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public DateTime DislikedAt { get; set; }
}
