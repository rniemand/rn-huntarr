namespace RnHuntarr.Data;

/// <summary>LIKE-01: a Lidarr track an account liked (USERS-16). Keyed by Lidarr's track id, which survives a file upgrade (the track file id
/// doesn't); the names are a snapshot, so a list of likes needs no call to Lidarr.</summary>
public sealed class LikedTrack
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
    public DateTime LikedAt { get; set; }
}
