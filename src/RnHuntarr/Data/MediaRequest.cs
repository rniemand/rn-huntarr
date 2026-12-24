namespace RnHuntarr.Data;

/// <summary>REQ-01: a movie or show a user asks for, one row per user and title.</summary>
public sealed class MediaRequest
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid InstanceId { get; set; } // the Radarr or Sonarr it is for
    public ArrApp App { get; set; }
    public int Key { get; set; } // TMDB's id of a movie, TVDB's of a show
    public string Title { get; set; } = "";
    public int Year { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>Null: not answered yet.</summary>
    public bool? Approved { get; set; }
    /// <summary>REQ-07: why it was declined, in the admin's words.</summary>
    public string? Reason { get; set; }
    /// <summary>REQ-10: the seasons asked for, "1,3"; null: a movie, or the whole show.</summary>
    public string? Seasons { get; set; }
    /// <summary>REQ-11: whoever asked was told that it is ready.</summary>
    public bool Told { get; set; }
    /// <summary>REQ-14: whoever asked removed it from their list; kept, as it counts for the month.</summary>
    public bool Removed { get; set; }
}
