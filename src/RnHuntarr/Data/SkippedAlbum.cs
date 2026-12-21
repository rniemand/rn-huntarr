namespace RnHuntarr.Data;

/// <summary>SKIP-02: a Lidarr album a user leaves out of Shuffle and continuous play, with the names for listing it.</summary>
public sealed class SkippedAlbum
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int AlbumId { get; set; }
    public int ArtistId { get; set; }
    public string Album { get; set; } = "";
    public string Artist { get; set; } = "";
    public DateTime SkippedAt { get; set; }
}
