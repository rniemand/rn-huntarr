namespace RnHuntarr.Data;

/// <summary>WATCH-06: how far a user is in an episode or movie, one row per user and item.</summary>
public sealed class WatchProgress
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; } // Sonarr's episode or Radarr's movie
    public int SeriesId { get; set; } // 0 for a movie
    public double Position { get; set; } // seconds; 0 once watched
    public double Duration { get; set; }
    public bool Watched { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool Hidden { get; set; } // MEDIA-06: removed from Continue watching, until it's played again
    public DateTime? PlexAt { get; set; } // PLEX-07: the UpdatedAt that came from Plex or went there; any other is a play Plex doesn't have
}

/// <summary>WATCH-56: a time a user watched something to the end, before the last one, which is in <see cref="WatchProgress"/>.</summary>
public sealed class PastViewing
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; }
    public int ItemId { get; set; }
    public int SeriesId { get; set; } // 0 for a movie
    public double Duration { get; set; }
    public DateTime At { get; set; }
}
