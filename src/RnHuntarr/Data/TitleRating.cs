namespace RnHuntarr.Data;

/// <summary>MEDIA-40: a user's thumb up or down for a movie or show.</summary>
public sealed class TitleRating
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series, as the instance's app says
    public bool Up { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>MEDIA-41: how long a user watched a movie or episode on a day (the server's).</summary>
public sealed class WatchedTime
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; }
    public int SeriesId { get; set; } // 0 for a movie
    public DateOnly Day { get; set; }
    public double Seconds { get; set; }
}
