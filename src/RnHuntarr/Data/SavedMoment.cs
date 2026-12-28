namespace RnHuntarr.Data;

/// <summary>WATCH-65: a place in a movie or an episode an account keeps, with a note.</summary>
public sealed class SavedMoment
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's episode
    public int SeriesId { get; set; } // 0 for a movie
    public double Position { get; set; } // seconds
    public string Title { get; set; } = ""; // as the player had it
    public string Note { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
