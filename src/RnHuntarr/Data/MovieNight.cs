namespace RnHuntarr.Data;

/// <summary>MEDIA-99: a movie or show to watch together at a moment.</summary>
public sealed class MovieNight
{
    public long Id { get; set; }
    public int UserId { get; set; } // who planned it
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Radarr's movie or Sonarr's series, as the instance's app says
    public string Title { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTime At { get; set; }
    public bool Reminded { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>MEDIA-99: who was asked to come; Coming: null: no answer yet.</summary>
public sealed class MovieNightGuest
{
    public long Id { get; set; }
    public long NightId { get; set; }
    public int UserId { get; set; }
    public bool? Coming { get; set; }
}
