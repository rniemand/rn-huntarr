namespace RnHuntarr.Data;

/// <summary>MEDIA-97: a movie or show an account doesn't want suggested, one row per user and title.</summary>
public sealed class HiddenTitle
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series, as the instance's app says
    public DateTime CreatedAt { get; set; }
}
