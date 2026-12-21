namespace RnHuntarr.Data;

/// <summary>SKIP-01: a Lidarr artist a user leaves out of Shuffle and continuous play, with the name for listing it.</summary>
public sealed class SkippedArtist
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ArtistId { get; set; }
    public string Artist { get; set; } = "";
    public DateTime SkippedAt { get; set; }
}
