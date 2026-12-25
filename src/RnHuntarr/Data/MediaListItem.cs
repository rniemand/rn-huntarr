namespace RnHuntarr.Data;

/// <summary>MEDIA-14: a movie or show on a user's My List, one row per user and title.</summary>
public sealed class MediaListItem
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series, as the instance's app says
    public DateTime CreatedAt { get; set; }
    public int Place { get; set; } // MEDIA-68: from 1 once its owner put the list in an order; 0: the last added first
}
